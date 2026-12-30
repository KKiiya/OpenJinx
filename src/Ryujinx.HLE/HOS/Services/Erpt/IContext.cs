namespace Ryujinx.HLE.HOS.Services.Erpt
{
    [Service("erpt:c")]
    class IContext : IpcService
    {
        public IContext(ServiceCtx context) { }

        [CommandCmif(0)]
        // SubmitContext(buffer<ContextEntry, 0x5>, buffer<FieldList, 0x5>)
        public ResultCode SubmitContext(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(1)]
        // CreateReportV0(u32 report_type, buffer<ContextEntry, 0x5>, buffer<ReportList, 0x5>, buffer<ReportMetaData, 0x5>)
        public ResultCode CreateReportV0(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(2)] // 3.0.0+
        // SetInitialLaunchSettingsCompletionTime(bytes<0x18>)
        public ResultCode SetInitialLaunchSettingsCompletionTime(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(3)] // 3.0.0+
        // ClearInitialLaunchSettingsCompletionTime()
        public ResultCode ClearInitialLaunchSettingsCompletionTime(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(4)] // 3.0.0-11.0.1
        // UpdatePowerOnTime()
        public ResultCode UpdatePowerOnTime(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(5)] // 21.0.0+
        // CreateReportWithAdditionalContext(...)
        public ResultCode CreateReportWithAdditionalContext(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(7)] // 6.0.0+
        // UpdateApplicationLaunchTime()
        public ResultCode UpdateApplicationLaunchTime(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(10)] // 8.0.0+
        // CreateReportWithAttachments(...)
        public ResultCode CreateReportWithAttachments(ServiceCtx context)
        {
            return ResultCode.Success;
        }
    }
}
