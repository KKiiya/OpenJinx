using Ryujinx.Common.Logging;
using Ryujinx.Common.Network;
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Ryujinx.Common.Configuration
{
    /// <summary>
    /// [OpenPak, HOME Menu work] Pictures the console downloads itself (the picture of a friend
    /// request) for accounts with none: the default avatar of OpenPak, tinted by the PID, served
    /// by the emulator on the loopback ("http://127.0.0.1:port/avatar/&lt;pid&gt;.jpg").
    /// Also proxies Rustendo/Pando friend avatars into exact 256x256 baseline JPEGs over loopback
    /// so qLaunch/MyPage can display them without SSL or PNG/size incompatibility.
    /// </summary>
    public static class OnlineLocalImages
    {
        private readonly record struct ExternalAvatarEntry(ulong Pid, string Server, string RawUrl);

        private static readonly object _lock = new();
        private static readonly ConcurrentDictionary<string, ExternalAvatarEntry> _externalEntries = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, byte[]> _externalCache = new(StringComparer.Ordinal);
        private static int _port;

        /// <summary>The address of the default avatar of an account.</summary>
        public static string DefaultAvatarUrl(ulong pid)
        {
            int port = Start();

            return port == 0 ? "" : $"http://127.0.0.1:{port}/avatar/{pid}.jpg";
        }

        /// <summary>
        /// Returns a loopback URL that serves a Rustendo/Pando friend's avatar transcoded to a
        /// 256x256 baseline JPEG (which Switch qLaunch/MyPage requires).
        /// </summary>
        public static string ExternalAvatarUrl(OnlineNetworkKind kind, ulong pid, string server, string rawUrl)
        {
            int port = Start();
            if (port == 0)
            {
                return "";
            }

            string hashInput = $"{(int)kind}|{pid}|{server}|{rawUrl}";
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)))[..16].ToLowerInvariant();
            string key = $"{(int)kind}_{pid}_{hash}";
            _externalEntries[key] = new ExternalAvatarEntry(pid, server ?? string.Empty, rawUrl ?? string.Empty);
            return $"http://127.0.0.1:{port}/ext/{key}.jpg";
        }

        private static int Start()
        {
            lock (_lock)
            {
                if (_port != 0)
                {
                    return _port;
                }

                try
                {
                    TcpListener listener = new(IPAddress.Loopback, 0);

                    listener.Start();
                    _port = ((IPEndPoint)listener.LocalEndpoint).Port;

                    Task.Run(async () =>
                    {
                        while (true)
                        {
                            TcpClient client = await listener.AcceptTcpClientAsync();

                            _ = Task.Run(() => Serve(client));
                        }
                    });
                }
                catch (Exception)
                {
                    _port = 0;
                }

                return _port;
            }
        }

        private static async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    byte[] buffer = new byte[2048];
                    int read = await stream.ReadAsync(buffer);
                    string request = Encoding.ASCII.GetString(buffer, 0, read);
                    string path = request.Split(' ').Length > 1 ? request.Split(' ')[1] : "";
                    int queryIdx = path.IndexOf('?');
                    if (queryIdx >= 0)
                    {
                        path = path[..queryIdx];
                    }

                    byte[] body = null;

                    if (path.StartsWith("/avatar/", StringComparison.Ordinal) &&
                        ulong.TryParse(path["/avatar/".Length..].Replace(".jpg", ""), out ulong pid))
                    {
                        body = OnlineImages.Default(pid, 256);
                    }
                    else if (path.StartsWith("/ext/", StringComparison.Ordinal))
                    {
                        string key = path["/ext/".Length..].Replace(".jpg", "");
                        if (_externalCache.TryGetValue(key, out byte[] cached))
                        {
                            body = cached;
                        }
                        else if (_externalEntries.TryGetValue(key, out ExternalAvatarEntry entry))
                        {
                            byte[] raw = !string.IsNullOrEmpty(entry.RawUrl)
                                ? await ExternalNetworkClient.DownloadAvatarByUrlAsync(entry.Server, entry.RawUrl)
                                : null;

                            if (raw is { Length: > 0 })
                            {
                                body = OnlineImages.Fit(raw, 256);
                                if (body is { Length: > 0 })
                                {
                                    _externalCache[key] = body;
                                }
                            }

                            body ??= OnlineImages.Default(entry.Pid, 256);
                        }
                    }

                    Logger.Info?.Print(LogClass.Application, $"[home] local picture asked: {request.Split(new[] { (char)13, (char)10 })[0]} -> {(body == null ? "none" : body.Length + " bytes")}");

                    string header = body == null
                        ? "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                        : $"HTTP/1.1 200 OK\r\nContent-Type: image/jpeg\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header));

                    if (body != null)
                    {
                        await stream.WriteAsync(body);
                    }
                }
                catch (Exception)
                {
                    // the console asks again
                }
            }
        }
    }
}
