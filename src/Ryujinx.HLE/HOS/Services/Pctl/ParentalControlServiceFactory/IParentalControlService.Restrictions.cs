using Ryujinx.HLE.HOS.SystemState;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static LibHac.Ns.ApplicationControlProperty;

namespace Ryujinx.HLE.HOS.Services.Pctl.ParentalControlServiceFactory
{
    // The restrictions and the PIN, see ParentalControls. The permission each command needs and the results
    // are those of firmware 22.5.0.
    partial class IParentalControlService
    {
        private const int PermissionSnsPost = 0x2;
        private const int PermissionSettings = 0x4;
        private const int PermissionPinCode = 0x10;
        private const int PermissionMasterKey = 0x20;
        private const int PermissionReset = 0x40;
        private const int PermissionLaunch = 0x80;
        private const int PermissionStatus = 0x100;

        // nn::pctl::FreeCommunicationApplicationInfo: the id of the game and whether it is restricted.
        private const int CommunicationApplicationSize = 0x10;

        private bool IsAllowed(int permission) => (_permissionFlag & permission) != 0;

        private static RegionCode Region(ServiceCtx context)
        {
            RegionCode region = (RegionCode)context.Device.System.State.DesiredRegionCode;

            return region is < RegionCode.Min or > RegionCode.Max ? RegionCode.USA : region;
        }

        private static SystemLanguage Language(ServiceCtx context) => context.Device.System.State.DesiredSystemLanguage;

        protected override void Dispose(bool isDisposing)
        {
            if (isDisposing)
            {
                ParentalControls.PinChanged -= _pinCodeChangedEvent.Signal;
            }
        }

        [CommandCmif(1001)]
        // CheckFreeCommunicationPermission()
        public ResultCode CheckFreeCommunicationPermission(ServiceCtx context) => IsFreeCommunicationAvailable(context);

        [CommandCmif(1002)]
        // ConfirmLaunchApplicationPermission(b8, nn::ncm::ApplicationId, buffer<s8, 9> rating_age)
        public ResultCode ConfirmLaunchApplicationPermission(ServiceCtx context) => ConfirmRating(context, ResultCode.RestrictedByRating);

        [CommandCmif(1003)]
        // ConfirmResumeApplicationPermission(b8, nn::ncm::ApplicationId, buffer<s8, 9> rating_age)
        public ResultCode ConfirmResumeApplicationPermission(ServiceCtx context) => ConfirmRating(context, ResultCode.RestrictedByRating);

        [CommandCmif(1019)] // 20.0.0+
        // ConfirmLaunchApplicationPermission(u8, b8, nn::ncm::ApplicationId, buffer<s8, 9> rating_age)
        public ResultCode ConfirmLaunchApplicationPermissionEx(ServiceCtx context) => ConfirmRating(context, ResultCode.RestrictedByRating);

        [CommandCmif(1004)]
        // ConfirmSnsPostPermission()
        public ResultCode ConfirmSnsPostPermission(ServiceCtx context)
        {
            if (!IsAllowed(PermissionSnsPost))
            {
                return ResultCode.PermissionDenied;
            }

            return ParentalControls.IsSnsPostRestricted ? ResultCode.SnsPostRestricted : ResultCode.Success;
        }

        [CommandCmif(1005)]
        // ConfirmSystemSettingsPermission()
        public ResultCode ConfirmSystemSettingsPermission(ServiceCtx context)
        {
            if (!IsAllowed(PermissionStatus))
            {
                return ResultCode.PermissionDenied;
            }

            return ParentalControls.Enabled ? ResultCode.Restricted : ResultCode.Success;
        }

        [CommandCmif(1006)]
        // IsRestrictionTemporaryUnlocked() -> b8
        public ResultCode IsRestrictionTemporaryUnlocked(ServiceCtx context)
            => Reply(context, PermissionStatus, ParentalControls.TemporarilyUnlocked);

        [CommandCmif(1007)]
        // RevertRestrictionTemporaryUnlocked()
        public ResultCode RevertRestrictionTemporaryUnlocked(ServiceCtx context) => Apply(PermissionSettings, ParentalControls.Relock);

        [CommandCmif(1008)]
        // EnterRestrictedSystemSettings()
        public ResultCode EnterRestrictedSystemSettings(ServiceCtx context) => Apply(PermissionSettings, ParentalControls.EnterRestrictedSettings);

        [CommandCmif(1009)]
        // LeaveRestrictedSystemSettings()
        public ResultCode LeaveRestrictedSystemSettings(ServiceCtx context) => Apply(PermissionSettings, ParentalControls.LeaveRestrictedSettings);

        [CommandCmif(1010)]
        // IsRestrictedSystemSettingsEntered() -> b8
        public ResultCode IsRestrictedSystemSettingsEntered(ServiceCtx context)
            => Reply(context, PermissionStatus, ParentalControls.Enabled && ParentalControls.RestrictedSettingsEntered);

        [CommandCmif(1011)]
        // RevertRestrictedSystemSettingsEntered()
        public ResultCode RevertRestrictedSystemSettingsEntered(ServiceCtx context)
            => Apply(PermissionSettings, ParentalControls.ResetRestrictedSettingsEntered);

        [CommandCmif(1012)]
        // GetRestrictedFeatures() -> u32
        public ResultCode GetRestrictedFeatures(ServiceCtx context)
        {
            if (!IsAllowed(PermissionStatus))
            {
                return ResultCode.PermissionDenied;
            }

            context.ResponseData.Write(ParentalControls.RestrictedFeatures);

            return ResultCode.Success;
        }

        [CommandCmif(1016)] // 6.0.0+
        // ConfirmShowNewsPermission(buffer<s8, 9> rating_age)
        public ResultCode ConfirmShowNewsPermission(ServiceCtx context)
        {
            if (!IsAllowed(PermissionStatus))
            {
                return ResultCode.PermissionDenied;
            }

            return IsRatingRestricted(context) ? ResultCode.NewsRestrictedByRating : ResultCode.Success;
        }

        [CommandCmif(1017)] // 10.0.0+
        // EndFreeCommunication()
        public ResultCode EndFreeCommunication(ServiceCtx context) => ResultCode.Success;

        [CommandCmif(1018)] // 10.0.0+
        // IsFreeCommunicationAvailable()
        public ResultCode IsFreeCommunicationAvailable(ServiceCtx context)
        {
            return _parentalControlFlag == ParentalControlFlagValue.FreeCommunication && ParentalControls.IsFreeCommunicationRestricted(_titleId)
                ? ResultCode.FreeCommunicationDisabled
                : ResultCode.Success;
        }

        [CommandCmif(1031)]
        // IsRestrictionEnabled() -> b8
        public ResultCode IsRestrictionEnabled(ServiceCtx context)
            => Reply(context, PermissionReset | PermissionStatus, ParentalControls.Enabled);

        [CommandCmif(1032)]
        // GetSafetyLevel() -> u32
        public ResultCode GetSafetyLevel(ServiceCtx context)
        {
            if (!IsAllowed(PermissionSettings))
            {
                return ResultCode.PermissionDenied;
            }

            context.ResponseData.Write((uint)ParentalControls.Level);

            return ResultCode.Success;
        }

        [CommandCmif(1033)]
        // SetSafetyLevel(u32)
        public ResultCode SetSafetyLevel(ServiceCtx context)
        {
            uint level = context.RequestData.ReadUInt32();

            if (!IsAllowed(PermissionSettings))
            {
                return ResultCode.PermissionDenied;
            }

            if (level > (uint)ParentalControlLevel.Teen)
            {
                return ResultCode.InvalidPid;
            }

            ParentalControls.SetLevel((ParentalControlLevel)level, Region(context), Language(context));

            return ResultCode.Success;
        }

        [CommandCmif(1034)]
        // GetSafetyLevelSettings(u32) -> nn::pctl::RestrictionSettings
        public ResultCode GetSafetyLevelSettings(ServiceCtx context)
        {
            uint level = context.RequestData.ReadUInt32();

            if (!IsAllowed(PermissionSettings))
            {
                return ResultCode.PermissionDenied;
            }

            if (level > (uint)ParentalControlLevel.Teen)
            {
                return ResultCode.InvalidPid;
            }

            Write(context, ParentalControls.SettingsOf((ParentalControlLevel)level, Region(context)));

            return ResultCode.Success;
        }

        [CommandCmif(1035)]
        // GetCurrentSettings() -> nn::pctl::RestrictionSettings
        public ResultCode GetCurrentSettings(ServiceCtx context)
        {
            if (!IsAllowed(PermissionSettings))
            {
                return ResultCode.PermissionDenied;
            }

            Write(context, ParentalControls.Current);

            return ResultCode.Success;
        }

        [CommandCmif(1036)]
        // SetCustomSafetyLevelSettings(nn::pctl::RestrictionSettings)
        public ResultCode SetCustomSafetyLevelSettings(ServiceCtx context)
        {
            byte ratingAge = context.RequestData.ReadByte();
            bool snsPost = context.RequestData.ReadBoolean();
            bool freeCommunication = context.RequestData.ReadBoolean();

            return Apply(PermissionSettings, () => ParentalControls.SetCustomSettings(
                new ParentalControlSettings(ratingAge, snsPost, freeCommunication), Region(context), Language(context)));
        }

        [CommandCmif(1037)]
        // GetDefaultRatingOrganization() -> u32
        public ResultCode GetDefaultRatingOrganization(ServiceCtx context)
        {
            if (!IsAllowed(PermissionLaunch))
            {
                return ResultCode.PermissionDenied;
            }

            context.ResponseData.Write((uint)ParentalControls.Organization(Region(context), Language(context)));

            return ResultCode.Success;
        }

        [CommandCmif(1038)]
        // SetDefaultRatingOrganization(u32)
        public ResultCode SetDefaultRatingOrganization(ServiceCtx context)
        {
            byte organization = (byte)context.RequestData.ReadUInt32();

            return Apply(PermissionSettings, () => ParentalControls.SetOrganization(organization));
        }

        [CommandCmif(1039)]
        // GetFreeCommunicationApplicationListCount() -> s32
        public ResultCode GetFreeCommunicationApplicationListCount(ServiceCtx context)
        {
            if (!IsAllowed(PermissionSettings))
            {
                return ResultCode.PermissionDenied;
            }

            context.ResponseData.Write(ParentalControls.CommunicationApplications.Length);

            return ResultCode.Success;
        }

        [CommandCmif(1042)]
        // AddToFreeCommunicationApplicationList(nn::ncm::ApplicationId)
        public ResultCode AddToFreeCommunicationApplicationListOld(ServiceCtx context)
        {
            ulong applicationId = context.RequestData.ReadUInt64();

            return Apply(PermissionSettings, () => ParentalControls.AddCommunicationApplication(applicationId, false));
        }

        [CommandCmif(1050)] // 20.0.0+
        // AddToFreeCommunicationApplicationList(b8 restricted, nn::ncm::ApplicationId)
        public ResultCode AddToFreeCommunicationApplicationList(ServiceCtx context)
        {
            bool restricted = (context.RequestData.ReadUInt64() & 1) != 0; // b8 and its padding
            ulong applicationId = context.RequestData.ReadUInt64();

            return Apply(PermissionSettings, () => ParentalControls.AddCommunicationApplication(applicationId, restricted));
        }

        [CommandCmif(1043)]
        // DeleteSettings()
        public ResultCode DeleteSettings(ServiceCtx context) => Apply(PermissionSettings | PermissionReset, ParentalControls.Delete);

        [CommandCmif(1044)]
        // GetFreeCommunicationApplicationList(s32 offset) -> (s32 count, buffer<nn::pctl::FreeCommunicationApplicationInfo, 6>)
        public ResultCode GetFreeCommunicationApplicationList(ServiceCtx context)
        {
            int offset = context.RequestData.ReadInt32();

            if (!IsAllowed(PermissionSettings))
            {
                return ResultCode.PermissionDenied;
            }

            if (offset < 0)
            {
                return ResultCode.InvalidPid;
            }

            KeyValuePair<ulong, bool>[] applications = ParentalControls.CommunicationApplications;
            ulong position = context.Request.ReceiveBuff[0].Position;
            int count = (int)Math.Min(context.Request.ReceiveBuff[0].Size / CommunicationApplicationSize, (ulong)Math.Max(0, applications.Length - offset));

            for (int i = 0; i < count; i++)
            {
                (ulong id, bool restricted) = applications[offset + i];

                context.Memory.Write(position, id);
                context.Memory.Write(position + 8, restricted ? 1UL : 0UL);
                position += CommunicationApplicationSize;
            }

            context.ResponseData.Write(count);

            return ResultCode.Success;
        }

        [CommandCmif(1045)]
        // UpdateFreeCommunicationApplicationList(buffer<nn::pctl::FreeCommunicationApplicationInfo, 5>)
        public ResultCode UpdateFreeCommunicationApplicationList(ServiceCtx context)
        {
            ulong position = context.Request.SendBuff[0].Position;
            ulong count = context.Request.SendBuff[0].Size / CommunicationApplicationSize;
            List<KeyValuePair<ulong, bool>> applications = [];

            for (ulong i = 0; i < count; i++, position += CommunicationApplicationSize)
            {
                applications.Add(new(context.Memory.Read<ulong>(position), (context.Memory.Read<byte>(position + 8) & 1) != 0));
            }

            return Apply(PermissionSettings, () => ParentalControls.UpdateCommunicationApplications(applications));
        }

        [CommandCmif(1049)] // 11.0.0+
        // ResetFreeCommunicationApplicationList()
        public ResultCode ResetFreeCommunicationApplicationList(ServiceCtx context)
            => Apply(PermissionSettings, ParentalControls.ClearCommunicationApplications);

        [CommandCmif(1201)]
        // UnlockRestrictionTemporarily(buffer<nn::pctl::PinCode, 9>)
        public ResultCode UnlockRestrictionTemporarily(ServiceCtx context)
        {
            ResultCode result = CheckPinCode(context);

            if (result == ResultCode.Success)
            {
                ParentalControls.Unlock();
            }

            return result;
        }

        [CommandCmif(1202)]
        // UnlockSystemSettingsRestriction(buffer<nn::pctl::PinCode, 9>)
        public ResultCode UnlockSystemSettingsRestriction(ServiceCtx context) => CheckPinCode(context);

        [CommandCmif(1209)] // 22.0.0+
        // UnlockSystemSettingsRestriction(u8, buffer<nn::pctl::PinCode, 9>)
        public ResultCode UnlockSystemSettingsRestrictionEx(ServiceCtx context) => CheckPinCode(context);

        [CommandCmif(1203)]
        // SetPinCode(buffer<nn::pctl::PinCode, 9>)
        public ResultCode SetPinCode(ServiceCtx context)
        {
            if (!IsAllowed(PermissionPinCode))
            {
                return ResultCode.PermissionDenied;
            }

            return ParentalControls.SetPin(ReadPinCode(context)) ? ResultCode.Success : ResultCode.InvalidPid;
        }

        [CommandCmif(1204)]
        // GenerateInquiryCode() -> nn::pctl::InquiryCode
        public ResultCode GenerateInquiryCode(ServiceCtx context)
        {
            if (!IsAllowed(PermissionMasterKey))
            {
                return ResultCode.PermissionDenied;
            }

            byte[] code = new byte[0x20];

            Encoding.ASCII.GetBytes($"11{RandomNumberGenerator.GetInt32(100_000_000):D8}").CopyTo(code, 0);
            context.ResponseData.Write(code);

            return ResultCode.Success;
        }

        [CommandCmif(1205)]
        // CheckMasterKey(nn::pctl::InquiryCode, buffer<nn::pctl::MasterKey, 9>) -> b8
        // The key comes from the support of the console's maker: there is none for the emulator.
        public ResultCode CheckMasterKey(ServiceCtx context) => Reply(context, PermissionMasterKey, false);

        [CommandCmif(1206)]
        // GetPinCodeLength() -> s32
        public ResultCode GetPinCodeLength(ServiceCtx context)
        {
            if (!IsAllowed(PermissionPinCode))
            {
                return ResultCode.PermissionDenied;
            }

            context.ResponseData.Write(ParentalControls.Pin.Length);

            return ResultCode.Success;
        }

        [CommandCmif(1207)]
        // GetPinCodeChangedEvent() -> handle<copy>
        public ResultCode GetPinCodeChangedEvent(ServiceCtx context)
        {
            if (!IsAllowed(PermissionPinCode))
            {
                return ResultCode.PermissionDenied;
            }

            _pinCodeChangedEvent.ReplyWithHandle(context);

            return ResultCode.Success;
        }

        [CommandCmif(1208)] // 4.0.0+
        // GetPinCode() -> (s32 length, buffer<nn::pctl::PinCode, 0xa>)
        public ResultCode GetPinCode(ServiceCtx context)
        {
            if (!IsAllowed(PermissionPinCode))
            {
                return ResultCode.PermissionDenied;
            }

            string pin = ParentalControls.Pin;
            byte[] buffer = new byte[context.Request.RecvListBuff[0].Size];

            Encoding.ASCII.GetBytes(pin).AsSpan(0, Math.Min(pin.Length, buffer.Length)).CopyTo(buffer);
            context.Memory.Write(context.Request.RecvListBuff[0].Position, buffer);
            context.ResponseData.Write(pin.Length);

            return ResultCode.Success;
        }

        [CommandCmif(1471)]
        // NotifyWrongPinCodeInputManyTimes()
        public ResultCode NotifyWrongPinCodeInputManyTimes(ServiceCtx context) => ResultCode.Success;

        private ResultCode ConfirmRating(ServiceCtx context, ResultCode restricted)
        {
            if (!IsAllowed(PermissionLaunch))
            {
                return ResultCode.PermissionDenied;
            }

            return IsRatingRestricted(context) ? restricted : ResultCode.Success;
        }

        private static bool IsRatingRestricted(ServiceCtx context)
        {
            byte[] ratings = new byte[context.Request.PtrBuff[0].Size];

            context.Memory.Read(context.Request.PtrBuff[0].Position, ratings);

            return ParentalControls.IsRatingRestricted(MemoryMarshal.Cast<byte, sbyte>(ratings), Region(context), Language(context));
        }

        private static string ReadPinCode(ServiceCtx context)
        {
            byte[] pin = new byte[context.Request.PtrBuff[0].Size];

            context.Memory.Read(context.Request.PtrBuff[0].Position, pin);

            int length = Array.IndexOf(pin, (byte)0);

            return Encoding.ASCII.GetString(pin, 0, length < 0 ? pin.Length : length);
        }

        private ResultCode CheckPinCode(ServiceCtx context)
        {
            if (!IsAllowed(PermissionPinCode))
            {
                return ResultCode.PermissionDenied;
            }

            if (!ParentalControls.Enabled)
            {
                return ResultCode.PinCodeNotSet;
            }

            return ParentalControls.IsPin(ReadPinCode(context)) ? ResultCode.Success : ResultCode.WrongPinCode;
        }

        private ResultCode Apply(int permission, Action action)
        {
            if (!IsAllowed(permission))
            {
                return ResultCode.PermissionDenied;
            }

            action();

            return ResultCode.Success;
        }

        private ResultCode Reply(ServiceCtx context, int permission, bool value)
        {
            if (!IsAllowed(permission))
            {
                return ResultCode.PermissionDenied;
            }

            context.ResponseData.Write(value);

            return ResultCode.Success;
        }

        private static void Write(ServiceCtx context, ParentalControlSettings settings)
        {
            context.ResponseData.Write(settings.RatingAge);
            context.ResponseData.Write(settings.SnsPost);
            context.ResponseData.Write(settings.FreeCommunication);
        }
    }
}
