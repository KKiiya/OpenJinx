using LibHac.Common;
using LibHac.Fs;
using LibHac.Fs.Fsa;
using LibHac.FsSystem;
using LibHac.Ncm;
using LibHac.Tools.FsSystem;
using LibHac.Tools.FsSystem.NcaUtils;
using Ryujinx.HLE.Exceptions;
using Ryujinx.HLE.FileSystem;
using Ryujinx.HLE.HOS.Kernel.Memory;
using Ryujinx.HLE.HOS.Services.Sdb.Pl.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Ryujinx.HLE.HOS.Services.Sdb.Pl
{
    class SharedFontManager
    {
        /// <summary>[OpenPak] The standard font of the console (TTF), once read; null before.</summary>
        public static byte[] StandardFont { get; private set; }

        private const uint FontKey = 0x06186249;
        private const uint BFTTFMagic = 0x18029a7f;

        // The name of the font is part of the key: both Simplified Chinese fonts are in the same file.
        private static readonly ConcurrentDictionary<(string Path, string FontFilename, long LastWriteTicks), byte[]> _decryptedFontCache = new();

        private static readonly (SharedFontType Type, string Name)[] _fontEntries =
        [
            (SharedFontType.JapanUsEurope,       "FontStandard"),
            (SharedFontType.SimplifiedChinese,   "FontChineseSimplified"),
            (SharedFontType.SimplifiedChineseEx, "FontExtendedChineseSimplified"),
            (SharedFontType.TraditionalChinese,  "FontChineseTraditional"),
            (SharedFontType.Korean,              "FontKorean"),
            (SharedFontType.NintendoEx,          "FontNintendoExtended"),
        ];

        private readonly Switch _device;
        private readonly SharedMemoryStorage _storage;

        private struct FontInfo
        {
            public int Offset;
            public int Size;

            public FontInfo(int offset, int size)
            {
                Offset = offset;
                Size = size;
            }
        }

        private Dictionary<SharedFontType, FontInfo> _fontData;

        public SharedFontManager(Switch device, SharedMemoryStorage storage)
        {
            _device = device;
            _storage = storage;
        }

        public void Initialize()
        {
            // [OpenPak, HOME Menu work] Called again whenever a process starts (the HOME Menu's
            // applets): the fonts in the shared memory were then wiped and written again while
            // the HOME Menu drew text with them, and it stopped on a glyph read as zeros. They do
            // not change while the emulation runs (a new one has a new manager): kept once loaded.
        }

        public void EnsureInitialized(ContentManager contentManager)
        {
            if (_fontData == null)
            {
                _storage.ZeroFill();

                // Resolve all 6 font paths up front on the calling thread.
                (SharedFontType Type, string Name, string FontPath, string FontFilename)[] resolved = new (SharedFontType, string, string, string)[_fontEntries.Length];

                for (int i = 0; i < _fontEntries.Length; i++)
                {
                    (SharedFontType type, string name) = _fontEntries[i];

                    if (contentManager.TryGetFontTitle(name, out ulong fontTitle) && contentManager.TryGetFontFilename(name, out string fontFilename))
                    {
                        string contentPath = contentManager.GetInstalledContentPath(fontTitle, StorageId.BuiltInSystem, NcaContentType.Data);
                        string fontPath = VirtualFileSystem.SwitchPathToSystemPath(contentPath);

                        if (string.IsNullOrWhiteSpace(fontPath))
                        {
                            if (!contentManager.TryGetSystemTitlesName(fontTitle, out string titleName))
                            {
                                titleName = "Unknown";
                            }

                            throw new InvalidSystemResourceException($"{titleName} ({fontTitle:x8}) system title not found! This font will not work, provide the system archive to fix this error.");
                        }

                        resolved[i] = (type, name, fontPath, fontFilename);
                    }
                    else
                    {
                        throw new ArgumentException($"Unknown font \"{name}\"!");
                    }
                }

                // Load and decrypt all 6 font NCAs in parallel (or hit the in-memory decrypted cache).
                byte[][] rawFonts = new byte[resolved.Length][];

                Parallel.For(0, resolved.Length, i =>
                {
                    (_, _, string fontPath, string fontFilename) = resolved[i];
                    long ticks = File.GetLastWriteTimeUtc(fontPath).Ticks;
                    (string, string, long) cacheKey = (fontPath, fontFilename, ticks);

                    if (!_decryptedFontCache.TryGetValue(cacheKey, out byte[] decrypted))
                    {
                        using IStorage ncaFileStream = new LocalStorage(fontPath, FileAccess.Read, FileMode.Open);
                        Nca nca = new(_device.System.KeySet, ncaFileStream);
                        IFileSystem romfs = nca.OpenFileSystem(NcaSectionType.Data, _device.System.FsIntegrityCheckLevel);

                        using UniqueRef<IFile> fontFile = new();

                        romfs.OpenFile(ref fontFile.Ref, ("/" + fontFilename).ToU8Span(), OpenMode.Read).ThrowIfFailure();

                        decrypted = DecryptFont(fontFile.Get);
                        _decryptedFontCache[cacheKey] = decrypted;
                    }

                    rawFonts[i] = decrypted;
                });

                uint fontOffset = 0;
                Dictionary<SharedFontType, FontInfo> fontData = new(resolved.Length);

                for (int i = 0; i < resolved.Length; i++)
                {
                    (SharedFontType type, string name, _, _) = resolved[i];
                    byte[] data = rawFonts[i];

                    if (name == "FontNintendoExtended")
                    {
                        data = ControllerButtonFont.Apply(data);
                    }

                    // [OpenPak] The console's own letters, for the texts the emulator
                    // paints into the HOME Menu (the detail of a friend's game).
                    if (name == "FontStandard")
                    {
                        StandardFont = data;
                    }

                    FontInfo info = new((int)fontOffset, data.Length);

                    WriteMagicAndSize(fontOffset, data.Length);

                    fontOffset += 8;

                    uint start = fontOffset;

                    _storage.Write(fontOffset, data);
                    fontOffset += (uint)data.Length;

                    if (name == "FontNintendoExtended")
                    {
                        // [OpenPak] The font of another kind of controller, written over this one
                        // while the console runs (same size, see ControllerButtonFont).
                        int length = data.Length;

                        ControllerButtonFont.Rewrite = font =>
                        {
                            int copyLen = Math.Min(length, font.Length);
                            if (copyLen > 0)
                            {
                                _storage.Write(start, font.AsSpan(0, copyLen));
                            }
                        };
                    }

                    fontData[type] = info;
                }

                _fontData = fontData;

                if (fontOffset > Horizon.FontSize)
                {
                    throw new InvalidSystemResourceException("The sum of all fonts size exceed the shared memory size. " +
                                                             $"Please make sure that the fonts don't exceed {Horizon.FontSize} bytes in total. (actual size: {fontOffset} bytes).");
                }
            }
        }

        private void WriteMagicAndSize(ulong offset, int size)
        {
            const int Key = 0x49621806;

            int encryptedSize = BinaryPrimitives.ReverseEndianness(size ^ Key);

            _storage.GetRef<int>(offset + 0) = (int)BFTTFMagic;
            _storage.GetRef<int>(offset + 4) = encryptedSize;
        }

        public int GetFontSize(SharedFontType fontType)
        {
            EnsureInitialized(_device.System.ContentManager);

            return _fontData[fontType].Size;
        }

        public int GetSharedMemoryAddressOffset(SharedFontType fontType)
        {
            EnsureInitialized(_device.System.ContentManager);

            return _fontData[fontType].Offset + 8;
        }

        private static byte[] DecryptFont(IFile fontFile)
        {
            fontFile.GetSize(out long fileSize).ThrowIfFailure();

            if (fileSize < 8)
            {
                throw new InvalidDataException("Error: Input file is not in BFTTF format!");
            }

            byte[] encrypted = new byte[fileSize];
            fontFile.Read(out _, 0, encrypted).ThrowIfFailure();

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(encrypted.AsSpan(0, 4)) ^ FontKey;

            if (magic != BFTTFMagic)
            {
                throw new InvalidDataException("Error: Input file is not in BFTTF format!");
            }

            int wordCount = (int)((fileSize - 8) / 4);
            byte[] output = new byte[wordCount * 4];

            ReadOnlySpan<uint> srcWords = MemoryMarshal.Cast<byte, uint>(encrypted.AsSpan(8, wordCount * 4));
            Span<uint> dstWords = MemoryMarshal.Cast<byte, uint>(output.AsSpan());

            for (int i = 0; i < wordCount; i++)
            {
                dstWords[i] = srcWords[i] ^ FontKey;
            }

            return output;
        }
    }
}
