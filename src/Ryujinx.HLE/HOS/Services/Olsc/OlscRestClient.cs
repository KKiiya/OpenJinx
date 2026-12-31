using Ryujinx.Common.Logging;
using Ryujinx.Online;
using Ryujinx.Online.Olsc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Ryujinx.HLE.HOS.Services.Olsc
{
    internal sealed class OlscSessionRest : IOlscRest
    {
        private const string OlscDauthClientId = "146c8ac7b8a0db52";

        private readonly string _uid;
        private string _deviceToken;

        public OlscSessionRest(string uid)
        {
            _uid = uid;
        }

        public ulong NetworkServiceAccountId
        {
            get
            {
                if (!Ryujinx.Common.Network.OnlineNetworkManager.IsOpenPak)
                {
                    return Ryujinx.Common.Network.ExternalNetworkClient.ActiveForCurrentNetwork?.Pid ?? 0;
                }

                return OnlineSession.NetworkServiceAccountId(_uid);
            }
        }

        public string DeviceToken()
        {
            if (!Ryujinx.Common.Network.OnlineNetworkManager.IsOpenPak)
            {
                return Ryujinx.Common.Network.ExternalNetworkClient.GetActiveIdToken() ?? string.Empty;
            }

            if (string.IsNullOrEmpty(_deviceToken))
            {
                _deviceToken = OnlineSession.DauthToken(OlscDauthClientId, string.Empty);
            }

            return _deviceToken;
        }

        public OlscHttpResponse Request(
            string method,
            string host,
            string path,
            string body,
            IEnumerable<KeyValuePair<string, string>> headers = null)
        {
            string contentType = method == "GET" ? string.Empty : "application/json";
            List<KeyValuePair<string, string>> allHeaders =
            [
                new KeyValuePair<string, string>("X-Device-Token", DeviceToken()),
                new KeyValuePair<string, string>(
                    "X-NSA-ID", NetworkServiceAccountId.ToString("x16", CultureInfo.InvariantCulture)),
            ];
            if (headers != null)
            {
                allHeaders.AddRange(headers);
            }

            OnlineResponse response = Ryujinx.Common.Network.OnlineNetworkManager.IsOpenPak
                ? OnlineSession.SendAsUser(_uid, method, host, path, contentType, body, allHeaders)
                : OnlineHttp.Send(
                    method,
                    host,
                    path,
                    contentType,
                    string.IsNullOrEmpty(body) ? null : Encoding.UTF8.GetBytes(body),
                    allHeaders,
                    console: true);
            return new OlscHttpResponse
            {
                Status = response.Status,
                BodyBytes = response.BodyBytes,
                Body = response.Body,
            };
        }

        public OlscHttpResponse Blob(string method, string url, byte[] body)
        {
            const string scheme = "https://";
            if (string.IsNullOrEmpty(url) || !url.StartsWith(scheme, StringComparison.Ordinal))
            {
                return new OlscHttpResponse();
            }

            int slash = url.IndexOf('/', scheme.Length);
            string host = slash < 0 ? url[scheme.Length..] : url[scheme.Length..slash];
            string path = slash < 0 ? "/" : url[slash..];
            OnlineResponse response = OnlineHttp.Send(
                method,
                host,
                path,
                method == "PUT" ? "application/octet-stream" : string.Empty,
                body ?? []);
            return new OlscHttpResponse
            {
                Status = response.Status,
                BodyBytes = response.BodyBytes,
                Body = string.Empty,
            };
        }
    }

    internal static class OlscRest
    {
        public static List<ArchiveInfo> FetchArchives(string uid, byte datatype)
        {
            if (string.IsNullOrEmpty(uid) || !OnlineSession.Enabled || !OnlineSession.HasDeviceAccount(uid))
            {
                return null;
            }

            OlscSessionRest rest = new(uid);
            string path = $"{OlscTransferProtocol.Api}/save_data_archives?datatype={datatype}" +
                (datatype == 3 ? "&device_id=me" : string.Empty);
            OlscHttpResponse response = rest.Request("GET", OlscTransferProtocol.StorageHost, path, string.Empty);
            if (response.Status != 200)
            {
                Logger.Info?.Print(LogClass.ServiceOlsc,
                    $"save data cloud: archive list not fetched (HTTP {response.Status})");
                return null;
            }

            List<ArchiveInfo> archives = OlscModels.ParseArchiveList(response.Body);
            if (archives == null)
            {
                Logger.Warning?.Print(LogClass.ServiceOlsc,
                    "save data cloud: archive list refused; the cached list stays");
                return null;
            }

            Logger.Info?.Print(LogClass.ServiceOlsc, $"save data cloud: {archives.Count} archive(s) listed");
            return archives;
        }

        public static BackupList ListDeviceBackups(string uid, ulong applicationId, long capacity)
        {
            if (!OnlineSession.Enabled || !OnlineSession.Ensure(uid) || !OnlineSession.Linked(uid))
            {
                return new BackupList { Error = TransferError.Http };
            }

            OlscSessionRest rest = new(uid);
            return OlscTransferProtocol.ListDeviceBackups(rest, applicationId, capacity);
        }
    }
}
