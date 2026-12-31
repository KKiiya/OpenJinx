using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using Ryujinx.HLE.HOS.Kernel.Threading;
using Ryujinx.HLE.HOS.Services.Account.Acc.AsyncContext;
using System;
using System.Text;
using System.Threading.Tasks;
using Ryujinx.Online;

namespace Ryujinx.HLE.HOS.Services.Account.Acc.AccountService
{
    /// <summary>
    /// [OpenPak, HOME Menu work] "Link a Nintendo Account" for a user of the console (the initial
    /// setup after "Add User", the user's settings): the account linked is the OpenPak account,
    /// signed in to in the browser of the computer as for the user import. The user is then the
    /// one bound to that account.
    /// </summary>
    class IOAuthProcedureForNintendoAccountLinkage : IpcService
    {
        private static string RequestUrl => Ryujinx.Common.Network.OnlineNetworkManager.ActiveNetwork switch
        {
            Ryujinx.Common.Network.OnlineNetworkKind.Rustendo => "https://rustendo.network",
            Ryujinx.Common.Network.OnlineNetworkKind.Pando => "https://pandoproject.net",
            Ryujinx.Common.Network.OnlineNetworkKind.LinkSol => "https://linksol.doughston.dev",
            _ => "https://openpak.org/login",
        };
        private const string CallbackUri = "nintendo://openpak.link/callback";

        // 2124-0291: the account signed in already has another user on this console.
        private const int AlreadyLinkedDescription = 291;

        private readonly UserId _userId;

        public IOAuthProcedureForNintendoAccountLinkage(UserId userId)
        {
            _userId = userId;
        }

        private static IAsyncContext Async(ServiceCtx context, Func<Task<ResultCode>> work)
        {
            KEvent asyncEvent = new(context.Device.System.KernelContext);
            AsyncExecution execution = new(asyncEvent);

            execution.Initialize(10 * 60 * 1000, async _ => execution.Result = await work());

            return new IAsyncContext(execution);
        }

        [CommandCmif(0)]
        // PrepareAsync() -> object<nn::account::detail::IAsyncContext>
        public ResultCode PrepareAsync(ServiceCtx context)
        {
            MakeObject(context, Async(context, () => Task.FromResult(ResultCode.Success)));

            return ResultCode.Success;
        }

        [CommandCmif(1)]
        // GetRequest() -> (buffer<nn::account::RequestUrl, 0x1a>, buffer<nn::account::CallbackUri, 0x1a>)
        public ResultCode GetRequest(ServiceCtx context)
        {
            WriteText(context, 0, RequestUrl);
            WriteText(context, 1, CallbackUri);

            return ResultCode.Success;
        }

        [CommandCmif(100)]
        // GetRequestWithTheme(i32) -> (buffer<nn::account::RequestUrl, 0x1a>, buffer<nn::account::CallbackUri, 0x1a>)
        public ResultCode GetRequestWithTheme(ServiceCtx context)
        {
            return GetRequest(context);
        }

        private static void WriteText(ServiceCtx context, int index, string text)
        {
            if (context.Request.RecvListBuff.Count <= index)
            {
                return;
            }

            byte[] bytes = new byte[Math.Min(0x1000, (int)Math.Max(context.Request.RecvListBuff[index].Size, (ulong)text.Length + 1))];

            Encoding.ASCII.GetBytes(text).AsSpan(0, Math.Min(text.Length, bytes.Length - 1)).CopyTo(bytes);
            context.Memory.Write(context.Request.RecvListBuff[index].Position, bytes);
            context.Response.PtrBuff[index] = context.Response.PtrBuff[index].WithSize((ulong)bytes.Length);
        }

        [CommandCmif(2)]
        // ApplyResponse(buffer<bytes, 9>)
        public ResultCode ApplyResponse(ServiceCtx context)
        {
            return Link(context.Device.System.AccountManager).GetAwaiter().GetResult();
        }

        [CommandCmif(3)]
        // ApplyResponseAsync(buffer<bytes, 9>) -> object<nn::account::detail::IAsyncContext>
        public ResultCode ApplyResponseAsync(ServiceCtx context)
        {
            AccountManager accounts = context.Device.System.AccountManager;

            MakeObject(context, Async(context, () => Link(accounts)));

            return ResultCode.Success;
        }

        // The OpenPak sign-in, then the user bound to the account.
        private async Task<ResultCode> Link(AccountManager accounts)
        {
            string userId = _userId.ToString();
            string previousLinkedUid = OnlineAccount.ProfileUserId;
            bool activeBoundElsewhere = !string.IsNullOrEmpty(previousLinkedUid) &&
                !string.Equals(previousLinkedUid, userId, StringComparison.OrdinalIgnoreCase);

            if (!OnlineWebAccount.HasAccount || activeBoundElsewhere)
            {
                if (OnlineAccountLink.SignIn == null)
                {
                    return ResultCode.InternetRequestDenied;
                }

                (bool ok, string error) = await OnlineAccountLink.SignIn();
                Logger.Info?.Print(LogClass.ServiceAcc, $"[acc] link: OpenPak sign-in {(ok ? "done" : "failed: " + error)}");
                if (!ok || !OnlineWebAccount.HasAccount)
                {
                    RollbackUnlinked(previousLinkedUid);
                    return ResultCode.InternetRequestDenied;
                }
            }

            foreach (UserProfile profile in accounts.GetAllUsers())
            {
                if (profile.UserId != _userId && string.Equals(profile.UserId.ToString(), OnlineAccount.ProfileUserId, StringComparison.OrdinalIgnoreCase))
                {
                    RollbackUnlinked(previousLinkedUid);
                    return (ResultCode)((AlreadyLinkedDescription << 9) | 124);
                }
            }

            string linkError = await OnlineWebAccount.LinkCurrentUserAsync(userId);
            if (!string.IsNullOrEmpty(linkError))
            {
                RollbackUnlinked(previousLinkedUid);
                Logger.Warning?.Print(LogClass.ServiceAcc, $"[acc] link: OpenPak federation failed: {linkError}");
                return ResultCode.InternetRequestDenied;
            }

            OnlineAccount.SetProfileUserId(userId);
            OnlineAccountLink.SignedIn = true;
            Logger.Info?.Print(LogClass.ServiceAcc, "[acc] link: user linked to the OpenPak account");
            return ResultCode.Success;
        }

        private static void RollbackUnlinked(string previousLinkedUid)
        {
            if (!string.IsNullOrEmpty(previousLinkedUid) &&
                !string.Equals(OnlineAccount.ProfileUserId, previousLinkedUid, StringComparison.OrdinalIgnoreCase))
            {
                OnlineAccount.RollbackSignIn(previousLinkedUid);
            }
        }

        [CommandCmif(10)]
        // Suspend() -> nn::account::detail::Uuid
        public ResultCode Suspend(ServiceCtx context)
        {
            context.ResponseData.Write(new byte[0x10]);

            return ResultCode.Success;
        }

        [CommandCmif(101)]
        // IsNetworkServiceAccountReplaced() -> bool
        public ResultCode IsNetworkServiceAccountReplaced(ServiceCtx context)
        {
            context.ResponseData.Write(false);

            return ResultCode.Success;
        }
    }
}
