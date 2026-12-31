using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using System;
using System.Collections.Concurrent;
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
        public string AvatarUrl { get; set; } = string.Empty;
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

    public sealed record ExternalFriendEntry(
        ulong Pid,
        string Username,
        string FriendCode,
        ExternalFriendStatus Status,
        string PlayingGame,
        string AppId = "",
        int PresenceStatus = 0,
        string PresenceDescription = "",
        string AvatarUrl = "");
    public sealed record ExternalBlockedPlayer(
        ulong Pid,
        string Username,
        string NplnAccountId,
        string AvatarUrl,
        string Badge);
    public sealed record ExternalRecentPlayer(
        ulong Pid,
        string BaasId,
        string Username,
        string AvatarUrl,
        string Badge,
        string TitleId,
        string GameName,
        long MetUnixSeconds);
    public sealed record ExternalCloudSaveInfo(
        string ApplicationId,
        long Size,
        long ModifiedUnixSeconds,
        string Info);
    public readonly record struct ExternalFriendIdentity(
        ulong BaasId,
        string Username,
        string AvatarUrl = "",
        int State = 0,
        ulong ApplicationId = 0,
        long UpdatedAt = 0,
        string RawAvatarUrl = "",
        string Server = "");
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

        // Pando Project infrastructure endpoints & root CA source.
        public const string PandoPrimaryServerIp = "38.7.24.63";
        public const string PandoNatServerIp = "18.224.159.34";
        private const string PandoRootCaUrl = "https://git.pandoproject.net/anakin/roots-launcher/raw/branch/main/romfs/sd/rootCA.pem";
        private static string PandoCaCachePath => Path.Combine(AppDataManager.BaseDirPath ?? ".", "pando_root_ca.pem");

        private static string ResolveOAuthClientId(OnlineNetworkKind kind = OnlineNetworkKind.Rustendo)
        {
            bool isPando = kind == OnlineNetworkKind.Pando;
            string envVar = isPando ? "OPENJINX_PANDO_CLIENT_ID" : "OPENJINX_RUSTENDO_CLIENT_ID";
            string fileName = isPando ? "pando_client_id.txt" : "rustendo_client_id.txt";

            string fromEnv = Environment.GetEnvironmentVariable(envVar)?.Trim();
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

                string path = Path.Combine(dir, fileName);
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

            string baked = isPando ? OpenJinxNetworkSecrets.PandoClientId : OpenJinxNetworkSecrets.RustendoClientId;
            return baked?.Trim() ?? string.Empty;
        }

        public static bool HasPandoOAuthClientId => !string.IsNullOrWhiteSpace(ResolveOAuthClientId(OnlineNetworkKind.Pando));

        private static readonly HttpClient _http = CreateHttpClient(TimeSpan.FromSeconds(15));
        private static readonly HttpClient _saveHttp = CreateHttpClient(TimeSpan.FromMinutes(3));
        private static readonly ConcurrentDictionary<string, byte[]> _avatarCache = new(StringComparer.OrdinalIgnoreCase);

        private static HttpClient CreateHttpClient(TimeSpan timeout)
        {
            HttpClient client = new() { Timeout = timeout };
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
        private static ulong _cachedIdTokenProgramId;
        private static long _cachedIdTokenExpiry;

        private static List<ExternalFriendIdentity> _cachedFriends = [];
        private static OnlineNetworkKind _cachedFriendsKind;
        private static long _cachedFriendsExpiry;
        private static readonly ConcurrentDictionary<ulong, byte[]> _friendImageCache = new();
        private static readonly ConcurrentDictionary<ulong, byte> _friendImageInFlight = new();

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

        public static ExternalAccountRecord FindAccountByLinkedUid(string uid)
        {
            if (string.IsNullOrWhiteSpace(uid))
            {
                return null;
            }

            EnsureLoaded();
            lock (_stateLock)
            {
                ExternalAccountRecord match = _accounts.FirstOrDefault(a =>
                    string.Equals(a.LinkedUid, uid, StringComparison.OrdinalIgnoreCase));
                return match != null ? CloneRecord(match) : null;
            }
        }

        public static void SetLinkedUid(OnlineNetworkKind kind, ulong pid, string uid)
        {
            EnsureLoaded();
            lock (_stateLock)
            {
                ExternalAccountRecord stored = _accounts.FirstOrDefault(a => a.Network == kind && a.Pid == pid);
                if (stored != null)
                {
                    stored.LinkedUid = uid ?? string.Empty;
                    SaveLocked();
                }
            }

            RaiseAccountsChanged();
        }

        public static async Task<byte[]> DownloadAvatarAsync(ExternalAccountRecord account)
        {
            if (account == null)
            {
                return null;
            }

            if (account.Network == OnlineNetworkKind.Pando)
            {
                if (account.Pid != 0)
                {
                    byte[] direct = await DownloadAvatarByUrlAsync(account.Server, $"/api/avatar?pid={account.Pid}");
                    if (direct is { Length: > 0 })
                    {
                        return direct;
                    }
                }

                try
                {
                    JsonNode prof = await SendAuthenticatedJsonAsync(account, "/api/profile", null, CancellationToken.None);
                    string b64 = TryGetString(prof?["profile"]?["image"]);
                    if (!string.IsNullOrWhiteSpace(b64))
                    {
                        int comma = b64.IndexOf(',');
                        if (comma >= 0)
                        {
                            b64 = b64[(comma + 1)..];
                        }

                        byte[] decoded = Convert.FromBase64String(b64);
                        return decoded.Length > 0 ? decoded : null;
                    }
                }
                catch
                {
                }

                return null;
            }

            string url = account.AvatarUrl;
            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrEmpty(account.RefreshToken))
            {
                try
                {
                    JsonNode me = await SendAuthenticatedJsonAsync(account, "/api/me", null, CancellationToken.None);
                    url = ExtractAvatarUrl(me);
                    string username = TryGetString(me?["username"]);
                    string fc = TryGetString(me?["friend_code"]);

                    if (!string.IsNullOrEmpty(url) || !string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(fc))
                    {
                        EnsureLoaded();
                        lock (_stateLock)
                        {
                            ExternalAccountRecord stored = _accounts.FirstOrDefault(a => a.Network == account.Network && a.Pid == account.Pid);
                            if (stored != null)
                            {
                                if (!string.IsNullOrEmpty(url)) stored.AvatarUrl = url;
                                if (!string.IsNullOrEmpty(username)) stored.Username = username;
                                if (!string.IsNullOrEmpty(fc)) stored.FriendCode = fc;
                                SaveLocked();
                            }
                        }

                        account.AvatarUrl = url ?? string.Empty;
                    }
                }
                catch
                {
                }
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            try
            {
                if (url.StartsWith('/'))
                {
                    url = account.Server.TrimEnd('/') + url;
                }

                using HttpRequestMessage req = new(HttpMethod.Get, url);
                if (url.StartsWith(account.Server, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(account.AccessToken))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
                }

                using HttpResponseMessage resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }

                byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
                return bytes.Length > 0 ? bytes : null;
            }
            catch
            {
                return null;
            }
        }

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
                _cachedIdTokenProgramId = 0;
                _cachedIdTokenExpiry = 0;
                _cachedFriends = [];
                _cachedFriendsExpiry = 0;
                _friendImageCache.Clear();
                _friendImageInFlight.Clear();
            }
        }

        /// <summary>
        /// Starts Pando's Discord OAuth flow and returns the Discord authorization URL to open in the user's browser.
        /// </summary>
        public static async Task<string> GetPandoDiscordAuthUrlAsync(CancellationToken cancellationToken = default)
        {
            string server = OnlineNetworkManager.DefaultServerUrl(OnlineNetworkKind.Pando);
            try
            {
                using HttpRequestMessage req = new(HttpMethod.Post, server + "/api/auth/discord/start")
                {
                    Content = new StringContent("{\"next\":\"/\"}", Encoding.UTF8, "application/json"),
                };
                req.Headers.UserAgent.ParseAdd("OpenJinx");

                using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken);
                JsonNode root = await ParseJsonResponseAsync(resp, cancellationToken);
                string url = TryGetString(root?["url"]);
                if (!string.IsNullOrEmpty(url) && url.StartsWith("https://discord.com/", StringComparison.OrdinalIgnoreCase))
                {
                    return url;
                }
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx][Pando] Could not start Discord OAuth directly: {ex.Message}");
            }

            return server + "/login";
        }

        /// <summary>
        /// Signs in to Pando using either a Discord callback ticket (#discord=&lt;64 hex&gt; or raw 64-hex ticket)
        /// or a Pando session_token from pandoproject.net after signing in with Discord in the browser.
        /// </summary>
        public static async Task<ExternalAccountRecord> SignInPandoWithTokenOrTicketAsync(
            string tokenOrTicketOrUrl,
            CancellationToken cancellationToken = default)
        {
            string input = (tokenOrTicketOrUrl ?? string.Empty).Trim().Trim('"', '\'');
            if (input.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                input = input[7..].Trim();
            }

            if (string.IsNullOrWhiteSpace(input))
            {
                throw new InvalidOperationException("Paste the Pando session token or Discord redirect URL.");
            }

            string server = OnlineNetworkManager.DefaultServerUrl(OnlineNetworkKind.Pando);
            string sessionToken = input;
            JsonNode accountNode = null;

            // Detect either full redirect URL containing #discord=<64-hex> or a bare 64-hex ticket.
            string ticket = ExtractPandoDiscordTicket(input);
            if (!string.IsNullOrEmpty(ticket))
            {
                using HttpRequestMessage exReq = new(HttpMethod.Post, server + "/api/auth/discord/exchange")
                {
                    Content = new StringContent(new JsonObject { ["ticket"] = ticket }.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                exReq.Headers.UserAgent.ParseAdd("OpenJinx");

                using HttpResponseMessage exResp = await _http.SendAsync(exReq, cancellationToken);
                JsonNode exRoot = await ParseJsonResponseAsync(exResp, cancellationToken);
                sessionToken = TryGetString(exRoot?["token"]) ?? TryGetString(exRoot?["nex_token"]);
                accountNode = exRoot?["account"] ?? exRoot;

                if (string.IsNullOrEmpty(sessionToken))
                {
                    throw new InvalidOperationException("Pando did not return a session token for that Discord ticket.");
                }
            }

            // Always verify the session token via /api/me so we get authoritative PID, username, and friend code.
            ExternalAccountRecord record = new()
            {
                Network = OnlineNetworkKind.Pando,
                Server = server,
                AccessToken = sessionToken,
                AccessExpiry = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds(),
            };

            JsonNode meRoot = await SendAuthenticatedJsonAsync(record, "/api/me", null, cancellationToken);
            JsonNode acc = meRoot?["account"] ?? accountNode ?? meRoot;

            record.Pid = TryGetUlong(acc?["pid"]) ?? TryGetUlong(acc?["id"]) ?? 0;
            if (record.Pid == 0)
            {
                throw new InvalidOperationException("Pando session token is invalid or expired.");
            }

            record.Username = TryGetString(acc?["username"]) ?? TryGetString(acc?["name"]) ?? $"Player-{record.Pid}";
            record.FriendCode = TryGetString(acc?["friend_code"]) ?? string.Empty;
            record.AvatarUrl = ExtractAvatarUrl(acc);
            if (string.IsNullOrEmpty(record.AvatarUrl) && record.Pid != 0)
            {
                record.AvatarUrl = $"/api/avatar?pid={record.Pid}";
            }

            UpsertAccount(record);
            Logger.Info?.Print(LogClass.Application, $"[OpenJinx][Pando] Signed in via Discord/token as {record.Username} (PID {record.Pid})");
            return CloneRecord(record);
        }

        public static string ExtractPandoDiscordTicket(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return null;
            }

            string trimmed = input.Trim();
            int marker = trimmed.IndexOf("#discord=", StringComparison.OrdinalIgnoreCase);
            string candidate = marker >= 0 ? trimmed[(marker + 9)..] : trimmed;
            int amp = candidate.IndexOfAny(['&', '?', ' ', '\r', '\n']);
            if (amp >= 0)
            {
                candidate = candidate[..amp];
            }

            if (candidate.Length == 64 && candidate.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
            {
                return candidate.ToLowerInvariant();
            }

            return null;
        }

        /// <summary>
        /// Signs in to a credential-based network (Pando Project) using email and password.
        /// </summary>
        public static async Task<ExternalAccountRecord> SignInWithCredentialsAsync(
            OnlineNetworkKind kind,
            string email,
            string password,
            CancellationToken cancellationToken)
        {
            if (kind != OnlineNetworkKind.Pando)
            {
                throw new InvalidOperationException($"Use the {OnlineNetworkManager.DisplayName(kind)} sign-in flow instead.");
            }

            string server = OnlineNetworkManager.DefaultServerUrl(kind);
            JsonObject payload = new()
            {
                ["login"] = (email ?? string.Empty).Trim(),
                ["password"] = password ?? string.Empty,
            };

            using HttpRequestMessage req = new(HttpMethod.Post, server + "/api/login")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
            };

            using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken);
            JsonNode root = await ParseJsonResponseAsync(resp, cancellationToken);

            string token = TryGetString(root?["token"]) ?? TryGetString(root?["nex_token"]);
            if (string.IsNullOrEmpty(token))
            {
                throw new InvalidOperationException("Pando did not return a session token.");
            }

            JsonNode acct = root?["account"] ?? root;
            ulong pid = TryGetUlong(acct?["pid"])
                ?? throw new InvalidOperationException("Pando did not return an account PID.");

            ExternalAccountRecord record = new()
            {
                Network = OnlineNetworkKind.Pando,
                Server = server,
                Pid = pid,
                Username = TryGetString(acct?["username"]) ?? TryGetString(acct?["nickname"]) ?? $"Player-{pid}",
                FriendCode = TryGetString(acct?["friend_code"]) ?? TryGetString(acct?["friendCode"]) ?? string.Empty,
                AccessToken = token,
                RefreshToken = TryGetString(root?["nex_token"]) ?? string.Empty,
                AccessExpiry = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds(),
            };

            UpsertAccount(record);
            Logger.Info?.Print(LogClass.Application, $"[OpenJinx][Pando] Signed in as {record.Username} (PID {record.Pid})");
            return CloneRecord(record);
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

            int bindPort = kind == OnlineNetworkKind.Pando ? 0 : OAuthCallbackPort;
            using TcpListener listener = new(IPAddress.Loopback, bindPort);
            try
            {
                listener.Start();
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                throw new InvalidOperationException($"Loopback port {bindPort} is already in use. Close any other sign-in window and try again.", ex);
            }

            int actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            string redirectUri = $"http://127.0.0.1:{actualPort}{OAuthCallbackPath}";

            string clientId = ResolveOAuthClientId(kind);
            if (string.IsNullOrEmpty(clientId))
            {
                throw new InvalidOperationException($"No {OnlineNetworkManager.DisplayName(kind)} OAuth Client ID is configured in this build.");
            }

            string authUrl = kind == OnlineNetworkKind.Pando
                ? $"{server}/connect" +
                  $"?client_id={Uri.EscapeDataString(clientId)}" +
                  $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                  $"&state={Uri.EscapeDataString(stateToken)}" +
                  $"&code_challenge={Uri.EscapeDataString(challenge)}" +
                  $"&code_challenge_method=S256"
                : $"{server}/oauth/authorize?response_type=code" +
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

            Dictionary<string, string> tokenForm = new()
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["code"] = code,
                ["code_verifier"] = verifier,
            };

            if (kind == OnlineNetworkKind.Pando)
            {
                tokenForm["device_id"] = Environment.MachineName;
                tokenForm["device_name"] = "OpenJinx";
            }

            string tokenEndpoint = kind == OnlineNetworkKind.Pando ? $"{server}/api/oauth/token" : $"{server}/oauth/token";
            JsonNode tokenResponse = await PostUrlEncodedAsync(tokenEndpoint, tokenForm, cancellationToken);

            ExternalAccountRecord record = new()
            {
                Network = kind,
                Server = server,
            };

            if (kind == OnlineNetworkKind.Pando)
            {
                record.AccessToken = TryGetString(tokenResponse?["access_token"])
                    ?? TryGetString(tokenResponse?["token"])
                    ?? throw new InvalidOperationException("Pando did not return an OAuth access token.");
                record.RefreshToken = TryGetString(tokenResponse?["refresh_token"]) ?? string.Empty;
                long expiresIn = (long)(TryGetUlong(tokenResponse?["expires_in"]) ?? (30L * 24 * 3600));
                record.AccessExpiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(60, expiresIn - 60);

                JsonNode acc = tokenResponse?["account"];
                if (acc == null)
                {
                    JsonNode me = await SendAuthenticatedJsonAsync(record, "/api/me", null, cancellationToken);
                    acc = me?["account"] ?? me;
                }

                record.Pid = TryGetUlong(acc?["pid"]) ?? throw new InvalidOperationException("Pando response did not include an account PID.");
                record.Username = TryGetString(acc?["username"]) ?? $"Player-{record.Pid}";
                record.FriendCode = TryGetString(acc?["friend_code"]) ?? string.Empty;
                record.AvatarUrl = ExtractAvatarUrl(acc);
                if (string.IsNullOrEmpty(record.AvatarUrl) && record.Pid != 0)
                {
                    record.AvatarUrl = $"/api/avatar?pid={record.Pid}";
                }
            }
            else
            {
                UpdateTokens(record, tokenResponse);

                JsonNode profile = await SendAuthenticatedJsonAsync(record, "/api/me", null, cancellationToken);
                record.Pid = TryGetUlong(profile?["pid"]) ?? throw new InvalidOperationException("Server response did not include an account PID.");
                record.Username = TryGetString(profile?["username"]) ?? $"Player-{record.Pid}";
                record.FriendCode = TryGetString(profile?["friend_code"]) ?? string.Empty;
                record.AvatarUrl = ExtractAvatarUrl(profile);
            }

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

            if (removed != null && removed.Network == OnlineNetworkKind.Rustendo && !string.IsNullOrEmpty(removed.AccessToken))
            {
                try
                {
                    await SendAuthenticatedJsonAsync(removed, "/api/presence", new JsonObject { ["status"] = 0, ["app_id"] = string.Empty }, CancellationToken.None);
                }
                catch
                {
                }
            }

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
                    if (kind == OnlineNetworkKind.Pando)
                    {
                        _cachedEndpoints = new ExternalNetworkEndpoints
                        {
                            Network = OnlineNetworkKind.Pando,
                            ServerAddress = IPAddress.Parse(PandoPrimaryServerIp),
                            NatAddress = IPAddress.Parse(PandoNatServerIp),
                            CaCertificate = LoadOrFetchPandoCa(),
                        };

                        Logger.Info?.Print(LogClass.Application, $"[OpenJinx][Pando] Network endpoints ready ({PandoPrimaryServerIp}, NAT {PandoNatServerIp})");
                        return _cachedEndpoints;
                    }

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

        private static X509Certificate2 LoadOrFetchPandoCa()
        {
            try
            {
                string pem = File.Exists(PandoCaCachePath) ? File.ReadAllText(PandoCaCachePath) : null;
                if (string.IsNullOrWhiteSpace(pem))
                {
                    pem = RunBlocking(async ct => await _http.GetStringAsync(PandoRootCaUrl, ct));
                    if (!string.IsNullOrWhiteSpace(pem))
                    {
                        string dir = Path.GetDirectoryName(PandoCaCachePath);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            Directory.CreateDirectory(dir);
                        }

                        File.WriteAllText(PandoCaCachePath, pem);
                    }
                }

                return string.IsNullOrWhiteSpace(pem) ? null : X509Certificate2.CreateFromPem(pem);
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx][Pando] Could not load Pando root CA: {ex.Message}");
                return null;
            }
        }

        public static string GetActiveIdToken(ulong programId = 0)
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            if (kind == OnlineNetworkKind.OpenPak)
            {
                return null;
            }

            if (programId == 0 && !string.IsNullOrEmpty(OnlineFriends.CurrentTitleId) &&
                ulong.TryParse(OnlineFriends.CurrentTitleId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong activeTid))
            {
                programId = activeTid;
            }

            lock (_cacheLock)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!string.IsNullOrEmpty(_cachedIdToken) &&
                    _cachedIdTokenKind == kind &&
                    (kind != OnlineNetworkKind.Pando || _cachedIdTokenProgramId == programId) &&
                    now < _cachedIdTokenExpiry)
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
                    if (kind == OnlineNetworkKind.Pando)
                    {
                        if (programId == 0)
                        {
                            Logger.Warning?.Print(LogClass.Application, "[OpenJinx][Pando] Cannot fetch game token without an active title ID.");
                            return null;
                        }

                        JsonObject body = new() { ["title_id"] = $"{programId:x16}" };
                        JsonNode pandoPayload = RunBlocking(ct => SendAuthenticatedJsonAsync(account, "/api/game-token", body, ct));
                        _cachedIdToken = TryGetString(pandoPayload?["token"]);
                        _cachedIdTokenKind = kind;
                        _cachedIdTokenProgramId = programId;
                        long pandoExpiresIn = (long)(TryGetUlong(pandoPayload?["expires_in"]) ?? 900);
                        _cachedIdTokenExpiry = now + Math.Max(30, pandoExpiresIn - 60);
                        Logger.Info?.Print(LogClass.Application, $"[OpenJinx][Pando] Fetched game token for {programId:x16} (present={!string.IsNullOrEmpty(_cachedIdToken)}, expiresIn={pandoExpiresIn}s)");
                        return _cachedIdToken;
                    }

                    JsonNode payload = RunBlocking(ct => SendAuthenticatedJsonAsync(account, "/api/game/id-token", null, ct));
                    _cachedIdToken = payload?["id_token"]?.GetValue<string>();
                    _cachedIdTokenKind = kind;
                    _cachedIdTokenProgramId = programId;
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

                // If we already have cached friends for this network, return them immediately
                // and refresh asynchronously so Horizon IPC calls (e.g. UpdateFriendInfo) never
                // stall for seconds or race with emulation shutdown.
                if (_cachedFriendsKind == kind && _cachedFriends.Count > 0)
                {
                    _cachedFriendsExpiry = now + 30;
                    _ = Task.Run(() => RefreshActiveFriendIdentities(kind));
                    return _cachedFriends;
                }

                return RefreshActiveFriendIdentities(kind);
            }
        }

        private static List<ExternalFriendIdentity> RefreshActiveFriendIdentities(OnlineNetworkKind kind)
        {
            ExternalAccountRecord account = GetActiveAccount(kind);
            if (account == null)
            {
                return [];
            }

            try
            {
                string serverBase = (account.Server ?? OnlineNetworkManager.GetServerUrl(kind)).TrimEnd('/');
                JsonNode payload = RunBlocking(ct => SendAuthenticatedJsonAsync(account, "/api/friends", null, ct));
                List<ExternalFriendIdentity> parsed = [];
                foreach (JsonNode item in payload?["friends"] as JsonArray ?? [])
                {
                    ulong friendPid = TryGetUlong(item?["pid"]) ?? 0;
                    string hexId = TryGetString(item?["baas_id"]);
                    ulong resolvedId = 0;
                    if (!string.IsNullOrEmpty(hexId) &&
                        ulong.TryParse(hexId, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong baasId))
                    {
                        resolvedId = baasId;
                    }
                    else if (friendPid != 0)
                    {
                        resolvedId = friendPid;
                    }

                    if (resolvedId == 0)
                    {
                        continue;
                    }

                    string avatarUrl = ExtractAvatarUrl(item);
                    if (string.IsNullOrEmpty(avatarUrl) && kind == OnlineNetworkKind.Pando && friendPid != 0)
                    {
                        avatarUrl = $"/api/avatar?pid={friendPid}";
                    }

                    string localAvatarUrl = OnlineLocalImages.ExternalAvatarUrl(
                        kind,
                        friendPid != 0 ? friendPid : resolvedId,
                        serverBase,
                        avatarUrl);

                    JsonNode presence = item?["presence"];
                    int state = (int)(TryGetUlong(presence?["status"]) ?? 0);
                    string stateStr = TryGetString(presence?["state"]) ?? TryGetString(item?["status"]);
                    if (state == 0 && !string.IsNullOrEmpty(stateStr))
                    {
                        if (stateStr.Equals("ONLINE_PLAY", StringComparison.OrdinalIgnoreCase) ||
                            stateStr.Equals("PLAYING", StringComparison.OrdinalIgnoreCase))
                        {
                            state = 2;
                        }
                        else if (stateStr.Equals("ONLINE", StringComparison.OrdinalIgnoreCase))
                        {
                            state = 1;
                        }
                    }

                    bool onlinePlay = item?["online_play"] is JsonValue ov && ov.TryGetValue(out bool op) && op;
                    bool isOnlineFlag = (item?["online"] is JsonValue onv && onv.TryGetValue(out bool onFlag) && onFlag) ||
                                        (item?["is_online"] is JsonValue ionv && ionv.TryGetValue(out bool ionFlag) && ionFlag);
                    string appIdStr = TryGetString(presence?["app_id"])
                        ?? TryGetString(presence?["title_id"])
                        ?? TryGetString(presence?["game_id"])
                        ?? TryGetString(item?["app_id"])
                        ?? TryGetString(item?["playing"])
                        ?? string.Empty;

                    if (state == 0 && onlinePlay)
                    {
                        state = 2;
                    }
                    else if (state == 0 && (isOnlineFlag || !string.IsNullOrEmpty(appIdStr)))
                    {
                        state = 1;
                    }

                    ulong appId = 0;
                    if (!string.IsNullOrEmpty(appIdStr))
                    {
                        string cleanHex = appIdStr.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? appIdStr[2..] : appIdStr;
                        ulong.TryParse(cleanHex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out appId);
                    }

                    long updatedAt = state != 0 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;

                    parsed.Add(new ExternalFriendIdentity(
                        resolvedId,
                        TryGetString(item?["username"]) ?? TryGetString(item?["name"]) ?? string.Empty,
                        localAvatarUrl,
                        state,
                        appId,
                        updatedAt,
                        avatarUrl ?? string.Empty,
                        serverBase));
                }

                lock (_cacheLock)
                {
                    _cachedFriends = parsed;
                    _cachedFriendsKind = kind;
                    _cachedFriendsExpiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30;
                }

                // Pre-warm 256x256 JPEG avatars in the background so qLaunch GetFriendProfileImage
                // hits the cache immediately without stalling IPC.
                foreach (ExternalFriendIdentity friend in parsed)
                {
                    PrewarmFriendImage(friend);
                }

                return parsed;
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx][{OnlineNetworkManager.DisplayName(kind)}] Could not fetch friends: {ex.Message}");
                lock (_cacheLock)
                {
                    _cachedFriendsExpiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 15;
                    return _cachedFriends;
                }
            }
        }

        private static void PrewarmFriendImage(ExternalFriendIdentity friend)
        {
            if (friend.BaasId == 0 || _friendImageCache.ContainsKey(friend.BaasId))
            {
                return;
            }

            if (!_friendImageInFlight.TryAdd(friend.BaasId, 1))
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await FetchAndCacheFriendImageAsync(friend);
                }
                finally
                {
                    _friendImageInFlight.TryRemove(friend.BaasId, out _);
                }
            });
        }

        private static async Task<byte[]> FetchAndCacheFriendImageAsync(ExternalFriendIdentity friend)
        {
            try
            {
                byte[] raw = !string.IsNullOrEmpty(friend.RawAvatarUrl)
                    ? await DownloadAvatarByUrlAsync(friend.Server, friend.RawAvatarUrl)
                    : null;

                byte[] jpeg = raw is { Length: > 0 }
                    ? OnlineImages.Fit(raw, 256)
                    : null;

                jpeg ??= OnlineImages.Default(friend.BaasId, 256);

                if (jpeg is { Length: > 0 })
                {
                    _friendImageCache[friend.BaasId] = jpeg;
                }

                return jpeg;
            }
            catch
            {
                return OnlineImages.Default(friend.BaasId, 256);
            }
        }

        public static byte[] GetFriendProfileImageCachedOrKick(ulong friendId)
        {
            if (friendId == 0)
            {
                return null;
            }

            if (_friendImageCache.TryGetValue(friendId, out byte[] cached))
            {
                return cached;
            }

            ExternalFriendIdentity match = default;
            bool found = false;
            lock (_cacheLock)
            {
                foreach (ExternalFriendIdentity f in _cachedFriends)
                {
                    if (f.BaasId == friendId)
                    {
                        match = f;
                        found = true;
                        break;
                    }
                }
            }

            if (!found)
            {
                return OnlineImages.Default(friendId, 256);
            }

            PrewarmFriendImage(match);
            return OnlineImages.Default(friendId, 256);
        }

        public static async Task<byte[]> DownloadAvatarByUrlAsync(string server, string avatarUrl, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(avatarUrl))
            {
                return null;
            }

            string url = avatarUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         avatarUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? avatarUrl
                : (server?.TrimEnd('/') ?? string.Empty) + (avatarUrl.StartsWith('/') ? avatarUrl : "/" + avatarUrl);

            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (_avatarCache.TryGetValue(url, out byte[] cached))
            {
                return cached;
            }

            try
            {
                using HttpRequestMessage req = new(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd("OpenJinx");
                using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }

                byte[] bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
                if (bytes is { Length: > 0 })
                {
                    _avatarCache[url] = bytes;
                    return bytes;
                }
            }
            catch
            {
            }

            return null;
        }

        private static async Task<Dictionary<string, string>> FetchGameTitleMapAsync(ExternalAccountRecord account)
        {
            Dictionary<string, string> titleNames = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                JsonNode gamesNode = await SendAuthenticatedJsonAsync(account, "/api/games", null, CancellationToken.None);
                foreach (JsonNode game in gamesNode as JsonArray ?? [])
                {
                    string tid = TryGetString(game?["title_id"]);
                    string name = TryGetString(game?["name"]);
                    if (!string.IsNullOrEmpty(tid) && !string.IsNullOrEmpty(name))
                    {
                        titleNames[tid] = name;
                    }
                }
            }
            catch
            {
            }

            return titleNames;
        }

        public static async Task<List<ExternalFriendEntry>> GetFriendsAsync(OnlineNetworkKind kind)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonNode friendsNode = await SendAuthenticatedJsonAsync(account, "/api/friends", null, CancellationToken.None);
            Dictionary<string, string> titleNames = await FetchGameTitleMapAsync(account);

            List<ExternalFriendEntry> results = [];
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            void Append(string property, ExternalFriendStatus? forcedStatus)
            {
                foreach (JsonNode entry in friendsNode?[property] as JsonArray ?? [])
                {
                    ulong pid = TryGetUlong(entry?["pid"]) ?? 0;
                    string username = TryGetString(entry?["username"]) ?? TryGetString(entry?["name"]) ?? "Unknown";
                    string friendCode = TryGetString(entry?["friend_code"]) ?? string.Empty;
                    string dedupeKey = $"{(int)(forcedStatus ?? ExternalFriendStatus.Offline)}:{(pid != 0 ? pid.ToString(CultureInfo.InvariantCulture) : friendCode)}:{username}";
                    if (!seen.Add(dedupeKey))
                    {
                        continue;
                    }

                    string avatarUrl = ExtractAvatarUrl(entry);
                    if (string.IsNullOrEmpty(avatarUrl) && kind == OnlineNetworkKind.Pando && pid != 0)
                    {
                        avatarUrl = $"/api/avatar?pid={pid}";
                    }

                    JsonNode presence = entry?["presence"];
                    int presenceStatus = (int)(TryGetUlong(presence?["status"]) ?? 0);
                    string appId = TryGetString(presence?["app_id"]) ?? TryGetString(entry?["playing"]) ?? string.Empty;
                    string description = TryGetString(presence?["description"]) ?? string.Empty;
                    bool onlinePlay = entry?["online_play"] is JsonValue ov && ov.TryGetValue(out bool op) && op;
                    if (presenceStatus == 0 && onlinePlay)
                    {
                        presenceStatus = 2;
                    }
                    else if (presenceStatus == 0 && !string.IsNullOrEmpty(appId))
                    {
                        presenceStatus = 1;
                    }

                    bool isOnline = presenceStatus != 0;
                    string gameName = string.IsNullOrEmpty(appId)
                        ? null
                        : titleNames.GetValueOrDefault(appId) ?? appId;

                    results.Add(new ExternalFriendEntry(
                        pid,
                        username,
                        friendCode,
                        forcedStatus ?? (isOnline ? ExternalFriendStatus.Online : ExternalFriendStatus.Offline),
                        gameName,
                        appId,
                        forcedStatus.HasValue ? 0 : presenceStatus,
                        forcedStatus.HasValue ? string.Empty : description,
                        avatarUrl));
                }
            }

            // Rustendo uses "incoming"/"outgoing" (and may also include legacy "requests"/"sent" aliases);
            // Pando uses "requests"/"sent". Prefer the primary key and deduplicate across aliases.
            if (friendsNode?["incoming"] is JsonArray)
            {
                Append("incoming", ExternalFriendStatus.IncomingRequest);
            }
            else
            {
                Append("requests", ExternalFriendStatus.IncomingRequest);
            }

            Append("friends", null);

            if (friendsNode?["outgoing"] is JsonArray)
            {
                Append("outgoing", ExternalFriendStatus.OutgoingRequest);
            }
            else
            {
                Append("sent", ExternalFriendStatus.OutgoingRequest);
            }

            return results;
        }

        private static JsonObject BuildFriendTargetBody(ulong pid, string friendCode)
        {
            string code = friendCode?.Trim();
            if (!string.IsNullOrEmpty(code))
            {
                return new JsonObject { ["friend_code"] = code };
            }

            if (pid != 0)
            {
                return new JsonObject { ["pid"] = pid };
            }

            throw new InvalidOperationException("A friend code or player PID is required.");
        }

        public static async Task AddFriendAsync(OnlineNetworkKind kind, string friendCode, ulong pid = 0)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            string endpoint = kind == OnlineNetworkKind.Rustendo ? "/api/friends/request" : "/api/friends";
            await SendAuthenticatedJsonAsync(account, endpoint, BuildFriendTargetBody(pid, friendCode), CancellationToken.None);
            InvalidateCaches();
        }

        public static async Task AcceptFriendAsync(OnlineNetworkKind kind, ulong pid, string friendCode = null)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonObject body = kind == OnlineNetworkKind.Pando
                ? new JsonObject { ["pid"] = pid }
                : BuildFriendTargetBody(pid, friendCode);
            await SendAuthenticatedJsonAsync(account, "/api/friends/accept", body, CancellationToken.None);
            InvalidateCaches();
        }

        public static async Task DeclineFriendAsync(OnlineNetworkKind kind, ulong pid, string friendCode = null)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            if (kind == OnlineNetworkKind.Pando)
            {
                await SendAuthenticatedJsonAsync(account, "/api/friends/decline", new JsonObject { ["pid"] = pid }, CancellationToken.None);
            }
            else
            {
                await SendAuthenticatedJsonAsync(account, "/api/friends/remove", BuildFriendTargetBody(pid, friendCode), CancellationToken.None);
            }

            InvalidateCaches();
        }

        public static async Task RemoveFriendAsync(OnlineNetworkKind kind, ulong pid, string friendCode = null)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonObject body = kind == OnlineNetworkKind.Pando
                ? new JsonObject { ["pid"] = pid }
                : BuildFriendTargetBody(pid, friendCode);
            await SendAuthenticatedJsonAsync(account, "/api/friends/remove", body, CancellationToken.None);
            InvalidateCaches();
        }

        public static async Task BlockPlayerAsync(OnlineNetworkKind kind, ulong pid, string friendCode = null)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonObject body = kind == OnlineNetworkKind.Pando
                ? new JsonObject { ["pid"] = pid }
                : BuildFriendTargetBody(pid, friendCode);
            await SendAuthenticatedJsonAsync(account, "/api/friends/block", body, CancellationToken.None);
            InvalidateCaches();
        }

        public static async Task UnblockPlayerAsync(OnlineNetworkKind kind, ulong pid, string friendCode = null)
        {
            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            await SendAuthenticatedJsonAsync(account, "/api/friends/unblock", BuildFriendTargetBody(pid, friendCode), CancellationToken.None);
            InvalidateCaches();
        }

        public static async Task<List<ExternalBlockedPlayer>> GetBlockedPlayersAsync(OnlineNetworkKind kind)
        {
            if (kind != OnlineNetworkKind.Rustendo)
            {
                return [];
            }

            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonNode payload = await SendAuthenticatedJsonAsync(account, "/api/friends/blocked", null, CancellationToken.None);
            List<ExternalBlockedPlayer> results = [];
            foreach (JsonNode item in payload?["blocked"] as JsonArray ?? [])
            {
                ulong pid = TryGetUlong(item?["pid"]) ?? 0;
                if (pid == 0)
                {
                    continue;
                }

                results.Add(new ExternalBlockedPlayer(
                    pid,
                    TryGetString(item?["username"]) ?? $"Player-{pid}",
                    TryGetString(item?["npln_account_id"]) ?? string.Empty,
                    ExtractAvatarUrl(item),
                    TryGetString(item?["badge"]) ?? string.Empty));
            }

            return results;
        }

        public static async Task<List<ExternalRecentPlayer>> GetRecentPlayersAsync(OnlineNetworkKind kind)
        {
            if (kind != OnlineNetworkKind.Rustendo)
            {
                return [];
            }

            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonNode payload = await SendAuthenticatedJsonAsync(account, "/api/recent-players", null, CancellationToken.None);
            Dictionary<string, string> titleNames = await FetchGameTitleMapAsync(account);
            List<ExternalRecentPlayer> results = [];

            foreach (JsonNode item in payload?["players"] as JsonArray ?? [])
            {
                ulong pid = TryGetUlong(item?["pid"]) ?? 0;
                if (pid == 0)
                {
                    continue;
                }

                string titleId = TryGetString(item?["title_id"]) ?? string.Empty;
                string gameName = string.IsNullOrEmpty(titleId)
                    ? string.Empty
                    : titleNames.GetValueOrDefault(titleId) ?? titleId;

                results.Add(new ExternalRecentPlayer(
                    pid,
                    TryGetString(item?["baas_id"]) ?? TryGetString(item?["npln_account_id"]) ?? string.Empty,
                    TryGetString(item?["username"]) ?? $"Player-{pid}",
                    ExtractAvatarUrl(item),
                    TryGetString(item?["badge"]) ?? string.Empty,
                    titleId,
                    gameName,
                    (long)(TryGetUlong(item?["met"]) ?? 0)));
            }

            return results;
        }

        public static string ClampPresenceDescription(string description)
        {
            if (string.IsNullOrWhiteSpace(description))
            {
                return null;
            }

            StringBuilder cleaned = new(description.Length);
            foreach (char c in description)
            {
                if (!char.IsControl(c))
                {
                    cleaned.Append(c);
                }
            }

            string text = cleaned.ToString().Trim();
            if (text.Length == 0)
            {
                return null;
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            if (utf8.Length <= 64)
            {
                return text;
            }

            // Trim down to <= 64 UTF-8 bytes without splitting a surrogate/character.
            int len = text.Length;
            while (len > 0 && Encoding.UTF8.GetByteCount(text, 0, len) > 64)
            {
                len--;
            }

            return len > 0 ? text[..len] : null;
        }

        public static async Task PublishPresenceAsync(
            int status,
            string appId,
            string description = null,
            string appFieldBase64 = null,
            CancellationToken cancellationToken = default)
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            if (kind != OnlineNetworkKind.Rustendo && kind != OnlineNetworkKind.Pando)
            {
                return;
            }

            ExternalAccountRecord account = GetActiveAccount(kind);
            if (account == null)
            {
                return;
            }

            int clampedStatus = Math.Clamp(status, 0, 2);
            string normalizedAppId = string.IsNullOrWhiteSpace(appId) ? string.Empty : appId.Trim().ToLowerInvariant();
            if (normalizedAppId.Length != 16)
            {
                normalizedAppId = string.Empty;
            }

            JsonObject body = new()
            {
                ["status"] = clampedStatus,
                ["app_id"] = normalizedAppId,
            };

            if (clampedStatus > 0)
            {
                string cleanDesc = ClampPresenceDescription(description);
                if (!string.IsNullOrEmpty(cleanDesc))
                {
                    body["description"] = cleanDesc;
                }

                if (!string.IsNullOrWhiteSpace(appFieldBase64))
                {
                    try
                    {
                        byte[] decoded = Convert.FromBase64String(appFieldBase64);
                        if (decoded.Length > 0 && decoded.Length <= 192)
                        {
                            body["app_field"] = Convert.ToBase64String(decoded);
                        }
                    }
                    catch
                    {
                    }
                }
            }

            try
            {
                await SendAuthenticatedJsonAsync(account, "/api/presence", body, cancellationToken);
            }
            catch (Exception ex)
            {
                Logger.Debug?.Print(LogClass.Application, $"[OpenJinx][Rustendo] Presence update failed: {ex.Message}");
            }
        }

        public static async Task<List<ExternalCloudSaveInfo>> ListCloudSavesAsync(OnlineNetworkKind kind, CancellationToken cancellationToken = default)
        {
            if (kind != OnlineNetworkKind.Rustendo)
            {
                return [];
            }

            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            JsonNode payload = await SendAuthenticatedJsonAsync(account, "/api/saves", null, cancellationToken);
            List<ExternalCloudSaveInfo> list = [];
            foreach (JsonNode item in payload?["saves"] as JsonArray ?? [])
            {
                string appId = TryGetString(item?["application_id"]);
                if (string.IsNullOrWhiteSpace(appId))
                {
                    continue;
                }

                list.Add(new ExternalCloudSaveInfo(
                    appId.ToLowerInvariant(),
                    (long)(TryGetUlong(item?["size"]) ?? 0),
                    (long)(TryGetUlong(item?["modified"]) ?? 0),
                    TryGetString(item?["info"]) ?? string.Empty));
            }

            return list;
        }

        public static async Task<byte[]> DownloadCloudSaveAsync(OnlineNetworkKind kind, string applicationId, CancellationToken cancellationToken = default)
        {
            if (kind != OnlineNetworkKind.Rustendo)
            {
                throw new InvalidOperationException($"Cloud saves API is not supported on {OnlineNetworkManager.DisplayName(kind)}.");
            }

            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            string normalized = NormalizeTitleId(applicationId);
            using HttpResponseMessage resp = await SendAuthenticatedRawAsync(
                _saveHttp,
                account,
                HttpMethod.Get,
                $"/api/saves/{normalized}",
                null,
                null,
                cancellationToken);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!resp.IsSuccessStatusCode)
            {
                await ParseJsonResponseAsync(resp, cancellationToken);
            }

            return await resp.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        public static async Task UploadCloudSaveAsync(
            OnlineNetworkKind kind,
            string applicationId,
            byte[] data,
            string saveInfo = null,
            CancellationToken cancellationToken = default)
        {
            if (kind != OnlineNetworkKind.Rustendo)
            {
                throw new InvalidOperationException($"Cloud saves API is not supported on {OnlineNetworkManager.DisplayName(kind)}.");
            }

            if (data == null || data.Length == 0)
            {
                throw new InvalidOperationException("Save archive is empty.");
            }

            const int maxSaveBytes = 40 * 1024 * 1024;
            if (data.Length > maxSaveBytes)
            {
                throw new InvalidOperationException($"Save archive is {data.Length / (1024.0 * 1024.0):0.0} MiB, exceeding Rustendo's 40 MiB cloud save limit.");
            }

            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            string normalized = NormalizeTitleId(applicationId);
            Dictionary<string, string> headers = null;
            if (!string.IsNullOrWhiteSpace(saveInfo))
            {
                string sanitized = new(saveInfo.Where(c => c >= 0x20 && c <= 0x7E).ToArray());
                if (sanitized.Length > 4096)
                {
                    sanitized = sanitized[..4096];
                }

                if (sanitized.Length > 0)
                {
                    headers = new Dictionary<string, string> { ["X-Save-Info"] = sanitized };
                }
            }

            using HttpResponseMessage resp = await SendAuthenticatedRawAsync(
                _saveHttp,
                account,
                HttpMethod.Put,
                $"/api/saves/{normalized}",
                data,
                headers,
                cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                await ParseJsonResponseAsync(resp, cancellationToken);
            }
        }

        public static async Task DeleteCloudSaveAsync(OnlineNetworkKind kind, string applicationId, CancellationToken cancellationToken = default)
        {
            if (kind != OnlineNetworkKind.Rustendo)
            {
                throw new InvalidOperationException($"Cloud saves API is not supported on {OnlineNetworkManager.DisplayName(kind)}.");
            }

            ExternalAccountRecord account = GetActiveAccount(kind)
                ?? throw new InvalidOperationException($"Not signed in to {OnlineNetworkManager.DisplayName(kind)}.");

            string normalized = NormalizeTitleId(applicationId);
            using HttpResponseMessage resp = await SendAuthenticatedRawAsync(
                _saveHttp,
                account,
                HttpMethod.Delete,
                $"/api/saves/{normalized}",
                null,
                null,
                cancellationToken);

            if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NotFound)
            {
                await ParseJsonResponseAsync(resp, cancellationToken);
            }
        }

        private static string NormalizeTitleId(string applicationId)
        {
            string normalized = (applicationId ?? string.Empty).Trim().ToLowerInvariant();
            if (normalized.Length != 16 || !ulong.TryParse(normalized, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            {
                throw new InvalidOperationException($"Invalid title ID '{applicationId}'.");
            }

            return normalized;
        }

        private static async Task<HttpResponseMessage> SendAuthenticatedRawAsync(
            HttpClient client,
            ExternalAccountRecord account,
            HttpMethod method,
            string endpointPath,
            byte[] bodyBytes,
            Dictionary<string, string> extraHeaders,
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
                using HttpRequestMessage req = new(method, account.Server + endpointPath);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                req.Headers.UserAgent.ParseAdd("OpenJinx");

                if (extraHeaders != null)
                {
                    foreach (KeyValuePair<string, string> kv in extraHeaders)
                    {
                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    }
                }

                if (bodyBytes != null)
                {
                    req.Content = new ByteArrayContent(bodyBytes);
                    req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                }

                HttpResponseMessage resp = await client.SendAsync(req, cancellationToken);
                if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0 && !string.IsNullOrEmpty(account.RefreshToken))
                {
                    resp.Dispose();
                    await RefreshTokensAsync(account, bearer, cancellationToken);
                    continue;
                }

                return resp;
            }

            throw new InvalidOperationException("Authentication failed.");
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
                // Always check the authoritative stored record, not the caller's clone, so concurrent
                // requests never submit the same single-use refresh token twice.
                EnsureLoaded();
                lock (_stateLock)
                {
                    ExternalAccountRecord stored = _accounts.FirstOrDefault(a => a.Network == account.Network && a.Pid == account.Pid);
                    if (stored != null && !string.Equals(stored.AccessToken, previousToken, StringComparison.Ordinal))
                    {
                        account.AccessToken = stored.AccessToken;
                        account.RefreshToken = stored.RefreshToken;
                        account.AccessExpiry = stored.AccessExpiry;
                        return;
                    }

                    if (stored != null && !string.IsNullOrEmpty(stored.RefreshToken))
                    {
                        account.RefreshToken = stored.RefreshToken;
                    }
                }

                string clientId = ResolveOAuthClientId();
                JsonNode refreshed;
                try
                {
                    refreshed = await PostUrlEncodedAsync($"{account.Server}/oauth/token", new Dictionary<string, string>
                    {
                        ["grant_type"] = "refresh_token",
                        ["client_id"] = clientId,
                        ["refresh_token"] = account.RefreshToken,
                    }, cancellationToken);
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Your {OnlineNetworkManager.DisplayName(account.Network)} session expired. Please sign out and sign in again.",
                        ex);
                }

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

        public static string TryGetString(JsonNode node)
        {
            return node is JsonValue value && value.TryGetValue(out string s) ? s : null;
        }

        public static ulong? TryGetUlong(JsonNode node)
        {
            if (node is not JsonValue value)
            {
                return null;
            }

            if (value.TryGetValue(out ulong u))
            {
                return u;
            }

            if (value.TryGetValue(out long l) && l >= 0)
            {
                return (ulong)l;
            }

            if (value.TryGetValue(out string s) && ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsed))
            {
                return parsed;
            }

            return null;
        }

        public static string ExtractAvatarUrl(JsonNode profile)
        {
            if (profile is not JsonObject obj)
            {
                return string.Empty;
            }

            foreach (string key in (ReadOnlySpan<string>)["avatar_url", "avatar", "picture", "profile_picture"])
            {
                JsonNode node = obj[key];
                if (TryGetString(node) is { Length: > 0 } direct)
                {
                    return direct;
                }

                if (node is JsonObject nested)
                {
                    string nestedUrl = TryGetString(nested["url"]) ?? TryGetString(nested["image_url"]);
                    if (!string.IsNullOrEmpty(nestedUrl))
                    {
                        return nestedUrl;
                    }

                    string icon = TryGetString(nested["icon"]);
                    if (!string.IsNullOrEmpty(icon))
                    {
                        return $"/icons/{Uri.EscapeDataString(icon)}.png";
                    }
                }
            }

            return string.Empty;
        }

        private static async Task<JsonNode> ParseJsonResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                string detail = string.Empty;
                try
                {
                    detail = TryGetString(JsonNode.Parse(text)?["error"]) ?? string.Empty;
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
            AvatarUrl = src.AvatarUrl,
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
                            ulong pid = TryGetUlong(item?["pid"]) ?? 0;
                            string access = TryGetString(item?["access_token"]) ?? string.Empty;
                            string refresh = TryGetString(item?["refresh_token"]) ?? string.Empty;
                            bool hasCreds = kind == OnlineNetworkKind.Pando ? !string.IsNullOrEmpty(access) : !string.IsNullOrEmpty(refresh);
                            if (string.IsNullOrEmpty(server) || pid == 0 || !hasCreds)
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
                                AvatarUrl = item?["avatar_url"]?.GetValue<string>() ?? string.Empty,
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
                        ["avatar_url"] = a.AvatarUrl,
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
