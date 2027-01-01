namespace Ryujinx.HLE.HOS.Services.Am.AppletAE.AllSystemAppletProxiesService.SystemAppletProxy
{
    class IAppletCommonFunctions : IpcService
    {
        // [OpenPak, HOME Menu work]
        [CommandCmif(42)] // 8.0.0+
        // SetDisplayMagnification(f32 x, f32 y, f32 width, f32 height): the zoom of the console,
        // not applied here. The overlay sets the whole screen (0, 0, 1, 1) when it starts.
        public ResultCode SetDisplayMagnification(ServiceCtx context)
        {
            float x = context.RequestData.ReadSingle();
            float y = context.RequestData.ReadSingle();
            float width = context.RequestData.ReadSingle();
            float height = context.RequestData.ReadSingle();

            Ryujinx.Common.Logging.Logger.Stub?.PrintStub(Ryujinx.Common.Logging.LogClass.ServiceAm, new { x, y, width, height });

            return ResultCode.Success;
        }

        [CommandCmif(51)] // 8.0.0+
        // GetHomeButtonDoubleClickEnabled() -> bool
        public ResultCode GetHomeButtonDoubleClickEnabled(ServiceCtx context)
        {
            context.ResponseData.Write(false);

            return ResultCode.Success;
        }

        [CommandCmif(70)] // 11.0.0+
        // SetCpuBoostRequestPriority(s32)
        public ResultCode SetCpuBoostRequestPriority(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(350)]
        // Called by the HOME Menu at start on some machines, with a 32-bit value (15 seen in a
        // player's log), nothing given back: accepted (it used to stop the emulator).
        public ResultCode OpenPakCommand350(ServiceCtx context)
        {
            uint value = context.RequestData.BaseStream.Length - context.RequestData.BaseStream.Position >= 4 ? context.RequestData.ReadUInt32() : 0;

            Ryujinx.Common.Logging.Logger.Stub?.PrintStub(Ryujinx.Common.Logging.LogClass.ServiceAm, new { value });

            return ResultCode.Success;
        }

        public IAppletCommonFunctions() { }
    }
}
