using Ryujinx.Common.Configuration;
using Ryujinx.Common;
using Ryujinx.Common.Logging;
using Ryujinx.Online;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Ryujinx.Ava.Common.Locale;

namespace Ryujinx.Ava.Common
{
    /// <summary>
    /// OpenPak account, social and invitation facade for the emulator UI.
    /// Account sign-in uses the OpenPak website API; friends and presence use Nintendo BAAS
    /// through the OpenPak console session.
    /// </summary>
    public static class OnlineApi
    {
        public const string ReleaseChannel = "v1";

        public sealed class Friend
        {
            public ulong Pid;
            public string Username = "";
            public string Name = "";
            public string FriendCode = "";
            public string ImageBase64 = "";
            public bool Favorite;
            public int OnlineStatus;
            public string AppId = "";
            public string AppDetail = "";
            public string Game = "";
            public bool IsOnline => OnlineStatus != 0;
        }

        public sealed class HistoryItem
        {
            public string TitleId = "";
            public string Name = "";
            public string IconBase64 = "";
            public long Seconds;
            public string LastPlayed = "";
        }

        public sealed class BetaConfig
        {
            public bool OnlineEnabled;
            public string MinAppVersion = "0.0.0";
            public string MessageEn = "";
            public string MessageFr = "";
            public string ForceUpdateUrl = "";
        }

        public sealed class GameInvitation
        {
            public string Id = "";
            public ulong SenderPid;
            public string SenderName = "";
            public ulong TitleId;
            public byte[] UserData = [];
            public long ExpiresAt;
            public bool IsExpired => ExpiresAt != 0 && ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        public sealed class OnlinePlayer
        {
            public ulong Pid;
            public string Name = "";
            public bool Known;
            public string AvatarUrl = "";
            public string FriendCode = "";
            public bool Host;
            public bool IsMe;
            public string TitleId = "";
            public DateTime SeenAt = DateTime.MinValue;
        }

        public sealed class OnlineLobby
        {
            public bool InLobby;
            public string TitleId = "";
            public string Type = "";
            public string State = "";
            public string StateCode = "";
            public ulong Id;
            public int Count;
            public int Max;
            public List<OnlinePlayer> Players = [];
        }

        public enum OnlineRefusalState
        {
            NotBlocked,
            Blocked,
            Unreachable,
        }

        public static event Action SessionRevoked;
        public static bool LastSocialReachable { get; private set; } = true;

        public static string BaseUrl() => OnlineNetworkProfile.Site().TrimEnd('/');
        public static string SiteUrl() => OnlineNetworkProfile.Site().TrimEnd('/');

        public static void AddAppHeader(HttpClient http)
        {
            if (http != null)
            {
                http.DefaultRequestHeaders.TryAddWithoutValidation("X-OpenPak-Client", OnlineConfig.ClientHeader());
            }
        }

        private static string Uid()
        {
            string uid = OnlineAccount.ProfileUserId;
            if (string.IsNullOrEmpty(uid) && !OnlineWebAccount.HasAccount)
            {
                uid = OnlineConfig.ProfileId();
            }

            return uid ?? string.Empty;
        }

        private static async Task<bool> EnsureSessionAsync()
        {
            if (!OnlineBootNetwork.Enabled || !OnlineWebAccount.HasAccount)
            {
                return false;
            }

            string uid = Uid();
            if (string.IsNullOrEmpty(uid))
            {
                return false;
            }

            return await Task.Run(() => OnlineSession.Ensure(uid));
        }

        public static async Task<(bool ok, string error)> SignInAsync(string email, string password)
        {
            email = (email ?? string.Empty).Trim();
            if (email.Length == 0 || string.IsNullOrEmpty(password))
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogEmptyFieldsError]);
            }

            OnlineAccountStatus status = await Task.Run(() => OnlineWebAccount.SignIn(email, password));
            if (status != OnlineAccountStatus.Ok)
            {
                return (false, DescribeStatus(status));
            }

            await Task.Run(() =>
            {
                OnlineWebAccount.Me(out _);
                return 0;
            });
            return (true, string.Empty);
        }

        public static async Task<(bool ok, string error)> RegisterAsync(string email, string password, string displayName, string country = "", string birthday = "")
        {
            email = (email ?? string.Empty).Trim();
            displayName = (displayName ?? string.Empty).Trim();
            if (email.Length == 0 || string.IsNullOrEmpty(password) || displayName.Length == 0)
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogEmptyFieldsError]);
            }

            OnlineAccountStatus status = await Task.Run(() => OnlineWebAccount.Register(email, password, displayName, country, birthday));
            if (status != OnlineAccountStatus.Ok)
            {
                return (false, DescribeStatus(status));
            }

            return (true, "Check your email to verify the account, then sign in.");
        }

        public static async Task<(bool ok, string error)> LinkProfileAsync(string uid)
        {
            if (string.IsNullOrEmpty(uid))
            {
                uid = Uid();
            }

            if (string.IsNullOrEmpty(uid))
            {
                return (false, "no firmware user is open");
            }

            if (OnlineAccount.BelongsToOtherAccount(uid))
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ProfileAlreadyLinked]);
            }

            string error = await OnlineWebAccount.LinkCurrentUserAsync(uid);
            if (!string.IsNullOrEmpty(error))
            {
                return (false, error);
            }

            OnlineAccount.SetProfileUserId(uid);
            bool ok = await Task.Run(() => OnlineSession.Ensure(uid));
            if (ok)
            {
                OnlineAccount.RefreshActiveMetadata();
            }

            return ok ? (true, string.Empty) : (false, "could not sign in to the console server");
        }

        public static async Task<(bool ok, string error)> SignInAndLinkAsync(string email, string password, string uid = null)
        {
            (bool ok, string error) = await SignInAsync(email, password);
            if (!ok)
            {
                return (false, error);
            }

            if (!OnlineWebAccount.EmailVerified)
            {
                return (false, "Your OpenPak account email is not verified yet. Check your inbox, then sign in again.");
            }

            return await LinkProfileAsync(uid ?? Uid());
        }

        private static string DescribeStatus(OnlineAccountStatus status) => status switch
        {
            OnlineAccountStatus.InvalidCredentials => LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogInvalidCredentialsError],
            OnlineAccountStatus.TwoFactorRequired => "This account requires two-step verification; sign in on openpak.org first.",
            OnlineAccountStatus.RateLimited => "Too many attempts. Wait a moment and try again.",
            OnlineAccountStatus.Suspended => "This OpenPak account is suspended.",
            OnlineAccountStatus.RegistrationsClosed => "Registrations are closed on this OpenPak instance.",
            OnlineAccountStatus.Offline => LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OnlineServersUnreachable],
            OnlineAccountStatus.SignedOut => LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogInvalidCredentialsError],
            _ => LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogInvalidCredentialsError],
        };

        public static async Task<(OnlineRefusalState state, string reason)> GetOnlineRefusalAsync()
        {
            if (!OnlineBootNetwork.Enabled || !OnlineWebAccount.HasAccount)
            {
                return (OnlineRefusalState.Unreachable, string.Empty);
            }

            OnlineAccountStatus status = OnlineAccountStatus.Ok;
            OnlineWebProfile profile = await Task.Run(() =>
            {
                OnlineWebProfile me = OnlineWebAccount.Me(out OnlineAccountStatus s);
                status = s;
                return me;
            });

            if (status == OnlineAccountStatus.Offline)
            {
                return (OnlineRefusalState.Unreachable, string.Empty);
            }

            if (status == OnlineAccountStatus.SignedOut)
            {
                return (OnlineRefusalState.Blocked, "unlinked");
            }

            if (profile != null && !profile.EmailVerified)
            {
                return (OnlineRefusalState.Blocked, "unverified");
            }

            return (OnlineRefusalState.NotBlocked, string.Empty);
        }

        public static async Task<string> GetOnlineRefusalReasonAsync()
        {
            (OnlineRefusalState state, string reason) = await GetOnlineRefusalAsync();
            return state == OnlineRefusalState.Blocked ? reason : null;
        }

        public static async Task<(bool ok, string message)> SendReportAsync(string errorCode, string comment, bool attachLog = true)
        {
            await Task.CompletedTask;
            return (false, "Reporting is not available with OpenPak.");
        }

        public static async Task<(string name, byte[] image)> GetProfileSyncAsync()
        {
            if (!OnlineWebAccount.HasAccount)
            {
                return (null, null);
            }

            string name = null;
            byte[] image = null;
            try
            {
                string uid = Uid();
                if (string.IsNullOrEmpty(uid))
                {
                    return (null, null);
                }

                await Task.Run(() =>
                {
                    if (OnlineBootNetwork.Enabled)
                    {
                        OnlineSession.Ensure(uid);
                        name = OnlineSession.Nickname(uid);
                        image = FetchImageUrl(OnlineSession.ThumbnailUrl(uid));
                    }

                    if (string.IsNullOrEmpty(name) &&
                        string.Equals(OnlineWebAccount.LinkedUid, uid, StringComparison.OrdinalIgnoreCase))
                    {
                        OnlineWebProfile me = OnlineWebAccount.Me(out _);
                        name = me?.DisplayName;
                    }
                });

                if (string.IsNullOrEmpty(name) &&
                    string.Equals(OnlineWebAccount.LinkedUid, uid, StringComparison.OrdinalIgnoreCase))
                {
                    name = OnlineWebAccount.DisplayName;
                }

                MirrorLocalProfile(uid, name, image);
            }
            catch
            {
            }

            return (name, image);
        }

        private static void MirrorLocalProfile(string targetUid, string name, byte[] image)
        {
            try
            {
                var am = RyujinxApp.MainWindow?.AccountManager;

                if (am == null || string.IsNullOrEmpty(targetUid) ||
                    !string.Equals(OnlineAccount.ProfileUserId, targetUid, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                foreach (var profile in am.GetAllUsers())
                {
                    if (!string.Equals(profile.UserId.ToString(), targetUid, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (image is { Length: > 0 } && (profile.Image == null || !profile.Image.AsSpan().SequenceEqual(image)))
                    {
                        am.SetUserImage(profile.UserId, image);
                    }

                    if (!string.IsNullOrEmpty(name) && profile.Name != name)
                    {
                        am.SetUserName(profile.UserId, name);
                    }

                    break;
                }
            }
            catch
            {
            }
        }

        public static async Task<(BetaConfig cfg, bool reachable)> GetBetaConfigAsync()
        {
            await Task.CompletedTask;
            OnlineBootResult boot = OnlineBoot.Last;
            return (new BetaConfig
            {
                OnlineEnabled = boot.Enabled,
                MinAppVersion = "0.0.0",
                MessageEn = boot.Error ?? string.Empty,
                MessageFr = boot.Error ?? string.Empty,
                ForceUpdateUrl = SiteUrl() + "/downloads",
            }, boot.Enabled);
        }

        public static async Task TouchSessionAsync()
        {
            if (OnlineAccount.IsLinked)
            {
                await EnsureSessionAsync();
            }
        }

        public static async Task<List<HistoryItem>> SyncHistoryAsync(List<HistoryItem> local)
        {
            List<HistoryItem> result = local?.Where(h => h != null).Select(CloneHistory).ToList() ?? [];
            try
            {
                if (!await EnsureSessionAsync())
                {
                    return result;
                }

                await Task.Run(() =>
                {
                    OnlineBaas.SyncUserSetting();
                    MergePlayLog(result, OnlineBaas.OwnUserSetting?.PlayLog);
                });
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] history sync failed: {ex.Message}");
            }

            return result.Where(h => !OnlineGames.IsSystemProgram(h.TitleId)).OrderByDescending(h => ParseHistoryTime(h.LastPlayed)).ToList();
        }

        private static HistoryItem CloneHistory(HistoryItem item) => new()
        {
            TitleId = item.TitleId ?? "",
            Name = item.Name ?? "",
            IconBase64 = item.IconBase64 ?? "",
            Seconds = item.Seconds,
            LastPlayed = item.LastPlayed ?? "",
        };

        private static long ParseHistoryTime(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return 0;
            }

            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed)
                ? parsed.ToUnixTimeSeconds()
                : 0;
        }

        private static void MergePlayLog(List<HistoryItem> target, List<OnlinePlayLog> log)
        {
            if (log == null)
            {
                return;
            }

            foreach (OnlinePlayLog entry in log)
            {
                if (entry == null || entry.ApplicationId == 0)
                {
                    continue;
                }

                string titleId = entry.ApplicationId.ToString("x16");
                if (OnlineGames.IsSystemProgram(titleId))
                {
                    continue;
                }

                HistoryItem existing = target.FirstOrDefault(h => string.Equals(h.TitleId, titleId, StringComparison.OrdinalIgnoreCase));
                string name = existing?.Name;
                if (string.IsNullOrEmpty(name) && OnlineGames.TryGet(entry.ApplicationId, out OnlineGames.Game game))
                {
                    name = game.Name;
                }

                if (string.IsNullOrEmpty(name))
                {
                    name = OnlineGameNames.Resolve(titleId);
                }

                string lastPlayed = entry.LastPlayedAt > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(entry.LastPlayedAt).UtcDateTime.ToString("o", CultureInfo.InvariantCulture)
                    : "";

                if (existing != null)
                {
                    existing.Seconds = Math.Max(existing.Seconds, entry.TotalPlayTime);
                    if (string.IsNullOrEmpty(existing.Name)) existing.Name = name ?? titleId;
                    if (ParseHistoryTime(lastPlayed) > ParseHistoryTime(existing.LastPlayed)) existing.LastPlayed = lastPlayed;
                }
                else
                {
                    target.Add(new HistoryItem
                    {
                        TitleId = titleId,
                        Name = string.IsNullOrEmpty(name) ? titleId : name,
                        Seconds = entry.TotalPlayTime,
                        LastPlayed = lastPlayed,
                    });
                }
            }
        }

        public static async Task<List<HistoryItem>> GetFriendHistoryAsync(ulong pid)
        {
            List<HistoryItem> history = [];
            try
            {
                if (!await EnsureSessionAsync())
                {
                    return history;
                }

                await Task.Run(() =>
                {
                    OnlineBaasFriend friend = OnlineBaas.FindFriend(pid);
                    List<OnlinePlayLog> log = friend?.PlayLog;
                    if (log == null || log.Count == 0)
                    {
                        OnlineBaasUser cached = OnlineBaas.CachedUser(pid);
                        log = cached?.PlayLog;
                        if (log == null || log.Count == 0)
                        {
                            (int error, List<OnlineBaasUser> users) = OnlineBaas.FetchUsers([pid]);
                            if (error == OnlineBaas.Ok && users.Count > 0)
                            {
                                log = users[0].PlayLog;
                            }
                        }
                    }

                    MergePlayLog(history, log);
                });
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] friend history failed: {ex.Message}");
            }

            history.Sort((a, b) => b.LastPlayed.CompareTo(a.LastPlayed));
            return history;
        }

        public static async Task<(List<Friend> friends, List<Friend> requests)> GetSocialAsync()
        {
            List<Friend> friends = [];
            List<Friend> requests = [];
            if (!await EnsureSessionAsync())
            {
                return (friends, requests);
            }

            try
            {
                bool reachable = false;
                await Task.Run(() =>
                {
                    if (!OnlineBaas.Ready)
                    {
                        OnlineBoot.Run();
                        OnlineSession.Ensure(string.Empty);
                    }

                    int error = OnlineBaas.SyncFriendList(true);
                    LastSocialReachable = error == OnlineBaas.Ok;
                    if (error != OnlineBaas.Ok)
                    {
                        return;
                    }

                    reachable = true;
                    OnlineBaas.RefreshFriendRequests();

                    List<ulong> imageIds = [];
                    foreach (OnlineBaasFriend baas in OnlineBaas.Friends)
                    {
                        if (baas.Id != 0)
                        {
                            imageIds.Add(baas.Id);
                        }
                    }

                    foreach (OnlineBaasRequest request in OnlineBaas.InboxRequests)
                    {
                        if (request != null && request.OtherId != 0)
                        {
                            imageIds.Add(request.OtherId);
                        }
                    }

                    // The UI shows avatars from the in-memory image cache; warm it here so friend
                    // pictures are available on the first launch instead of only after a game has
                    // used the friend service.
                    OnlineFriends.WarmImages(imageIds, 2000);

                    foreach (OnlineBaasFriend baas in OnlineBaas.Friends)
                    {
                        if (baas.Id == 0)
                        {
                            continue;
                        }

                        string gameName = "";
                        if (baas.ApplicationId != 0)
                        {
                            gameName = OnlineGames.TryGet(baas.ApplicationId, out OnlineGames.Game game)
                                ? game.Name
                                : "";
                        }

                        friends.Add(new Friend
                        {
                            Pid = baas.Id,
                            Username = baas.Nickname,
                            Name = baas.Nickname,
                            FriendCode = string.IsNullOrWhiteSpace(baas.FriendCode) ? "" : NormalizeFriendCode(baas.FriendCode),
                            Favorite = baas.IsFavorite,
                            OnlineStatus = baas.State,
                            AppId = baas.ApplicationId != 0 ? baas.ApplicationId.ToString("x16") : "",
                            Game = gameName,
                            AppDetail = "",
                            ImageBase64 = ImageBase64Of(baas.Id),
                        });
                    }

                    foreach (OnlineBaasRequest request in OnlineBaas.InboxRequests)
                    {
                        if (request == null || request.OtherId == 0)
                        {
                            continue;
                        }

                        requests.Add(new Friend
                        {
                            Pid = request.OtherId,
                            Username = request.Nickname,
                            Name = request.Nickname,
                            FriendCode = string.IsNullOrWhiteSpace(request.FriendCode) ? "" : NormalizeFriendCode(request.FriendCode),
                            ImageBase64 = ImageBase64Of(request.OtherId),
                        });
                    }
                });

                LastSocialReachable = reachable;
            }
            catch (Exception ex)
            {
                LastSocialReachable = false;
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] GetSocial failed: {ex.Message}");
            }

            return (friends, requests);
        }

        private static string ImageBase64Of(ulong pid)
        {
            byte[] image = OnlineFriends.ProfileImage(pid);
            return image is { Length: > 0 } ? Convert.ToBase64String(image) : "";
        }

        private static string NormalizeFriendCode(string code)
        {
            string value = (code ?? string.Empty).Trim().ToUpperInvariant().Replace(" ", "");
            if (value.StartsWith("SW-", StringComparison.Ordinal))
            {
                value = value[3..];
            }

            string digits = value.Replace("-", "");
            if (digits.Length == 12 && digits.All(char.IsDigit))
            {
                return $"SW-{digits[..4]}-{digits[4..8]}-{digits[8..]}";
            }

            return value.StartsWith("SW-", StringComparison.Ordinal) ? value : "SW-" + value;
        }

        public static async Task<(bool ok, string message)> AddFriendAsync(string friendCode)
        {
            if (!await EnsureSessionAsync())
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OnlineProblemNoProfile]);
            }

            string normalized = NormalizeFriendCode(friendCode);
            string sentMessage = "";
            bool ok = await Task.Run(() =>
            {
                (int error, OnlineBaasUser user) = OnlineBaas.UserByFriendCode(normalized);
                if (error != OnlineBaas.Ok || user == null)
                {
                    return false;
                }

                (int relError, OnlineBaasRelationship relationship) = OnlineBaas.FetchRelationship(user.Id);
                if (relError == OnlineBaas.Ok && relationship != null)
                {
                    if (relationship.IsFriend)
                    {
                        sentMessage = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendAlreadyFriends];
                        return true;
                    }

                    if (relationship.IsBlocking)
                    {
                        return false;
                    }
                }

                bool sent = OnlineBaas.SendFriendRequest(new OnlineBaasSendRequest
                {
                    TargetId = user.Id,
                    Channel = "FRIEND_CODE",
                    TargetName = user.Nickname,
                    OwnName = OnlineAccount.Username,
                });
                if (sent)
                {
                    sentMessage = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_FriendRequestSent, user.Nickname);
                    OnlineBaas.RefreshFriendRequests();
                }

                return sent;
            });

            if (ok)
            {
                return (true, sentMessage);
            }

            return (false, "Could not send the friend request.");
        }

        private static bool FindRequestId(ulong id, out ulong requestId)
        {
            foreach (OnlineBaasRequest request in OnlineBaas.InboxRequests)
            {
                if (request.Id == id || request.OtherId == id)
                {
                    requestId = request.Id;
                    return true;
                }
            }

            requestId = id;
            return id != 0;
        }

        private static readonly System.Collections.Generic.Dictionary<ulong, Task<bool>> _answers = [];

        // A request is answered once at a time: when the server takes long, clicking again waits for
        // the same answer. Each one used to hold a thread of the emulator for up to a minute.
        internal static Task<bool> AnswerOnce(ulong pid, Func<Task<bool>> answer)
        {
            lock (_answers)
            {
                if (_answers.TryGetValue(pid, out Task<bool> running) && !running.IsCompleted)
                {
                    return running;
                }

                return _answers[pid] = answer();
            }
        }

        public static Task<bool> AcceptFriendAsync(ulong pid) => AnswerOnce(pid, () => AcceptAsync(pid));

        public static Task<bool> DeclineFriendAsync(ulong pid) => AnswerOnce(pid, () => DeclineAsync(pid));

        private static async Task<bool> AcceptAsync(ulong pid)
        {
            try
            {
                if (!await EnsureSessionAsync())
                {
                    return false;
                }

                return await Task.Run(() =>
                {
                    FindRequestId(pid, out ulong requestId);
                    return OnlineBaas.AnswerFriendRequest(requestId, "AUTHORIZED");
                });
            }
            catch
            {
                return false;
            }
        }

        public static async Task<int> AcceptAllRequestsAsync()
        {
            int accepted = 0;
            if (!await EnsureSessionAsync())
            {
                return 0;
            }

            await Task.Run(() =>
            {
                OnlineBaas.RefreshFriendRequests();
                foreach (OnlineBaasRequest request in OnlineBaas.InboxRequests.ToArray())
                {
                    if (request != null && OnlineBaas.AnswerFriendRequest(request.Id, "AUTHORIZED"))
                    {
                        accepted++;
                    }
                }
            });

            return accepted;
        }

        private static async Task<bool> DeclineAsync(ulong pid)
        {
            try
            {
                if (!await EnsureSessionAsync())
                {
                    return false;
                }

                return await Task.Run(() =>
                {
                    FindRequestId(pid, out ulong requestId);
                    return OnlineBaas.AnswerFriendRequest(requestId, "REJECTED");
                });
            }
            catch
            {
                return false;
            }
        }

        public static async Task RemoveFriendAsync(ulong pid)
        {
            try
            {
                if (await EnsureSessionAsync())
                {
                    await Task.Run(() => OnlineBaas.DeleteFriend(pid));
                }
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] RemoveFriend failed: {ex.Message}");
            }
        }

        public static async Task SetFavoriteAsync(ulong pid, bool favorite)
        {
            try
            {
                if (await EnsureSessionAsync())
                {
                    await Task.Run(() => OnlineBaas.PatchFriend(pid, "replace", "/isFavorite", favorite));
                }
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] SetFavorite failed: {ex.Message}");
            }
        }

        public static async Task<(bool ok, string message)> SendGameInvitationAsync(ulong titleId, IReadOnlyList<ulong> recipients, byte[] userData, byte[] description)
        {
            if (!await EnsureSessionAsync())
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OnlineProblemNoProfile]);
            }

            List<string> receiverIds = (recipients ?? []).Take(15).Select(OnlineBaas.ReceiverId).ToList();
            if (receiverIds.Count == 0)
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GameInviteStartGame]);
            }

            string messageText = description is { Length: > 0 } ? Encoding.UTF8.GetString(description) : string.Empty;
            int error = await Task.Run(() => OnlineBaas.SendInvitation(
                receiverIds,
                titleId,
                0,
                titleId,
                userData ?? [],
                string.IsNullOrEmpty(messageText) ? [] : [("en-US", messageText)],
                applicationIdMatch: true));

            return error == OnlineBaas.Ok
                ? (true, string.Empty)
                : (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GameInviteStartGame]);
        }

        public static async Task<List<GameInvitation>> GetGameInvitationsAsync()
        {
            if (!await EnsureSessionAsync())
            {
                return [];
            }

            try
            {
                return await Task.Run(() =>
                {
                    OnlineSession.RefreshInvitations();
                    List<GameInvitation> invitations = [];
                    foreach (OnlineSession.Invitation item in OnlineSession.Invitations)
                    {
                        if (!ulong.TryParse(item.SenderId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong sender))
                        {
                            ulong.TryParse(item.SenderId, NumberStyles.Integer, CultureInfo.InvariantCulture, out sender);
                        }

                        ulong.TryParse(item.TitleId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong titleId);
                        invitations.Add(new GameInvitation
                        {
                            Id = item.Id,
                            SenderPid = sender,
                            SenderName = item.SenderName,
                            TitleId = titleId,
                            UserData = item.AppParam ?? [],
                            ExpiresAt = item.ExpiresAt > 0 ? item.ExpiresAt : item.CreatedAt + 5 * 60,
                        });
                    }

                    return invitations;
                });
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] GetGameInvitations failed: {ex.Message}");
                return null;
            }
        }

        public static async Task DismissGameInvitationAsync(string id)
        {
            try
            {
                await Task.Run(() => OnlineSession.DismissInvitation(id ?? string.Empty));
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] DismissGameInvitation failed: {ex.Message}");
            }
        }

        public static async Task<OnlineLobby> GetMyLobbyAsync()
        {
            await Task.CompletedTask;
            return new OnlineLobby();
        }

        public static async Task<List<OnlinePlayer>> GetRecentPlayersAsync()
        {
            await Task.CompletedTask;
            return [];
        }

        public static async Task<(bool ok, string message)> ReportPlayerAsync(ulong pid, string reason, string comment)
        {
            await Task.CompletedTask;
            return (false, "Reporting is not available with OpenPak.");
        }

        private static readonly ConcurrentDictionary<ulong, byte[]> _avatarCache = new();
        private static readonly ConcurrentDictionary<ulong, long> _avatarRetryAfter = new();

        private static string AvatarUrlFor(ulong pid)
        {
            OnlineBaasFriend friend = OnlineBaas.FindFriend(pid);
            if (!string.IsNullOrEmpty(friend?.ThumbnailUrl))
            {
                return friend.ThumbnailUrl;
            }

            OnlineBaasUser user = OnlineBaas.CachedUser(pid);
            if (!string.IsNullOrEmpty(user?.ThumbnailUrl))
            {
                return user.ThumbnailUrl;
            }

            foreach (OnlineBaasRequest request in OnlineBaas.InboxRequests)
            {
                if (request.OtherId == pid && !string.IsNullOrEmpty(request.ThumbnailUrl))
                {
                    return request.ThumbnailUrl;
                }
            }

            if (OnlineAccount.Pid == pid)
            {
                return OnlineSession.ThumbnailUrl(Uid());
            }

            return string.Empty;
        }

        public static async Task<byte[]> GetAvatarAsync(ulong pid, string url)
        {
            if (pid == 0)
            {
                return null;
            }

            if (_avatarCache.TryGetValue(pid, out byte[] cached))
            {
                return cached;
            }

            byte[] data = await Task.Run(() =>
            {
                if (_avatarRetryAfter.TryGetValue(pid, out long retryAfter) && Environment.TickCount64 < retryAfter)
                {
                    return _avatarCache.TryGetValue(pid, out byte[] known) ? known : null;
                }

                string target = AvatarUrlFor(pid);
                if (string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri parsed) && parsed.Scheme == "https")
                {
                    target = url;
                }

                byte[] fetched = FetchImageUrl(target);
                if (fetched is { Length: > 0 })
                {
                    _avatarCache[pid] = fetched;
                    _avatarRetryAfter.TryRemove(pid, out _);
                }
                else
                {
                    // Sign-in or the social cache may not be ready yet: retry shortly instead
                    // of remembering the failure for the rest of the session.
                    _avatarRetryAfter[pid] = Environment.TickCount64 + 5000;
                }

                return fetched;
            });

            return data;
        }

        private static byte[] FetchImageUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || uri.Scheme != "https")
            {
                return null;
            }

            try
            {
                if (OnlineBootNetwork.Enabled)
                {
                    OnlineResponse reply = OnlineSession.Send("GET", uri.Host, uri.PathAndQuery, null, "", "");
                    if (reply.Status == 200 && IsJpeg(reply.BodyBytes))
                    {
                        return OnlineImages.Fit(reply.BodyBytes, 256);
                    }
                }

                using HttpClient http = OnlineHttp.CreatePublicClient(uri.GetLeftPart(UriPartial.Authority), TimeSpan.FromSeconds(10));
                byte[] bytes = http.GetByteArrayAsync(uri).GetAwaiter().GetResult();
                if (IsJpeg(bytes))
                {
                    return OnlineImages.Fit(bytes, 256);
                }
            }
            catch
            {
            }

            return null;
        }

        private static bool IsJpeg(byte[] bytes)
            => bytes is { Length: > 2 } && bytes[0] == 0xFF && bytes[1] == 0xD8;

        public static async Task<(bool ok, string message)> SetUsernameAsync(string username)
        {
            username = (username ?? string.Empty).Trim();
            if (username.Length == 0)
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GuestProfileNicknameInvalid]);
            }

            if (!await EnsureSessionAsync())
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OnlineProblemNoProfile]);
            }

            bool ok = await OnlineSession.UpdateNicknameAsync(Uid(), username);
            return ok
                ? (true, string.Empty)
                : (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GuestProfileNicknameInvalid]);
        }

        public static async Task<bool> SetProfileImageAsync(byte[] jpeg)
        {
            if (jpeg == null || jpeg.Length == 0)
            {
                return false;
            }

            try
            {
                if (!await EnsureSessionAsync())
                {
                    return false;
                }

                string uid = Uid();
                bool ok = await OnlineSession.UploadProfileImageAsync(uid, jpeg);
                if (ok)
                {
                    _avatarCache[OnlineAccount.Pid] = jpeg;
                }

                return ok;
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] SetProfileImage failed: {ex.Message}");
                return false;
            }
        }
    }
}
