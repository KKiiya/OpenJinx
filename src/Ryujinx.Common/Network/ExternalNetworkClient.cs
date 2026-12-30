using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Ryujinx.Common.Network
{
    public sealed class ExternalAccountRecord
    {
        public OnlineNetworkKind Network { get; set; }
        public string Server { get; set; } = string.Empty;
        public ulong Pid { get; set; }
        public string Username { get; set; } = string.Empty;
        public string FriendCode { get; set; } = string.Empty;
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public long AccessExpiry { get; set; }
        public string LinkedUid { get; set; } = string.Empty;
    }

    public sealed class ExternalNetworkEndpoints
    {
        public OnlineNetworkKind Network { get; init; }
        public IPAddress ServerAddress { get; init; }
        public IPAddress NatAddress { get; init; }
        public X509Certificate2 CaCertificate { get; init; }
    }

    public enum ExternalFriendStatus
    {
        Offline,
        Online,
        IncomingRequest,
        OutgoingRequest,
    }

    public sealed record ExternalFriendEntry(string Username, string FriendCode, ExternalFriendStatus Status, string PlayingGame);
    public readonly record struct ExternalFriendIdentity(ulong BaasId, string Username);
    public sealed record ExternalServiceStatus(string Name, string State, List<ExternalServiceStatus> Components);

    /// <summary>
    /// Clean-room client for external community networks (Rustendo, Pando, and compatible OAuth2+PKCE servers).
    /// Keeps accounts separated and tagged by <see cref="OnlineNetworkKind"/> without interfering with OpenPak.
    /// </summary>
    public static class ExternalNetworkClient
    {
        // OAuth2 PKCE parameters for Rustendo-compatible servers.
        private const string RustendoOAuthScope = "identity friends presence game saves";
        private const int OAuthCallbackPort = 47213;
        private const string OAuthCallbackPath = "/callback";
        private static readonly TimeSpan OAuthTimeout = TimeSpan.FromMinutes(5);

        private static string ResolveOAuthClientId()
        {
            string fromEnv = Environment.GetEnvironmentVariable("OPENJINX_RUSTENDO_CLIENT_ID")?.Trim();
            if (!string.IsNullOrEmpty(fromEnv))
            {
                return fromEnv;
            }

            foreach (string dir in (ReadOnlySpan<string>)[AppContext.BaseDirectory, AppDataManager.BaseDirPath])
            {
                if (string.IsNullOrEmpty(dir))
                {
                    continue;
                }

                string path = Path.Combine(dir, "rustendo_client_id.txt");
                if (File.Exists(path))
                {
                    try
                    {
                        string text = File.ReadAllText(path).Trim();
                        if (!string.IsNullOrEmpty(text))
                        {
                            return text;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            return OpenJinxNetworkSecrets.RustendoClientId?.Trim() ?? string.Empty;
        }

        private static readonly HttpClient _http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            HttpClient client = new() { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenJinx");
            return client;
        }
        private static readonly object _stateLock = new();
        private static readonly object _cacheLock = new();
        private static readonly SemaphoreSlim _tokenRefreshGate = new(1, 1);

        private static bool _loaded;
        private static readonly List<ExternalAccountRecord> _accounts = [];
        private static readonly Dictionary<OnlineNetworkKind, ulong> _activePidByNetwork = new();

        private static ExternalNetworkEndpoints _cachedEndpoints;
        private static OnlineNetworkKind _cachedEndpointsKind;
        private static bool _endpointsFetched;

        private static string _cachedIdToken;
        private static OnlineNetworkKind _cachedIdTokenKind;
        private static long _cachedIdTokenExpiry;

        private static List<ExternalFriendIdentity> _cachedFriends = [];
        private static OnlineNetworkKind _cachedFriendsKind;
        private static long _cachedFriendsExpiry;

        public static event Action AccountsChanged;

        private static string AccountsFilePath => Path.Combine(AppDataManager.BaseDirPath ?? ".", "openjinx_external_accounts.json");

        public static IReadOnlyList<ExternalAccountRecord> GetAllAccounts()
        {
            EnsureLoaded();
            lock (_stateLock)
            {
                return _accounts.Select(CloneRecord).ToList();
            }
        }

        public static IReadOnlyList<ExternalAccountRecord> GetAccountsFor(OnlineNetworkKind kind)
        {
            EnsureLoaded();
            lock (_stateLock)
            {
                return _accounts.Where(a => a.Network == kind).Select(CloneRecord).ToList();
            }
        }

        public static ExternalAccountRecord GetActiveAccount(OnlineNetworkKind kind)
        {
            EnsureLoaded();
            lock (_stateLock)
            {
                if (_activePidByNetwork.TryGetValue(kind, out ulong activePid))
                {
                    ExternalAccountRecord active = _accounts.FirstOrDefault(a => a.Network == kind && a.Pid == activePid);
                    if (active != null)
                    {
                        return CloneRecord(active);
                    }
                }

                ExternalAccountRecord first = _accounts.FirstOrDefault(a => a.Network == kind);
                return first != null ? CloneRecord(first) : null;
            }
        }

        public static ExternalAccountRecord ActiveForCurrentNetwork => GetActiveAccount(OnlineNetworkManager.ActiveNetwork);

        public static bool IsActiveNetworkSignedIn => !OnlineNetworkManager.IsOpenPak && ActiveForCurrentNetwork != null;

        public static bool ActivateAccount(OnlineNetworkKind kind, ulong pid)
        {
            EnsureLoaded();
            bool ok = false;
            lock (_stateLock)
            {
                if (_accounts.Any(a => a.Network == kind && a.Pid == pid))
                {
                    _activePidByNetwork[kind] = pid;
                    SaveLocked();
                    ok = true;
                }
            }

            if (ok)
            {
                InvalidateCaches();
                RaiseAccountsChanged();
            }

            return ok;
        }

        public static void InvalidateCaches()
        {
            lock (_cacheLock)
            {
                _cachedEndpoints = null;
                _endpointsFetched = false;
                _cachedIdToken = null;
                _cachedIdTokenExpiry = 0;
                _cachedFriends = [];
                _cachedFriendsExpiry = 0;
            }
        }

        /// <summary>
        /// Performs OAuth 2.0 Authorization Code + PKCE sign-in in the user's browser for Rustendo or Pando.
        /// </summary>
        public static async Task<ExternalAccountRecord> SignInWithBrowserAsync(
            OnlineNetworkKind kind,
            string rawServerUrl,
            Action<string> launchBrowser,
            CancellationToken cancellationToken)
        {
            if (kind == OnlineNetworkKind.OpenPak)
            {
                throw new InvalidOperationException("Use the OpenPak sign-in flow for OpenPak.");
            }

            string server = OnlineNetworkManager.NormalizeServerUrl(rawServerUrl)
                ?? throw new ArgumentException("Server address must be https:// (or http:// on localhost).");

            OnlineNetworkManager.SetServerUrl(kind, server);

            string verifier = ToBase64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = ToBase64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string stateToken = ToBase64Url(RandomNumberGenerator.GetBytes(16));
            string redirectUri = $"http://127.0.0.1:{OAuthCallbackPort}{OAuthCallbackPath}";

            using TcpListener listener = new(IPAddress.Loopback, OAuthCallbackPort);
            try
            {
                listener.Start();
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                throw new InvalidOperationException($"Loopback port {OAuthCallbackPort} is already in use. Close any other sign-in window and try again.", ex);
            }

            string clientId = ResolveOAuthClientId();
            if (string.IsNullOrEmpty(clientId))
            {
                throw new InvalidOperationException("No Rustendo OAuth Client ID is configured in this build.");
            }

            string authUrl = $"{server}/oauth/authorize?response_type=code" +
                             $"&client_id={Uri.EscapeDataString(clientId)}" +
                             $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                             $"&scope={Uri.EscapeDataString(RustendoOAuthScope)}" +
                             $"&code_challenge_method=S256" +
                             $"&code_challenge={Uri.EscapeDataString(challenge)}" +
                             $"&state={Uri.EscapeDataString(stateToken)}";

            launchBrowser(authUrl);

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(OAuthTimeout);

            string code = await ReceiveOAuthCodeAsync(listener, stateToken, OnlineNetworkManager.DisplayName(kind), timeoutCts.Token);

            JsonNode tokenResponse = await PostUrlEncodedAsync($"{server}/oauth/token", new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["code"] = code,
                ["code_verifier"] = verifier,
            }, cancellationToken);

            ExternalAccountRecord record = new()
            {
                Network = kind,
                Server = server,
            };

            UpdateTokens(record, tokenResponse);

            JsonNode profile = await SendAuthenticatedJsonAsync(record, "/api/me", null, cancellationToken);
            record.Pid = profile?["pid"]?.GetValue<ulong>() ?? throw new InvalidOperationException("Server response did not include an account PID.");
            record.Username = profile?["username"]?.GetValue<string>() ?? $"Player-{record.Pid}";
            record.FriendCode = profile?["friend_code"]?.GetValue<string>() ?? string.Empty;

            UpsertAccount(record);
            Logger.Info?.Print(LogClass.Application, $"[OpenJinx][{OnlineNetworkManager.DisplayName(kind)}] Signed in as {record.Username} (PID {record.Pid})");
            return CloneRecord(record);
        }

        public static async Task SignOutAsync(OnlineNetworkKind kind, ulong? specificPid = null)
        {
            ExternalAccountRecord removed = null;

            EnsureLoaded();
            lock (_stateLock)
            {
                ulong targetPid = specificPid ?? (_activePidByNetwork.TryGetValue(kind, out ulong active) ? active : 0);
                int idx = targetPid != 0
                    ? _accounts.FindIndex(a => a.Network == kind && a.Pid == targetPid)
                    : _accounts.FindIndex(a => a.Network == kind);

                if (idx >= 0)
                {
                    removed = _accounts[idx];
                    _accounts.RemoveAt(idx);

                    ExternalAccountRecord next = _accounts.FirstOrDefault(a => a.Network == kind);
                    if (next != null)
                    {
                        _activePidByNetwork[kind] = next.Pid;
                    }
                    else
                    {
                        _activePidByNetwork.Remove(kind);
                    }

                    SaveLocked();
                }
            }

            InvalidateCaches();
            RaiseAccountsChanged();

            if (removed != null && !string.IsNullOrEmpty(removed.RefreshToken))
            {
                try
                {
                    await PostUrlEncodedAsync($"{removed.Server}/api/oauth/revoke", new Dictionary<string, string>
                    {
                        ["token"] = removed.RefreshToken,
                    }, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] Token revocation failed: {ex.Message}");
                }
            }
        }

        public static ExternalNetworkEndpoints GetActiveNetworkEndpoints()
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            if (kind == OnlineNetworkKind.OpenPak)
            {
                return null;
            }

            lock (_cacheLock)
            {
                if (_endpointsFetched && _cachedEndpointsKind == kind)
                {
                    return _cachedEndpoints;
                }

                _cachedEndpointsKind = kind;
                _endpointsFetched = true;
                _cachedEndpoints = null;

                ExternalAccountRecord account = GetActiveAccount(kind);
                if (account == null)
                {
                    return null;
                }

                try
                {
                    JsonNode payload = RunBlocking(ct => SendAuthenticatedJsonAsync(account, "/api/developers/network-config", null, ct));
                    string serverHost = payload?["server_host"]?.GetValue<string>();
                    string natHost = payload?["nat_host"]?.GetValue<string>();
                    string caPem = payload?["ca_pem"]?.GetValue<string>();

                    _cachedEndpoints = new ExternalNetworkEndpoints
                    {
                        Network = kind,
                        ServerAddress = ResolveIpv4Address(serverHost),
                        NatAddress = ResolveIpv4Address(natHost),
                        CaCertificate = string.IsNullOrWhiteSpace(caPem) ? null : X509Certificate2.CreateFromPem(caPem),
                    };

                    Logger.Info?.Print(LogClass.Application, $"[OpenJinx][{OnlineNetworkManager.DisplayName(kind)}] Network endpoints ready via {account.Server}");
                }
                catch (Exception ex)
                {
                    Logger.Error?.Print(LogClass.Application, $"[OpenJinx][{OnlineNetworkManager.DisplayName(kind)}] Failed to fetch network config: {ex.Message}");
                    return null;
                }

                return _cachedEndpoints;
            }
        }

        public static string GetActiveIdToken()
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            if (kind == OnlineNetworkKind.OpenPak)
            {
                return null;
            }

            lock (_cacheLock)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!string.IsNullOrEmpty(_cachedIdToken) && _cachedIdTokenKind == kind && now < _cachedIdTokenExpiry)
                {
                    return _cachedIdToken;
                }

                ExternalAccountRecord account = GetActiveAccount(kind);
                if (account == null)
                {
                    return null;
                }

                try
                {
                    JsonNode payload = RunBlocking(ct => SendAuthenticatedJsonAsync(account, "/api/game/id-token", null, ct));
                    _cachedIdToken = payload?["id_token"]?.GetValue<string>();
                    _cachedIdTokenKind = kind;
                    _cachedIdTokenExpiry = now + Math.Max(60, (payload?["expires_in"]?.GetValue<long>() ?? 3600) - 60);
                }
                catch (Exception ex)
                {
                    Logger.Error?.Print(LogClass.Application, $"[OpenJinx][{OnlineNetworkManager.DisplayName(kind)}] Failed to fetch id_token: {ex.Message}");
                    _cachedIdToken = null;
                }

                return _cachedIdToken;
            }
        }

        public static List<ExternalFriendIdentity> GetActiveFriendIdentities()
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            if (kind == OnlineNetworkKind.OpenPak)
            {
                return [];
            }

            lock (_cacheLock)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (_cachedFriendsKind == kind && now < _cachedFriendsExpiry)
                {
                    return _cachedFriends;
                }

                ExternalAccountRecord account = GetActiveAccount(kind);
                if (account == null)
                {
                    return [];
                }

                try
                {
                    JsonNode payload = RunBlocking(ct => SendAuthenticatedJsonAsync(account, "/api/friends", null, ct));
                    List<ExternalFriendIdentity> parsed = [];
                    foreach (JsonNode item in payload?["friends"] as JsonArray ?? [])
                    {
                        string hexId = item?["baas_id"]?.GetValue<string>();
                        if (ulong.TryParse(hexId, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong baasId))
                        {
                            parsed.Add(new ExternalFriendIdentity(baasId, item?["username"]?.GetValue<string>() ?? string.Empty));
                        }
                    }

                    _cachedFriends = parsed;
                    _cachedFriendsKind = kind;
                }
                catch (Exception ex)
                {
                    Logger.Warning?.Print(LogClass.Application, $"[OpenJinx][{OnlineNetworkManager.DisplayName(kind)}] Could not fetch friends: {ex.Message}");
                }

                _cachedFriendsExpiry = now + 30;
                return _cachedFriends;
            }
        }

        public static async Task<List<ExternalFriendEntry>> GetFriendsAsync(OnlineNetworkKind kind)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonNode friendsNode = await SendAuthenticatedJsonAsync(account, "/api/friends", null, CancellationToken.None);
            Dictionary<string, string> titleNames = new(StringComparer.OrdinalIgnoreCase);

            try
            {
                JsonNode gamesNode = await SendAuthenticatedJsonAsync(account, "/api/games", null, CancellationToken.None);
                foreach (JsonNode game in gamesNode as JsonArray ?? [])
                {
                    string tid = game?["title_id"]?.GetValue<string>();
                    string name = game?["name"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(tid) && !string.IsNullOrEmpty(name))
                    {
                        titleNames[tid] = name;
                    }
                }
            }
            catch
            {
            }

            List<ExternalFriendEntry> results = [];

            void Append(string property, ExternalFriendStatus? forcedStatus)
            {
                foreach (JsonNode entry in friendsNode?[property] as JsonArray ?? [])
                {
                    string playing = entry?["playing"]?.GetValue<string>();
                    bool isOnline = (entry?["presence"]?["status"]?.GetValue<int>() ?? 0) != 0;
                    results.Add(new ExternalFriendEntry(
                        entry?["username"]?.GetValue<string>() ?? "Unknown",
                        entry?["friend_code"]?.GetValue<string>() ?? string.Empty,
                        forcedStatus ?? (isOnline ? ExternalFriendStatus.Online : ExternalFriendStatus.Offline),
                        string.IsNullOrEmpty(playing) ? null : titleNames.GetValueOrDefault(playing) ?? playing));
                }
            }

            Append("requests", ExternalFriendStatus.IncomingRequest);
            Append("friends", null);
            Append("sent", ExternalFriendStatus.OutgoingRequest);

            return results;
        }

        public static async Task AddFriendAsync(OnlineNetworkKind kind, string friendCode)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            await SendAuthenticatedJsonAsync(account, "/api/friends", new JsonObject { ["friend_code"] = friendCode.Trim() }, CancellationToken.None);
            InvalidateCaches();
        }

        public static async Task<List<ExternalServiceStatus>> GetServerStatusAsync(OnlineNetworkKind kind)
        {
            string server = GetActiveAccount(kind)?.Server ?? OnlineNetworkManager.GetServerUrl(kind);
            using HttpResponseMessage response = await _http.GetAsync($"{server}/api/status");
            JsonNode payload = await ParseJsonResponseAsync(response, CancellationToken.None);
            return ParseStatusTree(payload?["services"] as JsonArray);
        }

        private static List<ExternalServiceStatus> ParseStatusTree(JsonArray nodes)
        {
            List<ExternalServiceStatus> list = [];
            foreach (JsonNode node in nodes ?? [])
            {
                list.Add(new ExternalServiceStatus(
                    node?["name"]?.GetValue<string>() ?? string.Empty,
                    node?["state"]?.GetValue<string>() ?? "unknown",
                    ParseStatusTree(node?["components"] as JsonArray)));
            }

            return list;
        }

        private static void UpsertAccount(ExternalAccountRecord record)
        {
            EnsureLoaded();
            lock (_stateLock)
            {
                int idx = _accounts.FindIndex(a => a.Network == record.Network && a.Pid == record.Pid);
                if (idx >= 0)
                {
                    record.LinkedUid = _accounts[idx].LinkedUid;
                    _accounts[idx] = CloneRecord(record);
                }
                else
                {
                    _accounts.Add(CloneRecord(record));
                }

                _activePidByNetwork[record.Network] = record.Pid;
                SaveLocked();
            }

            InvalidateCaches();
            RaiseAccountsChanged();
        }

        private static void PersistUpdatedTokens(ExternalAccountRecord updated)
        {
            EnsureLoaded();
            lock (_stateLock)
            {
                ExternalAccountRecord stored = _accounts.FirstOrDefault(a => a.Network == updated.Network && a.Pid == updated.Pid);
                if (stored != null)
                {
                    stored.AccessToken = updated.AccessToken;
                    stored.RefreshToken = updated.RefreshToken;
                    stored.AccessExpiry = updated.AccessExpiry;
                    SaveLocked();
                }
            }
        }

        private static async Task<JsonNode> SendAuthenticatedJsonAsync(
            ExternalAccountRecord account,
            string endpointPath,
            JsonNode postBody,
            CancellationToken cancellationToken)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (now >= account.AccessExpiry && !string.IsNullOrEmpty(account.RefreshToken))
            {
                await RefreshTokensAsync(account, account.AccessToken, cancellationToken);
            }

            for (int attempt = 0; attempt < 2; attempt++)
            {
                string bearer = account.AccessToken;
                using HttpRequestMessage req = new(postBody == null ? HttpMethod.Get : HttpMethod.Post, account.Server + endpointPath);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                req.Headers.UserAgent.ParseAdd("OpenJinx");

                if (postBody != null)
                {
                    req.Content = new StringContent(postBody.ToJsonString(), Encoding.UTF8, "application/json");
                }

                using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken);
                if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0 && !string.IsNullOrEmpty(account.RefreshToken))
                {
                    await RefreshTokensAsync(account, bearer, cancellationToken);
                    continue;
                }

                return await ParseJsonResponseAsync(resp, cancellationToken);
            }

            throw new InvalidOperationException("Authentication failed.");
        }

        private static async Task RefreshTokensAsync(ExternalAccountRecord account, string previousToken, CancellationToken cancellationToken)
        {
            await _tokenRefreshGate.WaitAsync(cancellationToken);
            try
            {
                if (account.AccessToken != previousToken)
                {
                    return;
                }

                string clientId = ResolveOAuthClientId();
                JsonNode refreshed = await PostUrlEncodedAsync($"{account.Server}/oauth/token", new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = clientId,
                    ["refresh_token"] = account.RefreshToken,
                }, cancellationToken);

                UpdateTokens(account, refreshed);
                PersistUpdatedTokens(account);
            }
            finally
            {
                _tokenRefreshGate.Release();
            }
        }

        private static void UpdateTokens(ExternalAccountRecord record, JsonNode tokenPayload)
        {
            record.AccessToken = tokenPayload?["access_token"]?.GetValue<string>()
                ?? throw new InvalidOperationException("Server did not return an access token.");
            record.RefreshToken = tokenPayload?["refresh_token"]?.GetValue<string>() ?? record.RefreshToken;
            long expiresIn = tokenPayload?["expires_in"]?.GetValue<long>() ?? 3600;
            record.AccessExpiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(60, expiresIn - 60);
        }

        private static async Task<JsonNode> PostUrlEncodedAsync(string url, Dictionary<string, string> form, CancellationToken cancellationToken)
        {
            using FormUrlEncodedContent content = new(form);
            using HttpRequestMessage req = new(HttpMethod.Post, url) { Content = content };
            req.Headers.UserAgent.ParseAdd("OpenJinx");
            using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken);
            return await ParseJsonResponseAsync(resp, cancellationToken);
        }

        private static async Task<JsonNode> ParseJsonResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                string detail = string.Empty;
                try
                {
                    detail = JsonNode.Parse(text)?["error"]?.GetValue<string>() ?? string.Empty;
                }
                catch
                {
                }

                throw new InvalidOperationException($"{response.RequestMessage?.RequestUri?.AbsolutePath}: HTTP {(int)response.StatusCode} {detail}".TrimEnd());
            }

            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }

        private static async Task<string> ReceiveOAuthCodeAsync(
            TcpListener listener,
            string expectedState,
            string networkDisplayName,
            CancellationToken cancellationToken)
        {
            while (true)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
                await using NetworkStream stream = client.GetStream();
                using StreamReader reader = new(stream, Encoding.ASCII, false, 1024, leaveOpen: true);

                string requestLine = await reader.ReadLineAsync(cancellationToken) ?? string.Empty;
                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2 ||
                    !Uri.TryCreate("http://127.0.0.1" + parts[1], UriKind.Absolute, out Uri callbackUri) ||
                    callbackUri.AbsolutePath != OAuthCallbackPath)
                {
                    await WriteHtmlResponseAsync(stream, "404 Not Found", networkDisplayName, "Not found.", cancellationToken);
                    continue;
                }

                Dictionary<string, string> query = ParseQueryString(callbackUri.Query);
                if (!query.TryGetValue("state", out string state) || !string.Equals(state, expectedState, StringComparison.Ordinal))
                {
                    const string mismatch = "Sign-in state mismatch.";
                    await WriteHtmlResponseAsync(stream, "400 Bad Request", networkDisplayName, mismatch, cancellationToken);
                    throw new InvalidOperationException(mismatch);
                }

                if (query.TryGetValue("error", out string oauthError) && !string.IsNullOrEmpty(oauthError))
                {
                    string refused = $"Sign-in was refused ({oauthError}).";
                    await WriteHtmlResponseAsync(stream, "400 Bad Request", networkDisplayName, refused, cancellationToken);
                    throw new InvalidOperationException(refused);
                }

                if (!query.TryGetValue("code", out string code) || string.IsNullOrEmpty(code))
                {
                    const string missing = "Authorization code missing.";
                    await WriteHtmlResponseAsync(stream, "400 Bad Request", networkDisplayName, missing, cancellationToken);
                    throw new InvalidOperationException(missing);
                }

                await WriteHtmlResponseAsync(
                    stream,
                    "200 OK",
                    networkDisplayName,
                    $"Signed in to {networkDisplayName}. You can close this tab and return to OpenJinx.",
                    cancellationToken);

                return code;
            }
        }

        private static async Task WriteHtmlResponseAsync(
            NetworkStream stream,
            string statusLine,
            string title,
            string message,
            CancellationToken cancellationToken)
        {
            byte[] body = Encoding.UTF8.GetBytes(
                $"<!DOCTYPE html><meta charset=\"utf-8\"><title>{WebUtility.HtmlEncode(title)} - OpenJinx</title>" +
                $"<body style=\"font-family:sans-serif;background:#111;color:#eee;padding:32px\"><h2>{WebUtility.HtmlEncode(title)}</h2><p>{WebUtility.HtmlEncode(message)}</p></body>");
            byte[] headers = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {statusLine}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");

            await stream.WriteAsync(headers, cancellationToken);
            await stream.WriteAsync(body, cancellationToken);
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            Dictionary<string, string> map = new(StringComparer.Ordinal);
            foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                string key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
                string val = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                map[key] = val;
            }

            return map;
        }

        private static IPAddress ResolveIpv4Address(string hostOrIp)
        {
            if (string.IsNullOrWhiteSpace(hostOrIp))
            {
                throw new InvalidOperationException("Network config did not include a host address.");
            }

            if (IPAddress.TryParse(hostOrIp, out IPAddress parsed))
            {
                return parsed;
            }

            IPAddress[] addresses = Dns.GetHostAddresses(hostOrIp);
            return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
        }

        private static T RunBlocking<T>(Func<CancellationToken, Task<T>> work)
        {
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(25));
            return Task.Run(() => work(cts.Token)).GetAwaiter().GetResult();
        }

        private static string ToBase64Url(byte[] bytes)
            => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static ExternalAccountRecord CloneRecord(ExternalAccountRecord src) => new()
        {
            Network = src.Network,
            Server = src.Server,
            Pid = src.Pid,
            Username = src.Username,
            FriendCode = src.FriendCode,
            AccessToken = src.AccessToken,
            RefreshToken = src.RefreshToken,
            AccessExpiry = src.AccessExpiry,
            LinkedUid = src.LinkedUid,
        };

        private static void RaiseAccountsChanged()
        {
            try
            {
                AccountsChanged?.Invoke();
            }
            catch
            {
            }
        }

        private static void EnsureLoaded()
        {
            lock (_stateLock)
            {
                if (_loaded)
                {
                    return;
                }

                _loaded = true;
                try
                {
                    if (!File.Exists(AccountsFilePath))
                    {
                        return;
                    }

                    JsonNode root = JsonNode.Parse(File.ReadAllText(AccountsFilePath));
                    if (root is not JsonObject obj)
                    {
                        return;
                    }

                    if (obj["accounts"] is JsonArray arr)
                    {
                        foreach (JsonNode item in arr)
                        {
                            if (!OnlineNetworkManager.TryParseNetwork(item?["network"]?.GetValue<string>(), out OnlineNetworkKind kind) ||
                                kind == OnlineNetworkKind.OpenPak)
                            {
                                continue;
                            }

                            string server = OnlineNetworkManager.NormalizeServerUrl(item?["server"]?.GetValue<string>());
                            ulong pid = item?["pid"]?.GetValue<ulong>() ?? 0;
                            string refresh = item?["refresh_token"]?.GetValue<string>();
                            if (string.IsNullOrEmpty(server) || pid == 0 || string.IsNullOrEmpty(refresh))
                            {
                                continue;
                            }

                            _accounts.Add(new ExternalAccountRecord
                            {
                                Network = kind,
                                Server = server,
                                Pid = pid,
                                Username = item?["username"]?.GetValue<string>() ?? string.Empty,
                                FriendCode = item?["friend_code"]?.GetValue<string>() ?? string.Empty,
                                AccessToken = item?["access_token"]?.GetValue<string>() ?? string.Empty,
                                RefreshToken = refresh,
                                AccessExpiry = item?["access_expiry"]?.GetValue<long>() ?? 0,
                                LinkedUid = item?["linked_uid"]?.GetValue<string>() ?? string.Empty,
                            });
                        }
                    }

                    if (obj["active"] is JsonObject activeMap)
                    {
                        foreach (KeyValuePair<string, JsonNode> kv in activeMap)
                        {
                            if (OnlineNetworkManager.TryParseNetwork(kv.Key, out OnlineNetworkKind kind) &&
                                kv.Value != null &&
                                kv.Value.GetValue<ulong>() is ulong pid &&
                                pid != 0)
                            {
                                _activePidByNetwork[kind] = pid;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] Could not load {AccountsFilePath}: {ex.Message}");
                }
            }
        }

        private static void SaveLocked()
        {
            try
            {
                string dir = Path.GetDirectoryName(AccountsFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                JsonArray arr = new();
                foreach (ExternalAccountRecord a in _accounts)
                {
                    arr.Add(new JsonObject
                    {
                        ["network"] = a.Network.ToString(),
                        ["server"] = a.Server,
                        ["pid"] = a.Pid,
                        ["username"] = a.Username,
                        ["friend_code"] = a.FriendCode,
                        ["access_token"] = a.AccessToken,
                        ["refresh_token"] = a.RefreshToken,
                        ["access_expiry"] = a.AccessExpiry,
                        ["linked_uid"] = a.LinkedUid,
                    });
                }

                JsonObject activeObj = new();
                foreach (KeyValuePair<OnlineNetworkKind, ulong> kv in _activePidByNetwork)
                {
                    activeObj[kv.Key.ToString()] = kv.Value;
                }

                JsonObject root = new()
                {
                    ["accounts"] = arr,
                    ["active"] = activeObj,
                };

                File.WriteAllText(AccountsFilePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Logger.Error?.Print(LogClass.Application, $"[OpenJinx] Could not save {AccountsFilePath}: {ex.Message}");
            }
        }
    }
}
