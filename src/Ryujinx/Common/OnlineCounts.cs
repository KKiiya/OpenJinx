using Avalonia.Threading;
using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Common.Logging;
using Ryujinx.Common.Network;
using Ryujinx.Online;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ryujinx.Ava.Common
{
    /// <summary>
    /// Live "N players online" per game, read from the public OpenPak status endpoint.
    /// Best-effort: a failed poll keeps the previous counts instead of zeroing the UI.
    /// </summary>
    public static class OnlineCounts
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);
        private static readonly object Sync = new();
        private static readonly SemaphoreSlim RefreshGate = new(1, 1);
        private static Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
        private static HashSet<string> _externalSupported = new(StringComparer.OrdinalIgnoreCase);
        private static bool _externalCatalogLoaded;
        private static DateTimeOffset _updatedAt;
        private static Timer _timer;
        private static ApplicationLibrary _library;

        public static bool ExternalCatalogLoaded
        {
            get
            {
                lock (Sync)
                {
                    return _externalCatalogLoaded;
                }
            }
        }

        public static bool IsExternalSupported(string titleIdString)
        {
            if (string.IsNullOrEmpty(titleIdString))
            {
                return false;
            }

            lock (Sync)
            {
                return _externalSupported.Contains(titleIdString.ToLowerInvariant());
            }
        }

        /// <summary>Players currently online for a title id, or 0 when unknown.</summary>
        public static int For(string titleIdString) => TryGetCount(titleIdString, out int count) ? count : 0;

        public static bool TryGetCount(string titleIdString, out int count)
        {
            count = 0;
            if (string.IsNullOrEmpty(titleIdString))
            {
                return false;
            }

            lock (Sync)
            {
                return _counts.TryGetValue(titleIdString.ToLowerInvariant(), out count);
            }
        }

        public static Dictionary<string, int> Snapshot()
        {
            lock (Sync)
            {
                return new Dictionary<string, int>(_counts, StringComparer.OrdinalIgnoreCase);
            }
        }

        public static DateTimeOffset LastUpdated
        {
            get
            {
                lock (Sync)
                {
                    return _updatedAt;
                }
            }
        }

        public static void Start(ApplicationLibrary library)
        {
            lock (Sync)
            {
                _library = library;
                if (_timer != null)
                {
                    return;
                }

                OnlineNetworkManager.ActiveNetworkChanged += kind =>
                {
                    lock (Sync)
                    {
                        _counts.Clear();
                        _externalSupported.Clear();
                        _externalCatalogLoaded = false;
                    }

                    Publish();
                    _ = RefreshAsync();
                };

                _timer = new Timer(_ => _ = RefreshAsync(), null, TimeSpan.FromSeconds(1), PollInterval);
            }
        }

        public static async Task RefreshAsync()
        {
            if (!await RefreshGate.WaitAsync(0))
            {
                return;
            }

            try
            {
                OnlineNetworkKind active = OnlineNetworkManager.ActiveNetwork;
                using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenJinx");

                if (active == OnlineNetworkKind.LinkSol)
                {
                    Dictionary<string, int> linkSolCounts = new(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        string linkSolServer = OnlineNetworkManager.GetServerUrl(active).TrimEnd('/');
                        using HttpResponseMessage lsResp = await http.GetAsync($"{linkSolServer}/api/v1/inklink/public/online");
                        if (lsResp.IsSuccessStatusCode)
                        {
                            string lsJson = await lsResp.Content.ReadAsStringAsync();
                            using JsonDocument doc = JsonDocument.Parse(lsJson);
                            int playing = 0;
                            if (doc.RootElement.TryGetProperty("playing", out JsonElement playingEl) && playingEl.TryGetInt32(out int p))
                            {
                                playing = p;
                            }
                            else if (doc.RootElement.TryGetProperty("total", out JsonElement totalEl) && totalEl.TryGetInt32(out int t))
                            {
                                playing = t;
                            }

                            if (playing > 0)
                            {
                                linkSolCounts["0100c2500fc20000"] = playing;
                            }
                        }
                    }
                    catch
                    {
                    }

                    if (OnlineNetworkManager.ActiveNetwork != active)
                    {
                        return;
                    }

                    lock (Sync)
                    {
                        _counts = linkSolCounts;
                        _externalSupported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0100c2500fc20000" };
                        _externalCatalogLoaded = true;
                        _updatedAt = DateTimeOffset.UtcNow;
                    }

                    Publish();
                    return;
                }

                if (active == OnlineNetworkKind.Pando)
                {
                    string pandoServer = OnlineNetworkManager.GetServerUrl(active);
                    using HttpResponseMessage pandoResp = await http.GetAsync($"{pandoServer}/api/online-counts");
                    if (!pandoResp.IsSuccessStatusCode)
                    {
                        return;
                    }

                    string pandoJson = await pandoResp.Content.ReadAsStringAsync();
                    if (!TryParsePandoCounts(pandoJson, out Dictionary<string, int> pandoCounts, out HashSet<string> pandoSupported))
                    {
                        return;
                    }

                    if (OnlineNetworkManager.ActiveNetwork != active)
                    {
                        return;
                    }

                    lock (Sync)
                    {
                        _counts = pandoCounts;
                        _externalSupported = pandoSupported;
                        _externalCatalogLoaded = true;
                        _updatedAt = DateTimeOffset.UtcNow;
                    }

                    Publish();
                    return;
                }

                if (active != OnlineNetworkKind.OpenPak)
                {
                    string server = OnlineNetworkManager.GetServerUrl(active);
                    using HttpResponseMessage extResponse = await http.GetAsync($"{server}/api/games");
                    if (!extResponse.IsSuccessStatusCode)
                    {
                        return;
                    }

                    string extJson = await extResponse.Content.ReadAsStringAsync();
                    if (!TryParseRustendoGames(extJson, out Dictionary<string, int> extCounts, out HashSet<string> supported))
                    {
                        return;
                    }

                    if (OnlineNetworkManager.ActiveNetwork != active)
                    {
                        return;
                    }

                    lock (Sync)
                    {
                        _counts = extCounts;
                        _externalSupported = supported;
                        _externalCatalogLoaded = true;
                        _updatedAt = DateTimeOffset.UtcNow;
                    }

                    Publish();
                    return;
                }

                http.DefaultRequestHeaders.TryAddWithoutValidation("X-OpenPak-Client", OnlineConfig.ClientHeader());

                Uri statusUri = new(new Uri(OnlineNetworkProfile.Site()), "/api/v1/status");
                using HttpResponseMessage response = await http.GetAsync(statusUri);
                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                string json = await response.Content.ReadAsStringAsync();
                if (!TryParse(json, out Dictionary<string, int> parsed))
                {
                    return;
                }

                if (!OnlineNetworkManager.IsOpenPak)
                {
                    return;
                }

                lock (Sync)
                {
                    _counts = parsed;
                    _updatedAt = DateTimeOffset.UtcNow;
                }

                Publish();
            }
            catch
            {
                // Offline or server down: keep the last known numbers.
            }
            finally
            {
                RefreshGate.Release();
            }
        }

        public static bool TryParsePandoCounts(string json, out Dictionary<string, int> counts, out HashSet<string> supported)
        {
            counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("counts", out JsonElement countsObj) ||
                    countsObj.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                foreach (JsonProperty prop in countsObj.EnumerateObject())
                {
                    string id = prop.Name.Trim().ToLowerInvariant();
                    if (id.Length != 16 || !ulong.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                    {
                        continue;
                    }

                    if (prop.Value.ValueKind == JsonValueKind.Number &&
                        prop.Value.TryGetInt32(out int players) &&
                        players >= 0)
                    {
                        supported.Add(id);
                        counts[id] = counts.TryGetValue(id, out int existing) ? Math.Max(existing, players) : players;
                    }
                }

                return true;
            }
            catch
            {
                counts.Clear();
                supported.Clear();
                return false;
            }
        }

        public static bool TryParseRustendoGames(string json, out Dictionary<string, int> counts, out HashSet<string> supported)
        {
            counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                foreach (JsonElement game in doc.RootElement.EnumerateArray())
                {
                    if (game.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!game.TryGetProperty("title_id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string id = (idEl.GetString() ?? string.Empty).Trim().ToLowerInvariant();
                    if (id.Length != 16 || !ulong.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                    {
                        continue;
                    }

                    string status = game.TryGetProperty("status", out JsonElement statusEl) && statusEl.ValueKind == JsonValueKind.String
                        ? statusEl.GetString() ?? string.Empty
                        : string.Empty;

                    if (string.Equals(status, "supported", StringComparison.OrdinalIgnoreCase))
                    {
                        supported.Add(id);
                    }

                    if (game.TryGetProperty("online", out JsonElement onlineEl) &&
                        onlineEl.ValueKind == JsonValueKind.Number &&
                        onlineEl.TryGetInt32(out int players) &&
                        players >= 0)
                    {
                        counts[id] = players;
                    }
                }

                return true;
            }
            catch
            {
                counts.Clear();
                supported.Clear();
                return false;
            }
        }

        public static bool TryParse(string json, out Dictionary<string, int> counts)
        {
            counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("titles", out JsonElement titles) ||
                    titles.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                foreach (JsonElement title in titles.EnumerateArray())
                {
                    if (title.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string ns = string.Empty;
                    if (title.TryGetProperty("namespace", out JsonElement namespaceElement) &&
                        namespaceElement.ValueKind == JsonValueKind.String)
                    {
                        ns = namespaceElement.GetString() ?? string.Empty;
                    }

                    if (!string.IsNullOrEmpty(ns) &&
                        !string.Equals(ns, "switch", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!title.TryGetProperty("title_id", out JsonElement idElement) ||
                        idElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string id = (idElement.GetString() ?? string.Empty).Trim().ToLowerInvariant();
                    if (id.Length != 16 ||
                        !ulong.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                    {
                        continue;
                    }

                    if (!title.TryGetProperty("players", out JsonElement playersElement) ||
                        playersElement.ValueKind != JsonValueKind.Number ||
                        !playersElement.TryGetInt32(out int players) ||
                        players < 0)
                    {
                        continue;
                    }

                    counts[id] = players;
                }

                return true;
            }
            catch
            {
                counts.Clear();
                return false;
            }
        }

        private static void Publish()
        {
            ApplicationLibrary library;
            lock (Sync)
            {
                library = _library;
            }

            if (library == null)
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    foreach (ApplicationData app in library.Applications.Items)
                    {
                        int count = 0;
                        if (!TryGetCount(app.IdString, out count) &&
                            !TryGetCount(app.IdBaseString, out count))
                        {
                            count = 0;
                        }

                        app.OpenPakPlayersOnline = count;
                        app.NotifyOpenPakPlayerBadge();
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug?.Print(LogClass.Application, $"[OpenJinx] online-count publish failed: {ex.Message}");
                }
            });
        }
    }
}
