using Ryujinx.Common.Logging;
using Ryujinx.Common.Network;
using Ryujinx.Cpu;
using Ryujinx.HLE.Utilities;
using System;
using System.Text;

namespace Ryujinx.HLE.HOS.Services.Account.Acc.AccountService
{
    class ProfileServer
    {
        private readonly UserProfile _profile;

        public ProfileServer(UserProfile profile)
        {
            _profile = profile;
        }

        public ResultCode Get(ServiceCtx context)
        {
            context.Response.PtrBuff[0] = context.Response.PtrBuff[0].WithSize(0x80UL);

            ulong bufferPosition = context.Request.RecvListBuff[0].Position;

            MemoryHelper.FillWithZeros(context.Memory, bufferPosition, 0x80);

            // [OpenPak] The user data the user page stored (see StoreImpl), when there is some.
            byte[] stored = null;

            try
            {
                stored = System.IO.File.Exists(UserDataPath) ? System.IO.File.ReadAllBytes(UserDataPath) : null;
            }
            catch (System.Exception)
            {
                stored = null;
            }

            if (stored is { Length: > 0 })
            {
                context.Memory.Write(bufferPosition, stored.AsSpan(0, System.Math.Min(stored.Length, 0x80)));

                return GetBase(context);
            }

            // TODO: Determine the struct.
            context.Memory.Write(bufferPosition, 0); // Unknown
            context.Memory.Write(bufferPosition + 4, 1); // Icon ID. 0 = Mii, the rest are character icon IDs.
            context.Memory.Write(bufferPosition + 8, (byte)1); // Profile icon background color ID
            // 0x07 bytes - Unknown
            // 0x10 bytes - Some ID related to the Mii? All zeros when a character icon is used.
            // 0x60 bytes - Usually zeros?

            Logger.Stub?.PrintStub(LogClass.ServiceAcc);

            return GetBase(context);
        }

        public ResultCode GetBase(ServiceCtx context)
        {
            _profile.UserId.Write(context.ResponseData);

            context.ResponseData.Write(_profile.LastModifiedTimestamp);

            string shownName = _profile.Name;
            if (!OnlineNetworkManager.IsOpenPak)
            {
                ExternalAccountRecord ext = ExternalNetworkClient.FindAccountByLinkedUid(_profile.UserId.ToString())
                    ?? ExternalNetworkClient.ActiveForCurrentNetwork;
                if (ext != null && !string.IsNullOrWhiteSpace(ext.Username))
                {
                    shownName = ext.Username;
                }
            }

            byte[] username = StringUtils.GetFixedLengthBytes(shownName, 0x20, Encoding.UTF8);

            context.ResponseData.Write(username);

            return ResultCode.Success;
        }

        // [OpenPak, HOME Menu work] The picture this session hands out, fixed at its first use: the
        // size and the picture asked next must match, even when the decorated one becomes ready
        // in between (OwnDecoration).
        private byte[] _shown;

        private byte[] Shown()
        {
            if (_shown != null)
            {
                return _shown;
            }

            byte[] image = EnsureSwitchJpeg(_profile.Image);

            if (!Ryujinx.Common.Configuration.HomeMenuVanilla.Enabled && Ryujinx.Common.Configuration.OnlineAccount.IsLinked &&
                string.Equals(Ryujinx.Common.Configuration.OnlineAccount.ProfileUserId, _profile.UserId.ToString(), System.StringComparison.OrdinalIgnoreCase))
            {
                image = OwnDecoration.Apply(image);
            }

            return _shown = image;
        }

        private static byte[] EnsureSwitchJpeg(byte[] raw)
        {
            if (raw == null || raw.Length < 2)
            {
                return raw;
            }

            // Already a JPEG (SOI marker 0xFF 0xD8): Switch qLaunch decodes it natively.
            if (raw[0] == 0xFF && raw[1] == 0xD8)
            {
                return raw;
            }

            try
            {
                using SkiaSharp.SKBitmap decoded = SkiaSharp.SKBitmap.Decode(raw);
                if (decoded == null)
                {
                    return raw;
                }

                const int size = 256;
                using SkiaSharp.SKBitmap canvasBitmap = new(size, size, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
                using (SkiaSharp.SKCanvas canvas = new(canvasBitmap))
                {
                    canvas.Clear(new SkiaSharp.SKColor(0x1E, 0x1E, 0x24));
                    using SkiaSharp.SKImage img = SkiaSharp.SKImage.FromBitmap(decoded);
                    canvas.DrawImage(img, new SkiaSharp.SKRect(0, 0, size, size), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
                }

                using SkiaSharp.SKImage finalImg = SkiaSharp.SKImage.FromBitmap(canvasBitmap);
                using SkiaSharp.SKData jpeg = finalImg.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                return jpeg?.ToArray() ?? raw;
            }
            catch
            {
                return raw;
            }
        }

        public ResultCode GetImageSize(ServiceCtx context)
        {
            context.ResponseData.Write(Shown().Length);

            return ResultCode.Success;
        }

        public ResultCode LoadImage(ServiceCtx context)
        {
            ulong bufferPosition = context.Request.ReceiveBuff[0].Position;
            ulong bufferLen = context.Request.ReceiveBuff[0].Size;

            byte[] image = Shown();

            if ((ulong)image.Length > bufferLen)
            {
                return ResultCode.InvalidBufferSize;
            }

            context.Memory.Write(bufferPosition, image);

            context.ResponseData.Write(image.Length);

            return ResultCode.Success;
        }

        public ResultCode GetImageId(ServiceCtx context)
        {
            byte[] image = _profile.Image;
            (ulong first, ulong second) = image is { Length: > 0 }
                ? Ryujinx.Common.CityHash.Hash128(image)
                : (0UL, 0UL);

            context.ResponseData.Write(first);
            context.ResponseData.Write(second);

            return ResultCode.Success;
        }

        // [OpenPak, HOME Menu work] The profile as the console stores it: the nickname and the
        // icon (character, background) the user page set, kept with the emulator's profile. The
        // user data (which icon, which colour) is kept beside it, for the page to read back.
        private string UserDataPath => System.IO.Path.Combine(
            Ryujinx.Common.Configuration.AppDataManager.BaseDirPath, "system", "openpak_profile_userdata", _profile.UserId + ".bin");

        public ResultCode Store(ServiceCtx context)
        {
            return StoreImpl(context, withImage: false);
        }

        public ResultCode StoreWithImage(ServiceCtx context)
        {
            return StoreImpl(context, withImage: true);
        }

        private ResultCode StoreImpl(ServiceCtx context, bool withImage)
        {
            // nn::account::profile::ProfileBase: uid (0x10), timestamp (8), nickname (0x20).
            context.RequestData.ReadBytes(0x18);

            string name = Encoding.UTF8.GetString(context.RequestData.ReadBytes(0x20)).TrimEnd('\0');

            byte[] userData = new byte[context.Request.PtrBuff[0].Size];

            context.Memory.Read(context.Request.PtrBuff[0].Position, userData);

            byte[] image = null;

            if (withImage && context.Request.SendBuff.Count > 0 && context.Request.SendBuff[0].Size > 0)
            {
                image = new byte[context.Request.SendBuff[0].Size];

                context.Memory.Read(context.Request.SendBuff[0].Position, image);
            }

            string newName = name.Length > 0 && name != _profile.Name ? name : null;

            // The account bound to this profile takes the change first; refused (offline, name
            // taken), nothing is changed here either.
            if ((newName != null || image != null) &&
                !Ryujinx.Common.Configuration.OnlineProfileEdits.TryPush(_profile.UserId.ToString(), newName, image))
            {
                Logger.Warning?.Print(LogClass.ServiceAcc, $"[acc] profile {_profile.UserId}: the account did not take the change, nothing stored.");

                return ResultCode.InternetRequestDenied;
            }

            AccountManager accounts = context.Device.System.AccountManager;

            if (newName != null)
            {
                accounts.SetUserName(_profile.UserId, newName);
            }

            if (image != null)
            {
                accounts.SetUserImage(_profile.UserId, image);
            }

            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(UserDataPath));
                System.IO.File.WriteAllBytes(UserDataPath, userData);
            }
            catch (System.Exception)
            {
                // kept for this session only
            }

            Logger.Info?.Print(LogClass.ServiceAcc, $"[acc] profile {_profile.UserId} stored: name {(newName ?? "unchanged")}, icon {(image != null ? image.Length + " bytes" : "unchanged")}.");

            return ResultCode.Success;
        }
    }
}
