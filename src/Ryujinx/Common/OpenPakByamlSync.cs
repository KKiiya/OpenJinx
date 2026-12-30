using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Common;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using Ryujinx.Common.Network;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Ryujinx.Ava.Common
{
    /// <summary>
    /// OpenPak BCAT delivery-cache synchronisation for titles that use delivery data
    /// (schedules, festivals, events). Files are fetched from the OpenPak emulator API and
    /// installed in the writable bcat-seed directory served by the BCAT HLE services.
    /// </summary>
    public static class OpenPakByamlSync
    {
        private static string SeedRoot => Path.Combine(AppDataManager.BaseDirPath, OnlineNetworkManager.BcatSeedFolderName(OnlineNetworkKind.OpenPak));

        public static bool RequiresByaml(ApplicationData app) => OnlineNetworkManager.IsOpenPak && app != null && app.RequiresOpenPakByaml;

        public static bool IsInstalled(ApplicationData app)
        {
            if (app == null || !OnlineNetworkManager.IsOpenPak)
            {
                return false;
            }

            string target = Path.Combine(SeedRoot, app.Id.ToString("x16"));
            return Directory.Exists(target) && Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Any();
        }

        public static Task<bool> EnsureUpToDateAsync(ApplicationData app)
        {
            if (app == null || !OnlineNetworkManager.IsOpenPak)
            {
                return Task.FromResult(false);
            }

            return OpenPakBcat.SyncAsync(app.Id, SeedRoot, force: false);
        }

        public static async Task<bool> DownloadAndInstallAsync(ApplicationData app)
        {
            if (app == null || !OnlineNetworkManager.IsOpenPak)
            {
                return false;
            }

            bool changed = await OpenPakBcat.SyncAsync(app.Id, SeedRoot, force: true);
            Logger.Info?.Print(LogClass.Application, $"[OpenJinx] BCAT sync {app.IdString}: {(changed ? "updated" : "unchanged")}");
            return changed || IsInstalled(app);
        }
    }
}

