using Avalonia.Media.Imaging;
using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Common.Logging;
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Ryujinx.Ava.Common
{
    /// <summary>
    /// [OpenPak] The picture of a game: from the player's own library, otherwise the cover of the
    /// OpenPak catalogue. Friends play games the player doesn't have.
    /// </summary>
    public static class OpenPakGameIcons
    {
        private static readonly ConcurrentDictionary<ulong, byte[]> _covers = new();
        private static readonly SemaphoreSlim _downloads = new(4);

        /// <summary>The picture as an image file, or null when there is none. Never throws.</summary>
        public static async Task<byte[]> GetAsync(string titleId)
        {
            if (!ulong.TryParse(titleId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id))
            {
                return null;
            }

            ulong baseId = id & ~0x1FFFUL;

            try
            {
                ApplicationData app = RyujinxApp.MainWindow?.ApplicationLibrary?.Applications.Items.FirstOrDefault(x => x.IdBase == baseId);

                if (app?.Icon is { Length: > 0 } own)
                {
                    return own;
                }

                await _downloads.WaitAsync();

                try
                {
                    if (_covers.TryGetValue(id, out byte[] known))
                    {
                        return known;
                    }

                    byte[] cover = await OpenPakServiceCatalog.DownloadArtAsync(id);

                    if (cover is not { Length: > 0 })
                    {
                        return null;
                    }

                    // Anything that is not a picture would break the list that shows it.
                    using (new Bitmap(new MemoryStream(cover)))
                    {
                        return _covers[id] = cover;
                    }
                }
                finally
                {
                    _downloads.Release();
                }
            }
            catch (Exception ex)
            {
                Logger.Debug?.Print(LogClass.Application, $"[OpenJinx] no cover for {id:x16}: {ex.Message}");

                return null;
            }
        }
    }
}
