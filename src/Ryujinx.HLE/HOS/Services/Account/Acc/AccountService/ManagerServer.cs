using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using Ryujinx.Common.Network;
using Ryujinx.HLE.HOS.Kernel.Threading;
using Ryujinx.HLE.HOS.Services.Account.Acc.AsyncContext;
using Ryujinx.Online;
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Ryujinx.HLE.HOS.Services.Account.Acc.AccountService
{
    class ManagerServer
    {
        private readonly UserId _userId;

        private byte[] _cachedTokenData;
        private DateTime _cachedTokenExpiry;
        private string _cachedSourceToken = string.Empty;
        private string _cachedVersion;
        private ulong _cachedProgramId;

        // Locally signed fallback used only when OpenPak is disabled or unreachable.
        private static readonly RSA _fallbackRsa = RSA.Create(2048);

        public ManagerServer(UserId userId)
        {
            _userId = userId;
        }

        private string Uid => _userId.ToString();

        private bool IsBoundOpenPakProfile
        {
            get
            {
                if (!OnlineBootNetwork.Enabled || !OnlineAccount.IsLinked || OnlineAccount.OnlineBlocked)
                {
                    return false;
                }

                string uid = _userId.ToString();
                string bound = OnlineAccount.ProfileUserId;
                if (string.IsNullOrEmpty(bound) || string.Equals(uid, bound, StringComparison.OrdinalIgnoreCase))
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
        }

        private long NetworkServiceAccountIdFor(ServiceCtx context)
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                ExternalAccountRecord linked = ExternalNetworkClient.FindAccountByLinkedUid(Uid);
                ExternalAccountRecord external = linked != null && linked.Network == OnlineNetworkManager.ActiveNetwork
                    ? linked
                    : ExternalNetworkClient.ActiveForCurrentNetwork;
                return external != null && external.Pid != 0 ? (long)external.Pid : 0xcafe;
            }

            if (OnlineBootNetwork.Enabled && IsBoundOpenPakProfile)
            {
                ulong id = OnlineSession.NetworkServiceAccountId(Uid);
                if (id != 0)
                {
                    return (long)id;
                }

                foreach (OnlineAccount.Stored stored in OnlineAccount.All)
                {
                    if (string.Equals(stored.ProfileUserId, Uid, StringComparison.OrdinalIgnoreCase) && stored.Pid != 0)
                    {
                        return (long)stored.Pid;
                    }
                }
            }

            return 0xcafe;
        }

        private static string GenerateFallbackIdToken(string installedVersion, ulong programId, string gameToken = null)
        {
            RSAParameters parameters = _fallbackRsa.ExportParameters(true);
            RsaSecurityKey secKey = new(parameters);
            SigningCredentials credentials = new(secKey, SecurityAlgorithms.RsaSha256)
            {
                Key = { KeyId = "local-offline-key" },
            };

            byte[] rawUserId = new byte[0x10];
            RandomNumberGenerator.Fill(rawUserId);
            byte[] deviceId = new byte[0x10];
            RandomNumberGenerator.Fill(deviceId);
            byte[] deviceAccountId = new byte[0x10];
            RandomNumberGenerator.Fill(deviceAccountId);

            string deviceIdHex = Convert.ToHexString(deviceId).ToLowerInvariant();
            Dictionary<string, object> claims = new()
            {
                { "jku", "https://e0d67c509fb203858ebcb2fe3f88c2aa.baas.nintendo.com/1.0.0/certificates" },
                { "jti", Guid.NewGuid().ToString() },
                { "di", deviceIdHex },
                { "sn", "XAW10000000000" },
                { "bs:did", Convert.ToHexString(deviceAccountId).ToLowerInvariant() },
                { "nintendo", new Dictionary<string, object>
                    {
                        { "dt", "NX Prod 1" },
                        { "pc", "HAC" },
                        { "di", deviceIdHex },
                        { "sn", "XAW10000000000" },
                        { "ist", false },
                    }
                },
                { "hm", !string.IsNullOrEmpty(gameToken) },
            };

            if (!string.IsNullOrEmpty(gameToken))
            {
                claims["gt"] = gameToken;
            }

            if (programId == 0x0100A3D008C5C000 || programId == 0x0100559011740000)
            {
                claims["app_id"] = programId.ToString("X16");
            }

            if (!string.IsNullOrEmpty(installedVersion))
            {
                claims["tv"] = installedVersion;
            }

            SecurityTokenDescriptor descriptor = new()
            {
                Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, Convert.ToHexString(rawUserId).ToLowerInvariant())]),
                SigningCredentials = credentials,
                Audience = "ed9e2f05d286f7b8",
                Issuer = "https://e0d67c509fb203858ebcb2fe3f88c2aa.baas.nintendo.com",
                TokenType = "id_token",
                IssuedAt = DateTime.UtcNow,
                Expires = DateTime.UtcNow + TimeSpan.FromHours(3),
                Claims = claims,
                AdditionalHeaderClaims = new Dictionary<string, object>
                {
                    { "jku", "https://e0d67c509fb203858ebcb2fe3f88c2aa.baas.nintendo.com/1.0.0/certificates" },
                },
            };

            return new JsonWebTokenHandler().CreateToken(descriptor);
        }

        private void BindRunningApplication(ServiceCtx context)
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                return;
            }

            ulong programId = context.Device.Processes.ActiveApplication?.ProgramId ?? 0;
            if (programId != 0)
            {
                string version = context.Device.Processes.ActiveApplication?.DisplayVersion ?? string.Empty;
                OnlineSession.SetApplication(programId.ToString("x16"), version);
            }
        }

        public ResultCode CheckAvailability(ServiceCtx context)
        {
            return ResultCode.Success;
        }

        public ResultCode GetAccountId(ServiceCtx context)
        {
            context.ResponseData.Write(NetworkServiceAccountIdFor(context));
            return ResultCode.Success;
        }

        public ResultCode EnsureIdTokenCacheAsync(ServiceCtx context, out IAsyncContext asyncContext)
        {
            BindRunningApplication(context);
            ulong programId = context.Device.Processes.ActiveApplication?.ProgramId ?? 0;
            KEvent asyncEvent = new(context.Device.System.KernelContext);
            AsyncExecution asyncExecution = new(asyncEvent);
            asyncExecution.Initialize(30000, ct => EnsureIdTokenCacheAsyncImpl(programId, ct));
            asyncContext = new IAsyncContext(asyncExecution);
            return ResultCode.Success;
        }

        private async Task EnsureIdTokenCacheAsyncImpl(ulong programId, CancellationToken token)
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                ExternalNetworkClient.GetActiveIdToken(programId);
                await Task.CompletedTask;
                return;
            }

            if (!OnlineBootNetwork.Enabled || !IsBoundOpenPakProfile)
            {
                await Task.CompletedTask;
                return;
            }

            string uid = Uid;
            bool ok = await OnlineSession.EnsureAsync(uid);
            if (!ok)
            {
                Logger.Warning?.Print(LogClass.ServiceAcc, "[OpenJinx] account: sign-in did not complete; the title receives the offline answer");
            }
        }

        public ResultCode LoadIdTokenCache(ServiceCtx context)
        {
            ulong bufferPosition = context.Request.ReceiveBuff[0].Position;
            ulong bufferSize = context.Request.ReceiveBuff[0].Size;
            ulong programId = context.Device.Processes.ActiveApplication?.ProgramId ?? 0;
            string installedVersion = context.Device.Processes.ActiveApplication?.DisplayVersion ?? string.Empty;

            string uid = Uid;
            string token;
            bool fallback;

            if (OnlineNetworkManager.IsPando)
            {
                string gameToken = ExternalNetworkClient.IsActiveNetworkSignedIn
                    ? ExternalNetworkClient.GetActiveIdToken(programId)
                    : null;
                token = GenerateFallbackIdToken(installedVersion, programId, gameToken);
                fallback = false;
            }
            else if (!OnlineNetworkManager.IsOpenPak)
            {
                token = ExternalNetworkClient.IsActiveNetworkSignedIn ? ExternalNetworkClient.GetActiveIdToken(programId) ?? string.Empty : string.Empty;
                fallback = string.IsNullOrEmpty(token);
            }
            else
            {
                token = OnlineBootNetwork.Enabled && IsBoundOpenPakProfile ? OnlineSession.IdToken(uid) : string.Empty;
                fallback = string.IsNullOrEmpty(token) && (!OnlineBootNetwork.Enabled || !OnlineAccount.IsLinked || OnlineAccount.OnlineBlocked);
            }
            if (fallback)
            {
                token = GenerateFallbackIdToken(installedVersion, programId);
            }

            if (string.IsNullOrEmpty(token))
            {
                byte[] zeros = new byte[Math.Min(0x100UL, bufferSize)];
                if (zeros.Length > 0)
                {
                    context.Memory.Write(bufferPosition, zeros);
                }

                context.ResponseData.Write((uint)zeros.Length);
                return ResultCode.Success;
            }

            byte[] tokenData = Encoding.ASCII.GetBytes(token);
            if (tokenData.Length > 0 && bufferSize <= (ulong)tokenData.Length)
            {
                Logger.Warning?.Print(LogClass.ServiceAcc, $"[OpenJinx] id_token is {tokenData.Length} bytes, guest buffer is {bufferSize}");
                return ResultCode.InvalidIdTokenCacheBufferSize;
            }

            byte[] output = new byte[bufferSize];
            tokenData.CopyTo(output, 0);
            if (bufferPosition != 0 && bufferSize > 0)
            {
                context.Memory.Write(bufferPosition, output);
            }

            context.ResponseData.Write((uint)tokenData.Length);
            return ResultCode.Success;
        }

        public byte[] GetIdToken(ServiceCtx context)
        {
            ulong programId = context.Device.Processes.ActiveApplication?.ProgramId ?? 0;
            string installedVersion = context.Device.Processes.ActiveApplication?.DisplayVersion ?? string.Empty;
            return GetIdTokenData(installedVersion, programId);
        }

        private byte[] GetIdTokenData(string installedVersion, ulong programId)
        {
            string uid = Uid;
            if (OnlineNetworkManager.IsPando)
            {
                string gameToken = ExternalNetworkClient.IsActiveNetworkSignedIn
                    ? ExternalNetworkClient.GetActiveIdToken(programId)
                    : null;
                string key = gameToken ?? string.Empty;
                if (_cachedTokenData == null || _cachedSourceToken != key ||
                    installedVersion != _cachedVersion || programId != _cachedProgramId ||
                    DateTime.UtcNow > _cachedTokenExpiry)
                {
                    _cachedSourceToken = key;
                    _cachedVersion = installedVersion;
                    _cachedProgramId = programId;
                    _cachedTokenExpiry = DateTime.UtcNow + TimeSpan.FromMinutes(10);
                    _cachedTokenData = Encoding.ASCII.GetBytes(GenerateFallbackIdToken(installedVersion, programId, gameToken));
                }

                return _cachedTokenData;
            }

            string sourceToken = !OnlineNetworkManager.IsOpenPak
                ? (ExternalNetworkClient.IsActiveNetworkSignedIn ? ExternalNetworkClient.GetActiveIdToken(programId) ?? string.Empty : string.Empty)
                : (OnlineBootNetwork.Enabled && IsBoundOpenPakProfile ? OnlineSession.IdToken(uid) : string.Empty);
            if (!string.IsNullOrEmpty(sourceToken))
            {
                if (_cachedTokenData == null || _cachedSourceToken != sourceToken ||
                    installedVersion != _cachedVersion || programId != _cachedProgramId)
                {
                    _cachedSourceToken = sourceToken;
                    _cachedVersion = installedVersion;
                    _cachedProgramId = programId;
                    _cachedTokenData = Encoding.ASCII.GetBytes(sourceToken);
                }

                return _cachedTokenData;
            }

            if (_cachedTokenData == null || DateTime.UtcNow > _cachedTokenExpiry ||
                installedVersion != _cachedVersion || programId != _cachedProgramId)
            {
                _cachedTokenExpiry = DateTime.UtcNow + TimeSpan.FromHours(3);
                _cachedVersion = installedVersion;
                _cachedProgramId = programId;
                _cachedSourceToken = string.Empty;
                _cachedTokenData = Encoding.ASCII.GetBytes(GenerateFallbackIdToken(installedVersion, programId));
            }

            return _cachedTokenData;
        }

        public ResultCode CreateAuthorizationRequest(ServiceCtx context, out IAuthorizationRequest authorizationRequest)
        {
            (ulong parametersPosition, ulong parametersSize) = context.Request.GetBufferType0x21();
            byte[] parameters = new byte[parametersSize];
            context.Memory.Read(parametersPosition, parameters);
            authorizationRequest = new IAuthorizationRequest(this, parameters, parametersPosition);
            return ResultCode.Success;
        }

        public ResultCode GetNintendoAccountUserResourceCacheForApplication(ServiceCtx context)
        {
            ResultCode result = CachedAccountInfo.PrepareResponse(context.Request, context.Response,
                context.OutputPointerBufferAddress, context.OutputPointerBufferSize);
            if (result != ResultCode.Success)
            {
                Logger.Warning?.Print(LogClass.ServiceAcc, "[OpenJinx account cache] Invalid output buffers.");
                return result;
            }

            string uid = Uid;
            string country = OnlineBootNetwork.Enabled && IsBoundOpenPakProfile ? OnlineSession.Country(uid) : string.Empty;
            string birthday = OnlineBootNetwork.Enabled && IsBoundOpenPakProfile ? OnlineSession.Birthday(uid) : string.Empty;
            context.Memory.Write(context.OutputPointerBufferAddress, CachedAccountInfo.Create(country, birthday));
            if (context.Request.ReceiveBuff.Count > 0)
            {
                var resource = context.Request.ReceiveBuff[0];
                context.Memory.Fill(resource.Position, resource.Size, 0);
            }

            context.ResponseData.Write(NetworkServiceAccountIdFor(context));
            Logger.Info?.Print(LogClass.ServiceAcc,
                $"[OpenJinx account cache] Returned 0x68-byte user base; country {(country.Length == 2 ? "set" : "empty")}.");
            return ResultCode.Success;
        }

        public ResultCode StoreOpenContext(ServiceCtx context)
        {
            context.Device.System.AccountManager.StoreOpenedUsers();
            return ResultCode.Success;
        }

        public ResultCode LoadNetworkServiceLicenseKindAsync(ServiceCtx context, out IAsyncNetworkServiceLicenseKindContext asyncContext)
        {
            KEvent asyncEvent = new(context.Device.System.KernelContext);
            AsyncExecution asyncExecution = new(asyncEvent);
            asyncExecution.Initialize(1000, _ => Task.CompletedTask);
            asyncContext = new IAsyncNetworkServiceLicenseKindContext(asyncExecution, NetworkServiceLicenseKind.Subscribed);
            return ResultCode.Success;
        }
    }
}
