using Ryujinx.Online;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ryujinx.Common.Configuration
{
    /// <summary>The OpenPak account state shared by the emulator UI and the HLE account service.</summary>
    public static class OnlineAccount
    {
        private static readonly object _lock = new();
        private static bool _loaded;

        private static string LinkPath => Path.Combine(AppDataManager.BaseDirPath ?? ".", "openpak_profile_link.txt");
        private static string MiiPath => Path.Combine(AppDataManager.BaseDirPath ?? ".", "openpak_mii.txt");

        private static void WriteLinkFileLocked(string userId)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LinkPath));
                if (string.IsNullOrEmpty(userId))
                {
                    if (File.Exists(LinkPath))
                    {
                        File.Delete(LinkPath);
                    }
                }
                else
                {
                    File.WriteAllText(LinkPath, userId);
                }
            }
            catch
            {
            }
        }

        private static void WriteMiiFileLocked(string miiData)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(MiiPath));
                if (string.IsNullOrEmpty(miiData))
                {
                    if (File.Exists(MiiPath))
                    {
                        File.Delete(MiiPath);
                    }
                }
                else
                {
                    File.WriteAllText(MiiPath, miiData);
                }
            }
            catch
            {
            }
        }

        private static void EnsureLoaded()
        {
            lock (_lock)
            {
                if (_loaded)
                {
                    return;
                }

                _loaded = true;
                try
                {
                    string linked = File.Exists(LinkPath) ? File.ReadAllText(LinkPath).Trim() : string.Empty;
                    string mii = File.Exists(MiiPath) ? File.ReadAllText(MiiPath).Trim() : string.Empty;
                    OnlineWebAccountInfo active = OnlineWebAccount.ActiveInfo;

                    if (active != null)
                    {
                        // The single link/mii files are only a legacy migration source for a
                        // pre-multi-account record. Never attach them to a freshly added account.
                        bool legacySingle = string.IsNullOrEmpty(active.AccountId) &&
                            OnlineWebAccount.StoredCount == 1;

                        if (legacySingle && !string.IsNullOrEmpty(linked) && string.IsNullOrEmpty(active.LinkedUid))
                        {
                            OnlineWebAccount.SetLinkedUid(linked);
                            active = OnlineWebAccount.ActiveInfo;
                        }

                        if (legacySingle && !string.IsNullOrEmpty(mii) && string.IsNullOrEmpty(active?.MiiData))
                        {
                            OnlineWebAccount.UpdateActiveMetadata(miiData: mii);
                            active = OnlineWebAccount.ActiveInfo;
                        }

                        if (!string.IsNullOrEmpty(active?.LinkedUid))
                        {
                            if (!string.Equals(linked, active.LinkedUid, StringComparison.OrdinalIgnoreCase))
                            {
                                WriteLinkFileLocked(active.LinkedUid);
                            }

                            if (!string.IsNullOrEmpty(active.MiiData) &&
                                !string.Equals(mii, active.MiiData, StringComparison.Ordinal))
                            {
                                WriteMiiFileLocked(active.MiiData);
                            }
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private static void SyncActiveFilesLocked()
        {
            OnlineWebAccountInfo active = OnlineWebAccount.ActiveInfo;
            string uid = active?.LinkedUid ?? string.Empty;
            WriteLinkFileLocked(uid);
            WriteMiiFileLocked(string.IsNullOrEmpty(uid) ? string.Empty : active?.MiiData ?? string.Empty);
        }

        private static void RaiseActiveChanged()
        {
            try
            {
                ActiveChanged?.Invoke();
            }
            catch
            {
            }
        }

        private static ulong StablePid(string uid)
        {
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                foreach (char c in (uid ?? string.Empty).ToLowerInvariant())
                {
                    hash ^= c;
                    hash *= 1099511628211UL;
                }

                return hash == 0 ? 1UL : hash | 1UL;
            }
        }

        public static void RefreshActiveMetadata()
        {
            RefreshMetadataForProfile(OnlineWebAccount.LinkedUid);
        }

        public static void RefreshMetadataForProfile(string uid)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(uid))
            {
                return;
            }

            ulong pid = OnlineSession.NetworkServiceAccountId(uid);
            string nickname = OnlineSession.Nickname(uid);
            string friendCode = OnlineSession.FriendCode(uid);

            if (pid > 0 || !string.IsNullOrEmpty(nickname) || !string.IsNullOrEmpty(friendCode))
            {
                OnlineWebAccount.UpdateMetadataForProfile(
                    uid,
                    nickname: string.IsNullOrEmpty(nickname) ? null : nickname,
                    friendCode: string.IsNullOrEmpty(friendCode) ? null : friendCode,
                    pid: pid);
            }
        }

        public static ulong Pid
        {
            get
            {
                EnsureLoaded();
                string uid = OnlineWebAccount.LinkedUid;
                if (!string.IsNullOrEmpty(uid))
                {
                    ulong pid = OnlineSession.NetworkServiceAccountId(uid);
                    if (pid != 0)
                    {
                        return pid;
                    }
                }

                OnlineWebAccountInfo active = OnlineWebAccount.ActiveInfo;
                if (active?.Pid > 0)
                {
                    return active.Pid;
                }

                return string.IsNullOrEmpty(uid) ? 0 : StablePid(uid);
            }
        }

        public static string Username
        {
            get
            {
                EnsureLoaded();
                string uid = OnlineWebAccount.LinkedUid;
                string nickname = string.IsNullOrEmpty(uid) ? string.Empty : OnlineSession.Nickname(uid);
                if (!string.IsNullOrEmpty(nickname))
                {
                    return nickname;
                }

                OnlineWebAccountInfo active = OnlineWebAccount.ActiveInfo;
                if (!string.IsNullOrEmpty(active?.Nickname))
                {
                    return active.Nickname;
                }

                return active?.DisplayName ?? string.Empty;
            }
        }

        public static string FriendCode
        {
            get
            {
                EnsureLoaded();
                string uid = OnlineWebAccount.LinkedUid;
                string friendCode = string.IsNullOrEmpty(uid) ? string.Empty : OnlineSession.FriendCode(uid);
                if (!string.IsNullOrEmpty(friendCode))
                {
                    return friendCode;
                }

                return OnlineWebAccount.ActiveInfo?.FriendCode ?? string.Empty;
            }
        }

        public static string NexToken
        {
            get
            {
                EnsureLoaded();
                return OnlineWebAccount.Bearer;
            }
        }

        public static bool IsGuest => false;

        public static string ProfileUserId
        {
            get
            {
                EnsureLoaded();
                return OnlineWebAccount.LinkedUid;
            }
        }

        public static string MiiData
        {
            get
            {
                EnsureLoaded();
                return OnlineWebAccount.ActiveInfo?.MiiData ?? string.Empty;
            }
        }

        public static bool IsLinked
        {
            get
            {
                EnsureLoaded();
                return OnlineWebAccount.HasAccount && !string.IsNullOrEmpty(OnlineWebAccount.LinkedUid);
            }
        }

        public static bool OnlineBlocked { get; set; }

        public sealed record Stored(ulong Pid, string Username, string FriendCode, string ProfileUserId, bool IsGuest);

        public static event Action ActiveChanged;

        public static IReadOnlyList<Stored> All
        {
            get
            {
                EnsureLoaded();
                List<Stored> result = [];

                foreach (OnlineWebAccountInfo account in OnlineWebAccount.Accounts)
                {
                    string uid = account.LinkedUid;
                    ulong pid = OnlineSession.NetworkServiceAccountId(uid);
                    if (pid == 0)
                    {
                        pid = account.Pid > 0 ? account.Pid : StablePid(uid);
                    }

                    string username = OnlineSession.Nickname(uid);
                    if (string.IsNullOrEmpty(username))
                    {
                        username = !string.IsNullOrEmpty(account.Nickname) ? account.Nickname : account.DisplayName;
                    }

                    if (string.IsNullOrEmpty(username))
                    {
                        username = !string.IsNullOrEmpty(account.Email) ? account.Email : uid;
                    }

                    string friendCode = OnlineSession.FriendCode(uid);
                    if (string.IsNullOrEmpty(friendCode))
                    {
                        friendCode = account.FriendCode;
                    }

                    result.Add(new Stored(pid, username ?? string.Empty, friendCode ?? string.Empty, uid, false));
                }

                return result;
            }
        }

        public static int Count => OnlineWebAccount.Accounts.Count;

        public static bool Activate(ulong pid)
        {
            EnsureLoaded();
            Stored target = All.FirstOrDefault(account => account.Pid == pid);
            if (target == null || !ActivateForProfile(target.ProfileUserId))
            {
                return false;
            }

            return true;
        }

        public static bool ActivateForProfile(string userId, bool refreshMetadata = true)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(userId) || !OnlineWebAccount.HasAccount)
            {
                return false;
            }

            bool alreadyActive = string.Equals(OnlineWebAccount.LinkedUid, userId, StringComparison.OrdinalIgnoreCase);
            if (!OnlineWebAccount.ActivateByProfile(userId))
            {
                return false;
            }

            lock (_lock)
            {
                WriteLinkFileLocked(userId);
                WriteMiiFileLocked(OnlineWebAccount.ActiveInfo?.MiiData ?? string.Empty);
            }

            if (refreshMetadata)
            {
                RefreshActiveMetadata();
            }

            if (!alreadyActive)
            {
                RaiseActiveChanged();
            }

            return true;
        }

        public static bool BelongsToOtherAccount(string userId)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(userId) || !OnlineWebAccount.HasAccount)
            {
                return false;
            }

            string active = OnlineWebAccount.LinkedUid;
            if (!string.IsNullOrEmpty(active) && string.Equals(active, userId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return OnlineWebAccount.Accounts.Any(account =>
                string.Equals(account.LinkedUid, userId, StringComparison.OrdinalIgnoreCase));
        }

        public static void Save(ulong pid, string username, string friendCode, string nexToken, bool isGuest = false)
        {
            EnsureLoaded();
            OnlineWebAccount.UpdateActiveMetadata(
                nickname: username,
                friendCode: friendCode,
                pid: pid);
        }

        public static void SetProfileUserId(string userId)
        {
            EnsureLoaded();
            OnlineWebAccount.SetLinkedUid(userId);

            lock (_lock)
            {
                WriteLinkFileLocked(OnlineWebAccount.LinkedUid);
            }

            if (!string.IsNullOrEmpty(OnlineWebAccount.LinkedUid) && OnlineWebAccount.HasAccount)
            {
                RefreshActiveMetadata();
            }

            RaiseActiveChanged();
        }

        public static void RollbackSignIn(string previousLinkedUid)
        {
            EnsureLoaded();
            OnlineWebAccount.RollbackSignIn(previousLinkedUid);

            lock (_lock)
            {
                SyncActiveFilesLocked();
            }

            RefreshActiveMetadata();
            RaiseActiveChanged();
        }

        public static void ProfileDeleted(string userId)
        {
            EnsureLoaded();
            bool changed = OnlineWebAccount.UnbindProfile(userId);

            lock (_lock)
            {
                SyncActiveFilesLocked();
            }

            if (changed)
            {
                RefreshActiveMetadata();
                RaiseActiveChanged();
            }
        }

        public static void SetMiiData(string miiData)
        {
            EnsureLoaded();
            OnlineWebAccount.UpdateActiveMetadata(miiData: miiData ?? string.Empty);

            lock (_lock)
            {
                WriteMiiFileLocked(miiData);
            }
        }

        public static void Reset()
        {
            EnsureLoaded();
            lock (_lock)
            {
                _loaded = true;
                try
                {
                    if (File.Exists(LinkPath)) File.Delete(LinkPath);
                    if (File.Exists(MiiPath)) File.Delete(MiiPath);
                }
                catch
                {
                }
            }

            RaiseActiveChanged();
        }

        public static void Clear()
        {
            EnsureLoaded();
            OnlineWebAccount.SignOutActive();

            lock (_lock)
            {
                SyncActiveFilesLocked();
            }

            RefreshActiveMetadata();
            RaiseActiveChanged();
        }
    }
}
