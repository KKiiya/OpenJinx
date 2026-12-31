using Ryujinx.Common.Logging;
using Ryujinx.HLE.HOS.Services.Arp;
using System;
using static LibHac.Ns.ApplicationControlProperty;

namespace Ryujinx.HLE.HOS.Services.Pctl.ParentalControlServiceFactory
{
    partial class IParentalControlService : DisposableIpcService
    {
        [CommandCmif(1451)]
        // StartPlayTimer()
        public ResultCode StartPlayTimer(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(1452)]
        // StopPlayTimer()
        public ResultCode StopPlayTimer(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        private readonly ulong _pid;
        private readonly StubEvent _synchronizationEvent;
        private readonly StubEvent _playTimerEvent;
        private readonly StubEvent _unlinkedEvent;
        private readonly StubEvent _pinCodeChangedEvent;
        private readonly int _permissionFlag;
        private ulong _titleId;
        private ParentalControlFlagValue _parentalControlFlag;

        public IParentalControlService(ServiceCtx context, ulong pid, bool withInitialize, int permissionFlag)
        {
            _pid = pid;
            _synchronizationEvent = new StubEvent(context);
            _playTimerEvent = new StubEvent(context);
            _unlinkedEvent = new StubEvent(context);
            _pinCodeChangedEvent = new StubEvent(context);
            ParentalControls.PinChanged += _pinCodeChangedEvent.Signal;
            _permissionFlag = permissionFlag;

            if (withInitialize)
            {
                Initialize(context);
            }
        }

        [CommandCmif(1)] // 4.0.0+
        // Initialize()
        public ResultCode Initialize(ServiceCtx context)
        {
            if ((_permissionFlag & 0x8001) == 0)
            {
                return ResultCode.PermissionDenied;
            }

            ResultCode resultCode = ResultCode.InvalidPid;

            if (_pid != 0)
            {
                if ((_permissionFlag & 0x40) == 0)
                {
                    ulong titleId = ApplicationLaunchProperty.GetByPid(context, _pid).TitleId;

                    if (titleId != 0)
                    {
                        _titleId = titleId;
                        var process = context.Device.Processes.GetProcess(_pid);

                        // TODO: Call nn::arp::GetApplicationControlProperty here when implemented, if it return ResultCode.Success we assign fields.
                        _parentalControlFlag = process.ApplicationControlProperties.ParentalControlFlag;
                    }
                }

                if (_titleId != 0)
                {
                    // TODO: Service store some private fields in another object.

                    if ((_permissionFlag & 0x8040) == 0)
                    {
                        // TODO: Service store TitleId and FreeCommunicationEnabled in another object.
                        //       When it's done it signal an event in this object.
                        Logger.Stub?.PrintStub(LogClass.ServicePctl);
                    }
                }

                resultCode = ResultCode.Success;
            }

            return resultCode;
        }

        [CommandCmif(1013)] // 4.0.0+
        // ConfirmStereoVisionPermission()
        public ResultCode ConfirmStereoVisionPermission(ServiceCtx context)
        {
            return IsStereoVisionPermittedImpl();
        }

        [CommandCmif(1061)] // 4.0.0+
        // ConfirmStereoVisionRestrictionConfigurable()
        public ResultCode ConfirmStereoVisionRestrictionConfigurable(ServiceCtx context)
        {
            if ((_permissionFlag & 2) == 0)
            {
                return ResultCode.PermissionDenied;
            }

            return ResultCode.Success;
        }

        [CommandCmif(1062)] // 4.0.0+
        // GetStereoVisionRestriction() -> bool
        public ResultCode GetStereoVisionRestriction(ServiceCtx context)
        {
            if ((_permissionFlag & 0x200) == 0)
            {
                return ResultCode.PermissionDenied;
            }

            context.ResponseData.Write(ParentalControls.StereoVision);

            return ResultCode.Success;
        }

        [CommandCmif(1063)] // 4.0.0+
        // SetStereoVisionRestriction(bool)
        public ResultCode SetStereoVisionRestriction(ServiceCtx context)
        {
            if ((_permissionFlag & 0x200) == 0)
            {
                return ResultCode.PermissionDenied;
            }

            bool stereoVisionRestriction = context.RequestData.ReadBoolean();

            ParentalControls.StereoVision = stereoVisionRestriction;

            return ResultCode.Success;
        }

        [CommandCmif(1064)] // 5.0.0+
        // ResetConfirmedStereoVisionPermission()
        public ResultCode ResetConfirmedStereoVisionPermission(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(1065)] // 5.0.0+
        // IsStereoVisionPermitted() -> bool
        public ResultCode IsStereoVisionPermitted(ServiceCtx context)
        {
            bool isStereoVisionPermitted = false;

            ResultCode resultCode = IsStereoVisionPermittedImpl();

            if (resultCode == ResultCode.Success)
            {
                isStereoVisionPermitted = true;
            }

            context.ResponseData.Write(isStereoVisionPermitted);

            return resultCode;
        }

        private static ResultCode IsStereoVisionPermittedImpl()
            => ParentalControls.IsStereoVisionRestricted ? ResultCode.StereoVisionDenied : ResultCode.Success;
        // [OpenPak, HOME Menu work] No play timer runs and the console is not linked to the mobile app: the
        // play time limit is only set from there.

        [CommandCmif(1432)]
        // GetSynchronizationEvent() -> handle<copy>
        public ResultCode GetSynchronizationEvent(ServiceCtx context) { _synchronizationEvent.ReplyWithHandle(context); return ResultCode.Success; }

        [CommandCmif(1453)]
        // IsPlayTimerEnabled() -> bool
        public ResultCode IsPlayTimerEnabled(ServiceCtx context)
        {
            context.ResponseData.Write(false);

            return ResultCode.Success;
        }

        [CommandCmif(1454)]
        // GetPlayTimerRemainingTime() -> nn::TimeSpanType
        public ResultCode GetPlayTimerRemainingTime(ServiceCtx context)
        {
            context.ResponseData.Write(0L);

            return ResultCode.Success;
        }

        [CommandCmif(1455)]
        // IsRestrictedByPlayTimer() -> bool
        public ResultCode IsRestrictedByPlayTimer(ServiceCtx context)
        {
            context.ResponseData.Write(false);

            return ResultCode.Success;
        }

        [CommandCmif(1457)]
        // GetPlayTimerEventToRequestSuspension() -> handle<copy>
        public ResultCode GetPlayTimerEventToRequestSuspension(ServiceCtx context) { _playTimerEvent.ReplyWithHandle(context); return ResultCode.Success; }

        [CommandCmif(1458)]
        // IsPlayTimerAlarmDisabled() -> bool
        public ResultCode IsPlayTimerAlarmDisabled(ServiceCtx context)
        {
            context.ResponseData.Write(false);

            return ResultCode.Success;
        }

        [CommandCmif(1459)]
        // GetPlayTimerRemainingTimeDisplayInfo() -> nn::pctl::PlayTimerRemainingTimeDisplayInfo
        public ResultCode GetPlayTimerRemainingTimeDisplayInfo(ServiceCtx context)
        {
            byte[] info = new byte[0x18];
            info[0] = 7;

            context.ResponseData.Write(info);

            return ResultCode.Success;
        }

        [CommandCmif(1460)] // 23.0.0+
        // GetPlayTimerRemainingTimeDisplayInfo2(u8) -> bytes<0x18>
        public ResultCode GetPlayTimerRemainingTimeDisplayInfo2(ServiceCtx context)
        {
            _ = context.RequestData.ReadByte();

            byte[] info = new byte[0x18];
            info[0] = 7;

            context.ResponseData.Write(info);

            return ResultCode.Success;
        }

        [CommandCmif(145601)]
        // GetPlayTimerSettings() -> nn::pctl::PlayTimerSettings
        public ResultCode GetPlayTimerSettings(ServiceCtx context)
        {
            context.ResponseData.Write(new byte[0x44]);

            return ResultCode.Success;
        }

        [CommandCmif(1473)]
        // GetUnlinkedEvent() -> handle<copy>
        public ResultCode GetUnlinkedEvent(ServiceCtx context) { _unlinkedEvent.ReplyWithHandle(context); return ResultCode.Success; }
        [CommandCmif(1403)]
        // IsPairingActive() -> bool
        public ResultCode IsPairingActive(ServiceCtx context)
        {
            context.ResponseData.Write(false);

            return ResultCode.Success;
        }
    }
}
