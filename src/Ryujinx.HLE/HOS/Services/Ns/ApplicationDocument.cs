using LibHac.Fs.Fsa;
using LibHac.Ncm;
using LibHac.Tools.FsSystem.NcaUtils;
using Ryujinx.Common.Logging;
using Ryujinx.HLE.FileSystem;
using Ryujinx.HLE.Loaders.Processes.Extensions;
using Ryujinx.HLE.Utilities;
using System;
using System.Globalization;

namespace Ryujinx.HLE.HOS.Services.Ns
{
    /// <summary>
    /// The pages kept in the files of a game (manual, support and legal information), for the page viewer of
    /// the firmware. ns gives it a path, and fsp-srv opens that path.
    /// </summary>
    static class ApplicationDocument
    {
        private const string PathPrefix = "@OpenPakDocument:/";

        // As lr answers on a console: HtmlDocumentNotFound (2008-0006) and LegalInformationNotFound (2008-0009).
        public static ResultCode NotFound(ContentType type) => (ResultCode)(type == ContentType.LegalInformation ? 0x1208 : 0xC08);

        public static string PathOf(ulong applicationId, ContentType type) => $"{PathPrefix}{applicationId:x16}/{(int)type}";

        public static bool TryParsePath(string path, out ulong applicationId, out ContentType type)
        {
            applicationId = 0;
            type = default;

            if (path == null || !path.StartsWith(PathPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            string[] parts = path[PathPrefix.Length..].Split('/');

            if (parts.Length != 2 || !ulong.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out applicationId) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                return false;
            }

            type = (ContentType)value;

            return type is ContentType.HtmlDocument or ContentType.LegalInformation;
        }

        /// <summary>
        /// Finds the pages of a game of the library: those of its update when it has some, those of the game otherwise.
        /// </summary>
        /// <returns>The content, or null when the game has none</returns>
        public static Nca Find(Switch device, ulong applicationId, ContentType type)
        {
            HomeMenuTitle title = HomeMenuLibrary.Find(applicationId);

            if (title == null)
            {
                return null;
            }

            return FindIn(device, title.UpdatePath, applicationId, ContentMetaType.Patch, type) ??
                   FindIn(device, title.Path, applicationId, ContentMetaType.Application, type);
        }

        private static Nca FindIn(Switch device, string path, ulong applicationId, ContentMetaType metaType, ContentType type)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            {
                return null;
            }

            try
            {
                IFileSystem container = PartitionFileSystemUtils.OpenApplicationFileSystem(path, device.FileSystem);

                return container.GetContentData(metaType, device.FileSystem, device.System.FsIntegrityCheckLevel)
                    .TryGetValue(applicationId, out ContentMetaData content)
                    ? content.GetNcaByType(device.FileSystem.KeySet, type)
                    : null;
            }
            catch (Exception e)
            {
                Logger.Warning?.Print(LogClass.ServiceNs, $"{type} of {applicationId:X16} not read: {e.Message}");

                return null;
            }
        }
    }
}
