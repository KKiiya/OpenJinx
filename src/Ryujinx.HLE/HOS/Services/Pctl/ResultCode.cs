namespace Ryujinx.HLE.HOS.Services.Pctl
{
    enum ResultCode
    {
        ModuleId = 142,
        ErrorCodeShift = 9,

        Success = 0,

        Restricted = (100 << ErrorCodeShift) | ModuleId,
        FreeCommunicationDisabled = (101 << ErrorCodeShift) | ModuleId,
        SnsPostRestricted = (102 << ErrorCodeShift) | ModuleId,
        RestrictedByRating = (103 << ErrorCodeShift) | ModuleId,
        StereoVisionDenied = (104 << ErrorCodeShift) | ModuleId,
        NewsRestrictedByRating = (106 << ErrorCodeShift) | ModuleId,
        WrongPinCode = (120 << ErrorCodeShift) | ModuleId,
        InvalidPid = (131 << ErrorCodeShift) | ModuleId,
        PinCodeNotSet = (132 << ErrorCodeShift) | ModuleId,
        PermissionDenied = (133 << ErrorCodeShift) | ModuleId,
        StereoVisionRestrictionConfigurableDisabled = (181 << ErrorCodeShift) | ModuleId,
    }
}
