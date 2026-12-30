using Ryujinx.Common.Logging;
using Ryujinx.HLE.HOS.Services.Am.AppletAE;
using System;
using System.Buffers.Binary;

namespace Ryujinx.HLE.HOS.Applets.MiiEdit
{
    /// <summary>
    /// Handles library applet requests for MiiEdit (0x12) cleanly by returning a valid
    /// MiiEditResult.Cancel output structure sized for the requested input version/mode.
    /// Returning DummyApplet's 8 zero bytes reports MiiEditResult.Success (0) with a
    /// truncated/zeroed payload, causing games like Super Smash Bros. Ultimate to crash
    /// with a null pointer dereference when creating or editing a Mii.
    /// </summary>
    internal class MiiEditApplet : IApplet
    {
        public const int ResultSuccess = 0;
        public const int ResultCancel = 1;

        public const int ModeShowMiiEdit = 0;
        public const int ModeAppendMii = 1;
        public const int ModeAppendMiiImage = 2;
        public const int ModeUpdateMiiImage = 3;
        public const int ModeCreateMii = 4;
        public const int ModeEditMii = 5;

        public const int AppletOutputSize = 0x20;
        public const int AppletOutputForCharInfoEditingSize = 0x80;

        private readonly Horizon _system;
        private AppletSession _normalSession;

        public event EventHandler AppletStateChanged;

        public MiiEditApplet(Horizon system)
        {
            _system = system;
        }

        public ResultCode Start(AppletSession normalSession, AppletSession interactiveSession)
        {
            _normalSession = normalSession;

            byte[] miiInput = null;
            while (_normalSession.TryPop(out byte[] data))
            {
                if (data is { Length: >= 8 })
                {
                    miiInput = data;
                }
            }

            (int version, int mode) = ParseInputHeader(miiInput);
            byte[] response = BuildCancelResponse(version, mode);

            Logger.Warning?.Print(
                LogClass.ServiceAm,
                $"MiiEdit applet (version={version}, mode={mode}) cancelled cleanly (output=0x{response.Length:X} bytes). Use Actions -> Open Mii Editor from the main menu to create or edit Miis.");

            _normalSession.Push(response);
            AppletStateChanged?.Invoke(this, null);
            _system.ReturnFocus();

            return ResultCode.Success;
        }

        internal static (int Version, int Mode) ParseInputHeader(byte[] input)
        {
            if (input == null || input.Length < 8)
            {
                return (3, ModeShowMiiEdit);
            }

            int version = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(0, 4));
            int mode = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(4, 4));
            return (version, mode);
        }

        internal static byte[] BuildCancelResponse(int version, int mode)
        {
            bool charInfoEditing = version >= 4 || mode is ModeCreateMii or ModeEditMii;
            byte[] output = new byte[charInfoEditing ? AppletOutputForCharInfoEditingSize : AppletOutputSize];

            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0, 4), ResultCancel);
            if (!charInfoEditing)
            {
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), -1);
            }

            return output;
        }
    }
}
