using Ryujinx.Common.Logging;
using Ryujinx.Common.Network;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace Ryujinx.Online
{
    public enum OnlineBootResultSource
    {
        Fetched,
        Cached,
        BuiltIn,
    }

    public sealed class OnlineBootResult
    {
        public bool Enabled { get; init; }
        public bool Online { get; init; }
        public string Website { get; init; } = string.Empty;
        public string ConsoleServer { get; init; } = string.Empty;
        public string ProfileSource { get; init; } = "built-in";
        public long ProfileVersion { get; init; }
        public string CeilingSource { get; init; } = "built-in";
        public long CeilingVersion { get; init; }
        public string Error { get; init; } = string.Empty;
    }

    public static class OnlineBoot
    {
        private static readonly object _lock = new();
        private static bool _ran;
        private static OnlineBootResult _result = new();
        private static string _website = string.Empty;
        private static string _savedConsoleServer = string.Empty;
        private static byte[] _caPemBytes = Array.Empty<byte>();
        private static byte[] _caDer = Array.Empty<byte>();

        public static OnlineBootResult Run()
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                return new OnlineBootResult { Enabled = false };
            }

            lock (_lock)
            {
                if (_ran)
                {
                    return _result;
                }

                _ran = true;
                OnlineBootResult result;
                try
                {
                    result = RunCore();
                }
                catch (Exception ex)
                {
                    result = new OnlineBootResult
                    {
                        Enabled = false,
                        Error = ex.Message,
                    };
                    Logger.Error?.Print(LogClass.Application, $"[OpenJinx] Boot connection failed: {ex.Message}");
                }

                _result = result;
                return result;
            }
        }

        private static OnlineBootResult RunCore()
        {
            string savedWebsite = OnlineConfig.ServerJsonWebsite();
            _savedConsoleServer = OnlineConfig.ServerJsonConsoleServer();

            string website = OnlineConfig.NormaliseSite(Environment.GetEnvironmentVariable("OPENPAK_WEBSITE"));
            if (string.IsNullOrEmpty(website))
            {
                website = savedWebsite;
            }

            bool firstConnect = string.IsNullOrEmpty(website);
            if (firstConnect)
            {
                website = OnlineConfig.DefaultSite;
            }

            _website = website;
            OnlineNetworkProfile.SetSite(website);

            var start = System.Diagnostics.Stopwatch.StartNew();
            OnlineNetworkProfileResult fetched = OnlineNetworkProfile.Fetch(OnlineConfig.PlatformName);
            start.Stop();
            OnlineCeilingData ceiling = OnlineCeiling.Current;

            string consoleServer = Environment.GetEnvironmentVariable("OPENPAK_SERVER")?.Trim();
            if (string.IsNullOrEmpty(consoleServer))
            {
                consoleServer = !string.IsNullOrEmpty(fetched.Profile.ServerAddress)
                    ? fetched.Profile.ServerAddress
                    : _savedConsoleServer;
            }

            byte[] pemBytes = OnlineConfig.ReadBytes(OnlineConfig.CaPath);
            bool pinned = fetched.Source != OnlineProfileSource.BuiltIn &&
                          !string.IsNullOrEmpty(fetched.Profile.CaSha256) &&
                          OnlineNetworkProfile.CaMatchesPin(Encoding.UTF8.GetString(pemBytes), fetched.Profile.CaSha256);

            bool enabled = false;
            string error = fetched.Error;
            if (fetched.Source == OnlineProfileSource.BuiltIn || !pinned)
            {
                error = string.IsNullOrEmpty(error)
                    ? $"{website} handed out no certificate authority this build could check"
                    : error;
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] Not connected to {website}: {error}; the console stays offline");
            }
            else if (string.IsNullOrEmpty(consoleServer))
            {
                error = "no console server address";
                Logger.Warning?.Print(LogClass.Application, "[OpenJinx] Not connected: no console server address");
            }
            else
            {
                enabled = true;
                _caPemBytes = pemBytes;
                _caDer = PemToDer(Encoding.UTF8.GetString(pemBytes)) ?? Array.Empty<byte>();
                if (firstConnect || _savedConsoleServer != consoleServer || savedWebsite != website)
                {
                    if (!OnlineConfig.WriteServerJson(website, consoleServer))
                    {
                        Logger.Warning?.Print(LogClass.Application, "[OpenJinx] Could not write server.json");
                    }
                }

                OnlineSession.Configure(consoleServer, fetched.Profile.HttpsPort, OnlineConfig.CaPath);
                OnlineSession.StartHeartbeat();
            }

            OnlineNetworkProfile.StartWatching(OnlineConfig.PlatformName);

            OnlineBootResult boot = new()
            {
                Enabled = enabled,
                Online = fetched.Confirmed,
                Website = website,
                ConsoleServer = consoleServer ?? string.Empty,
                ProfileSource = OnlineNetworkProfile.SourceName(fetched.Source),
                ProfileVersion = fetched.Profile.Version,
                CeilingSource = OnlineCeiling.SourceName(ceiling.Version == 0 ? OnlineCeilingSource.BuiltIn : OnlineCeilingSource.Cached),
                CeilingVersion = ceiling.Version,
                Error = error ?? string.Empty,
            };

            Logger.Info?.Print(LogClass.Application,
                $"[OpenJinx] Boot connection: {(enabled ? "on" : "off")} ({(boot.Online ? "online" : "offline")}, {start.ElapsedMilliseconds} ms), " +
                $"profile {boot.ProfileSource} v{boot.ProfileVersion}, ceiling {boot.CeilingSource} v{boot.CeilingVersion}, " +
                $"console server {(string.IsNullOrEmpty(consoleServer) ? "none" : consoleServer)}");
            return boot;
        }

        public static OnlineBootResult Last
        {
            get
            {
                lock (_lock)
                {
                    return _result;
                }
            }
        }

        public static void Stop()
        {
            if (Last.Enabled)
            {
                OnlineSession.GoOffline();
            }
        }

        public static byte[] PemToDer(string pem)
        {
            if (string.IsNullOrEmpty(pem))
            {
                return null;
            }

            try
            {
                using X509Certificate2 collection = X509Certificate2.CreateFromPem(pem);
                return collection.RawData;
            }
            catch
            {
                return null;
            }
        }
    }

    public static class OnlineBootNetwork
    {
        public static bool Enabled => OnlineBoot.Last.Enabled;

        public static string ConsoleServer()
        {
            OnlineBootResult last = OnlineBoot.Last;
            return last.Enabled ? last.ConsoleServer : string.Empty;
        }

        public static OnlineGuestName ResolveGuestName(string host)
        {
            return OnlineNetworkProfile.ClassifyGuestName(host, OnlineConfig.PlatformName, ConsoleServer());
        }

        public static string RedirectFor(string host)
        {
            return OnlineNetworkProfile.RedirectFor(host, ConsoleServer());
        }

        public static string CaPath => OnlineConfig.CaPath;

        public static byte[] CaPemBytes
        {
            get
            {
                OnlineBootResult last = OnlineBoot.Last;
                return last.Enabled ? _BootCaPem() : Array.Empty<byte>();
            }
        }

        private static byte[] _BootCaPem()
        {
            // Boot keeps the verified PEM loaded in its closure; read the pinned file as fallback.
            byte[] bytes = OnlineConfig.ReadBytes(OnlineConfig.CaPath);
            return bytes;
        }

        public static string CaPem => Encoding.UTF8.GetString(CaPemBytes);

        public static byte[] CaDer
        {
            get
            {
                if (!Enabled)
                {
                    return Array.Empty<byte>();
                }

                OnlineBootResult saved = OnlineBoot.Last;
                byte[] fromDisk = OnlineBoot.PemToDer(CaPem);
                return fromDisk ?? Array.Empty<byte>();
            }
        }

        public static bool IsPinnedCaTrustedFor(string name)
        {
            if (!Enabled)
            {
                return false;
            }

            string host = OnlineConfig.NormaliseHost(name);
            string server = OnlineConfig.NormaliseHost(ConsoleServer());
            if (!string.IsNullOrEmpty(server) && host == server)
            {
                return true;
            }

            OnlineGuestName decision = ResolveGuestName(host);
            return decision.Kind == OnlineGuestNameKind.Redirect;
        }
    }
}
