using Ryujinx.Common.Configuration;
using Ryujinx.HLE.HOS.Kernel.Threading;
using Ryujinx.HLE.HOS.Services.Account.Acc.AsyncContext;
using Ryujinx.Online;
using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Ryujinx.HLE.HOS.Services.Account.Acc.AccountService
{
    class IManagerForSystemService : IpcService
    {
        private readonly ManagerServer _managerServer;
        private readonly UserId _userId;

        public IManagerForSystemService(UserId userId)
        {
            _managerServer = new ManagerServer(userId);
            _userId = userId;
        }

        [CommandCmif(0)]
        // CheckAvailability()
        public ResultCode CheckAvailability(ServiceCtx context)
        {
            // A local user has no network service account (no OpenPak account linked): 2124-0200
            // makes the HOME Menu show it as a local user ("Link Nintendo Account", "Delete User").
            if (Ryujinx.HLE.HOS.HomeMenuStatus.Running && !IsOpenPakUser())
            {
                return (ResultCode)((200 << 9) | 124);
            }

            return _managerServer.CheckAvailability(context);
        }

        [CommandCmif(1)]
        // GetAccountId() -> nn::account::NetworkServiceAccountId
        public ResultCode GetAccountId(ServiceCtx context)
        {
            return _managerServer.GetAccountId(context);
        }

        [CommandCmif(2)]
        // EnsureIdTokenCacheAsync() -> object<nn::account::detail::IAsyncContext>
        public ResultCode EnsureIdTokenCacheAsync(ServiceCtx context)
        {
            ResultCode resultCode = _managerServer.EnsureIdTokenCacheAsync(context, out IAsyncContext asyncContext);

            if (resultCode == ResultCode.Success)
            {
                MakeObject(context, asyncContext);
            }

            return resultCode;
        }

        [CommandCmif(3)]
        // LoadIdTokenCacheDeprecated() -> (u32 id_token_cache_size, buffer<bytes, 6>)
        public ResultCode LoadIdTokenCacheDeprecated(ServiceCtx context)
        {
            return _managerServer.LoadIdTokenCache(context);
        }

        [CommandCmif(4)] // 19.0.0+
        // LoadIdTokenCache() -> (u32 id_token_cache_size, buffer<bytes, 6>)
        public ResultCode LoadIdTokenCache(ServiceCtx context)
        {
            return _managerServer.LoadIdTokenCache(context);
        }
        [CommandCmif(136)] // 19.0.0+
        // GetNintendoAccountUserResourceCache() -> (u64 id, buffer<0x800, type 6>)
        public ResultCode GetNintendoAccountUserResourceCache(ServiceCtx context)
        {
            if (!IsOpenPakUser())
            {
                return ResultCode.NetworkServiceAccountUnavailable;
            }

            if (context.Request.ReceiveBuff.Count == 0 || context.Request.ReceiveBuff[0].Size < 0x800 ||
                context.OutputPointerBufferAddress == 0 || context.OutputPointerBufferSize < NasUserBaseSize)
            {
                return ResultCode.InvalidBufferSize;
            }

            context.Memory.Write(context.Request.ReceiveBuff[0].Position, new byte[0x800]);

            string uid = _userId.ToString();
            bool isOpenPak = Ryujinx.Common.Network.OnlineNetworkManager.IsOpenPak;
            OnlineAccount.Stored openPakAcc = isOpenPak
                ? OnlineAccount.All.FirstOrDefault(a => string.Equals(a.ProfileUserId, uid, StringComparison.OrdinalIgnoreCase))
                : null;
            var extAcc = isOpenPak
                ? null
                : (Ryujinx.Common.Network.ExternalNetworkClient.FindAccountByLinkedUid(uid) is { } linkedExt &&
                   linkedExt.Network == Ryujinx.Common.Network.OnlineNetworkManager.ActiveNetwork
                    ? linkedExt
                    : Ryujinx.Common.Network.ExternalNetworkClient.GetActiveAccount(Ryujinx.Common.Network.OnlineNetworkManager.ActiveNetwork));

            string nickname = isOpenPak ? OnlineSession.Nickname(uid) : extAcc?.Username;
            if (string.IsNullOrEmpty(nickname))
            {
                nickname = isOpenPak ? (openPakAcc?.Username ?? OnlineAccount.Username) : extAcc?.Username ?? string.Empty;
            }

            string screenName = isOpenPak ? (openPakAcc?.Username ?? OnlineWebAccount.DisplayName) : extAcc?.Username;
            if (string.IsNullOrEmpty(screenName))
            {
                screenName = nickname;
            }

            string email = isOpenPak ? OnlineWebAccount.Email : string.Empty;
            string birthday = isOpenPak ? OnlineSession.Birthday(uid) : string.Empty;
            if (!IsUsableBirthday(birthday))
            {
                birthday = "2000-01-01";
            }

            string country = OnlineCountry.Normalize(isOpenPak ? OnlineSession.Country(uid) : "US");

            byte[] user = new byte[NasUserBaseSize];
            WriteField(user, 0x1, 0x80, screenName);
            WriteField(user, 0x81, 0x100, email);
            WriteField(user, 0x1a1, 0x40, nickname);
            WriteField(user, 0x1e1, 0x10, birthday);
            WriteField(user, 0x204, 4, country);
            user[0x251] = user[0x252] = user[0x253] = 0b010;

            ulong baseAddress = context.OutputPointerBufferAddress;

            context.Memory.Write(baseAddress, user);
            context.Response.PtrBuff.Clear();
            context.Response.PtrBuff.Add(new Ryujinx.HLE.HOS.Ipc.IpcPtrBuffDesc(baseAddress, 0, NasUserBaseSize));

            ulong accountId = isOpenPak ? OnlineSession.NintendoAccountId(uid) : (extAcc?.Pid ?? 0);
            if (accountId == 0)
            {
                accountId = isOpenPak ? (openPakAcc?.Pid ?? OnlineAccount.Pid) : (extAcc?.Pid ?? 0);
            }

            context.ResponseData.Write(accountId);
            return ResultCode.Success;
        }

        private const int NasUserBaseSize = 0x270;

        private static bool IsUsableBirthday(string birthday)
        {
            if (birthday == null || birthday.Length != 10 || birthday[4] != '-' || birthday[7] != '-')
            {
                return false;
            }

            for (int index = 0; index < birthday.Length; index++)
            {
                if (index != 4 && index != 7 && (birthday[index] < '0' || birthday[index] > '9'))
                {
                    return false;
                }
            }

            return true;
        }

        private static void WriteField(byte[] destination, int offset, int size, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(value);
            Array.Copy(bytes, 0, destination, offset, Math.Min(bytes.Length, size - 1));
        }

        [CommandCmif(110)]
        // GetServiceEntryRequirementCacheForLogin()
        public ResultCode GetServiceEntryRequirementCacheForLogin(ServiceCtx context)
        {
            context.ResponseData.Write(new byte[0x40]);
            return ResultCode.Success;
        }

        [CommandCmif(111)]
        // InvalidateServiceEntryRequirementCache()
        public ResultCode InvalidateServiceEntryRequirementCache(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        [CommandCmif(113)]
        // GetServiceEntryRequirementCacheForOnlinePlay() -> u32
        public ResultCode GetServiceEntryRequirementCacheForOnlinePlay(ServiceCtx context)
        {
            if (context.RequestData.BaseStream.Length >= 8)
            {
                context.RequestData.ReadUInt64();
            }

            context.ResponseData.Write(0u);
            return ResultCode.Success;
        }

        [CommandCmif(400)]
        // IsServiceEntryRequirementCacheRefreshRequiredForOnlinePlay() -> bool
        public ResultCode IsServiceEntryRequirementCacheRefreshRequiredForOnlinePlay(ServiceCtx context)
        {
            if (context.RequestData.BaseStream.Length >= 8)
            {
                context.RequestData.ReadUInt64();
            }

            context.ResponseData.Write(false);
            return ResultCode.Success;
        }

        [CommandCmif(401)]
        // RefreshServiceEntryRequirementCacheForOnlinePlayAsync() -> object<nn::account::detail::IAsyncContext>
        public ResultCode RefreshServiceEntryRequirementCacheForOnlinePlayAsync(ServiceCtx context)
        {
            if (context.RequestData.BaseStream.Length >= 8)
            {
                context.RequestData.ReadUInt64();
            }

            MakeObject(context, CreateCompletedAsync(context));
            return ResultCode.Success;
        }

        [CommandCmif(140)]
        // GetNetworkServiceLicenseCache()
        public ResultCode GetNetworkServiceLicenseCache(ServiceCtx context)
        {
            context.ResponseData.Write(new byte[0x40]);
            return ResultCode.Success;
        }

        [CommandCmif(141)]
        // RefreshNetworkServiceLicenseCacheAsync() -> object<nn::account::detail::IAsyncContext>
        public ResultCode RefreshNetworkServiceLicenseCacheAsync(ServiceCtx context)
        {
            if (!IsOpenPakUser())
            {
                return ResultCode.NetworkServiceAccountUnavailable;
            }

            MakeObject(context, CreateCompletedAsync(context));
            return ResultCode.Success;
        }

        [CommandCmif(142)]
        // RefreshNetworkServiceLicenseCacheAsyncIfSecondsElapsed(u32 seconds) -> (bool, object<nn::account::detail::IAsyncContext>)
        public ResultCode RefreshNetworkServiceLicenseCacheAsyncIfSecondsElapsed(ServiceCtx context)
        {
            context.RequestData.ReadUInt32();

            if (!IsOpenPakUser())
            {
                return ResultCode.NetworkServiceAccountUnavailable;
            }

            context.ResponseData.Write(true);
            MakeObject(context, CreateCompletedAsync(context));
            return ResultCode.Success;
        }

        [CommandCmif(143)]
        // GetNetworkServiceLicenseCacheEx() -> (u32, u32, u64)
        public ResultCode GetNetworkServiceLicenseCacheEx(ServiceCtx context)
        {
            if (!IsOpenPakUser())
            {
                return ResultCode.NetworkServiceAccountUnavailable;
            }

            context.ResponseData.Write(1u);
            context.ResponseData.Write(0u);
            context.ResponseData.Write(0UL);
            return ResultCode.Success;
        }

        private static IAsyncContext CreateCompletedAsync(ServiceCtx context)
        {
            KEvent asyncEvent = new(context.Device.System.KernelContext);
            AsyncExecution asyncExecution = new(asyncEvent);
            asyncExecution.Initialize(1000, _ => Task.CompletedTask);
            return new IAsyncContext(asyncExecution);
        }

        private bool IsOpenPakUser()
        {
            string uid = _userId.ToString();
            if (string.IsNullOrEmpty(uid))
            {
                return false;
            }

            if (!Ryujinx.Common.Network.OnlineNetworkManager.IsOpenPak)
            {
                Ryujinx.Common.Network.OnlineNetworkKind active = Ryujinx.Common.Network.OnlineNetworkManager.ActiveNetwork;
                foreach (var acc in Ryujinx.Common.Network.ExternalNetworkClient.GetAccountsFor(active))
                {
                    if (string.Equals(acc.LinkedUid, uid, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }

            if (OnlineAccount.OnlineBlocked)
            {
                return false;
            }

            if (OnlineAccount.IsLinked &&
                string.Equals(uid, OnlineAccount.ProfileUserId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (OnlineAccount.Stored stored in OnlineAccount.All)
            {
                if (string.Equals(stored.ProfileUserId, uid, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        [CommandCmif(200)]
        // IsRegistered() -> bool
        public ResultCode IsRegistered(ServiceCtx context)
        {
            context.ResponseData.Write(IsOpenPakUser());

            return ResultCode.Success;
        }

        [CommandCmif(201)]
        // RegisterAsync() -> object<nn::account::detail::IAsyncContext>
        public ResultCode RegisterAsync(ServiceCtx context)
        {
            // [OpenPak, HOME Menu work] A user just made (the initial setup, "Add User") is put on
            // the network service: nothing to do here, done at once (a user becomes an OpenPak one
            // by signing in to its account).
            Ryujinx.HLE.HOS.Kernel.Threading.KEvent asyncEvent = new(context.Device.System.KernelContext);
            AsyncContext.AsyncExecution asyncExecution = new(asyncEvent);

            asyncExecution.Initialize(1000, _ => System.Threading.Tasks.Task.CompletedTask);

            MakeObject(context, new IAsyncContext(asyncExecution));

            return ResultCode.Success;
        }

        [CommandCmif(251)]
        // CreateProcedureToLinkWithNintendoAccount() -> object<nn::account::nas::IOAuthProcedureForNintendoAccountLinkage>
        public ResultCode CreateProcedureToLinkWithNintendoAccount(ServiceCtx context)
        {
            MakeObject(context, new IOAuthProcedureForNintendoAccountLinkage(_userId));

            return ResultCode.Success;
        }

        [CommandCmif(250)]
        // IsLinkedWithNintendoAccount() -> bool
        public ResultCode IsLinkedWithNintendoAccount(ServiceCtx context)
        {
            // Only the user of the OpenPak account the emulator is signed in with is linked; the
            // others are local users.
            context.ResponseData.Write(IsOpenPakUser());

            return ResultCode.Success;
        }
    }
}
