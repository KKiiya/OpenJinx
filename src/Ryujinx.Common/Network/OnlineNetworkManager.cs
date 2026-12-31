using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ryujinx.Common.Network
{
    /// <summary>
    /// Supported community online networks that OpenJinx can connect to.
    /// </summary>
    public enum OnlineNetworkKind
    {
        OpenPak = 0,
        Rustendo = 1,
        Pando = 2,
        LinkSol = 3,
    }

    /// <summary>
    /// Persists and coordinates which online network is currently active in OpenJinx.
    /// Defaults to OpenPak so existing OpenPak configurations continue working unchanged.
    /// </summary>
    public static class OnlineNetworkManager
    {
        public const string DefaultOpenPakServer = "https://openpak.org";
        public const string DefaultRustendoServer = "https://rustendo.network";
        public const string DefaultPandoServer = "https://pandoproject.net";
        public const string DefaultLinkSolServer = "https://linksol.doughston.dev";

        private static readonly object _lock = new();
        private static bool _loaded;
        private static OnlineNetworkKind _active = OnlineNetworkKind.OpenPak;
        private static string _rustendoServer = DefaultRustendoServer;
        private static string _pandoServer = DefaultPandoServer;
        private static string _linkSolServer = DefaultLinkSolServer;

        private static string ConfigPath => Path.Combine(AppDataManager.BaseDirPath ?? ".", "openjinx_network.json");

        public static event Action<OnlineNetworkKind> ActiveNetworkChanged;

        public static OnlineNetworkKind ActiveNetwork
        {
            get
            {
                EnsureLoaded();
                lock (_lock)
                {
                    return _active;
                }
            }
        }

        public static bool IsOpenPak => ActiveNetwork == OnlineNetworkKind.OpenPak;
        public static bool IsRustendo => ActiveNetwork == OnlineNetworkKind.Rustendo;
        public static bool IsPando => ActiveNetwork == OnlineNetworkKind.Pando;
        public static bool IsLinkSol => ActiveNetwork == OnlineNetworkKind.LinkSol;
        public static bool IsGameRunning => TitleIDs.CurrentApplication.Value.HasValue;

        public static string ActiveDisplayName => DisplayName(ActiveNetwork);

        public static string DisplayName(OnlineNetworkKind kind) => kind switch
        {
            OnlineNetworkKind.OpenPak => "OpenPak",
            OnlineNetworkKind.Rustendo => "Rustendo",
            OnlineNetworkKind.Pando => "Pando",
            OnlineNetworkKind.LinkSol => "LinkSol",
            _ => "Online",
        };

        public static string DefaultServerUrl(OnlineNetworkKind kind) => kind switch
        {
            OnlineNetworkKind.OpenPak => DefaultOpenPakServer,
            OnlineNetworkKind.Rustendo => DefaultRustendoServer,
            OnlineNetworkKind.Pando => DefaultPandoServer,
            OnlineNetworkKind.LinkSol => DefaultLinkSolServer,
            _ => DefaultOpenPakServer,
        };

        public static string BadgeHexColor(OnlineNetworkKind kind) => kind switch
        {
            OnlineNetworkKind.OpenPak => "#3EE8C8",
            OnlineNetworkKind.Rustendo => "#F59E0B",
            OnlineNetworkKind.Pando => "#A855F7",
            OnlineNetworkKind.LinkSol => "#EC4899",
            _ => "#94A3B8",
        };

        /// <summary>
        /// Per-network BCAT seed directory name under <see cref="AppDataManager.BaseDirPath"/> so
        /// delivery-cache schedules/events from one network never bleed into another.
        /// Keeps "bcat-seed" for OpenPak for full backward compatibility.
        /// </summary>
        public static string BcatSeedFolderName(OnlineNetworkKind kind) => kind switch
        {
            OnlineNetworkKind.Rustendo => "bcat-seed-rustendo",
            OnlineNetworkKind.Pando => "bcat-seed-pando",
            OnlineNetworkKind.LinkSol => "bcat-seed-linksol",
            _ => "bcat-seed",
        };

        public static string ActiveBcatSeedFolderName => BcatSeedFolderName(ActiveNetwork);

        public static string GetServerUrl(OnlineNetworkKind kind)
        {
            EnsureLoaded();
            lock (_lock)
            {
                return kind switch
                {
                    OnlineNetworkKind.Rustendo => string.IsNullOrWhiteSpace(_rustendoServer) ? DefaultRustendoServer : _rustendoServer,
                    OnlineNetworkKind.Pando => string.IsNullOrWhiteSpace(_pandoServer) ? DefaultPandoServer : _pandoServer,
                    OnlineNetworkKind.LinkSol => string.IsNullOrWhiteSpace(_linkSolServer) ? DefaultLinkSolServer : _linkSolServer,
                    _ => OnlineEndpoint.BaseUrl(),
                };
            }
        }

        public static void SetServerUrl(OnlineNetworkKind kind, string url)
        {
            string normalized = NormalizeServerUrl(url) ?? DefaultServerUrl(kind);
            EnsureLoaded();
            lock (_lock)
            {
                if (kind == OnlineNetworkKind.Rustendo)
                {
                    _rustendoServer = normalized;
                }
                else if (kind == OnlineNetworkKind.Pando)
                {
                    _pandoServer = normalized;
                }
                else if (kind == OnlineNetworkKind.LinkSol)
                {
                    _linkSolServer = normalized;
                }

                SaveLocked();
            }
        }

        public static void SetActiveNetwork(OnlineNetworkKind kind)
        {
            EnsureLoaded();
            bool changed;
            lock (_lock)
            {
                if (_active != kind && IsGameRunning)
                {
                    Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] Blocked switching online network to {DisplayName(kind)} while a game is running.");
                    return;
                }

                changed = _active != kind;
                _active = kind;
                SaveLocked();
            }

            if (changed)
            {
                ExternalNetworkClient.InvalidateCaches();
                Logger.Info?.Print(LogClass.Application, $"[OpenJinx] Active online network switched to {DisplayName(kind)}");

                if (kind == OnlineNetworkKind.OpenPak)
                {
                    _ = System.Threading.Tasks.Task.Run(Ryujinx.Online.OnlineBoot.Run);
                }

                try
                {
                    ActiveNetworkChanged?.Invoke(kind);
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// Validates and normalizes a network server origin: HTTPS for remote hosts, HTTP only for loopback.
        /// </summary>
        public static string NormalizeServerUrl(string raw)
        {
            string trimmed = (raw ?? string.Empty).Trim().Trim('"', '\'', '\u201C', '\u201D', '\u2018', '\u2019');
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri) ||
                !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.UserInfo))
            {
                return null;
            }

            if (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            {
                return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            }

            return null;
        }

        public static bool TryParseNetwork(string name, out OnlineNetworkKind kind)
        {
            if (Enum.TryParse(name, true, out kind))
            {
                return true;
            }

            kind = OnlineNetworkKind.OpenPak;
            return false;
        }

        private static void EnsureLoaded()
        {
            lock (_lock)
            {
                if (_loaded)
                {
                    return;
                }

                _loaded = true;

                try
                {
                    if (!File.Exists(ConfigPath))
                    {
                        return;
                    }

                    JsonNode root = JsonNode.Parse(File.ReadAllText(ConfigPath));
                    if (root is not JsonObject obj)
                    {
                        return;
                    }

                    if (TryParseNetwork(obj["active_network"]?.GetValue<string>(), out OnlineNetworkKind parsed))
                    {
                        _active = parsed;
                    }

                    string rustendo = NormalizeServerUrl(obj["rustendo_server"]?.GetValue<string>());
                    if (!string.IsNullOrEmpty(rustendo))
                    {
                        _rustendoServer = rustendo;
                    }

                    string pando = NormalizeServerUrl(obj["pando_server"]?.GetValue<string>());
                    if (!string.IsNullOrEmpty(pando))
                    {
                        _pandoServer = pando;
                    }

                    string linkSol = NormalizeServerUrl(obj["linksol_server"]?.GetValue<string>());
                    if (!string.IsNullOrEmpty(linkSol))
                    {
                        _linkSolServer = linkSol;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] Could not read {ConfigPath}: {ex.Message}");
                }
            }
        }

        private static void SaveLocked()
        {
            try
            {
                string dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                JsonObject obj = new()
                {
                    ["active_network"] = _active.ToString(),
                    ["rustendo_server"] = _rustendoServer,
                    ["pando_server"] = _pandoServer,
                    ["linksol_server"] = _linkSolServer,
                };

                File.WriteAllText(ConfigPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] Could not save {ConfigPath}: {ex.Message}");
            }
        }
    }
}
