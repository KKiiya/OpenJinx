using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Ryujinx.Ava.Common;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.UI.Models;
using Gommon;
using Ryujinx.Common;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Network;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AccAccountManager = Ryujinx.HLE.HOS.Services.Account.Acc.AccountManager;
using AccUserProfile = Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile;

using Avalonia.Input.Platform;
namespace Ryujinx.Ava.UI.Windows
{
    /// <summary>
    /// [OpenPak] The friends list as its own window, reachable from the menu bar or Ctrl+F.
    ///
    /// It used to live inside Settings, which meant that checking who was online forced the player
    /// through a modal settings dialog mid-session. Everything social now lives here: presence,
    /// requests, and the connection check that answers "is it me or is it them?".
    /// </summary>
    public partial class FriendsWindow : StyleableAppWindow
    {
        private readonly ObservableCollection<OnlineFriendModel> _friends = [];
        private readonly ObservableCollection<OnlineFriendModel> _requests = [];
        private readonly ObservableCollection<OnlineFriendModel> _outgoing = [];
        private readonly ObservableCollection<OnlineFriendModel> _recentPlayers = [];
        private readonly ObservableCollection<OnlineFriendModel> _blockedPlayers = [];
        private readonly ObservableCollection<GameInviteModel> _invites = [];

        private readonly DispatcherTimer _refreshTimer;
        private CancellationTokenSource _checkCancel;
        private bool _checking;

        // External address is masked (Discord-style spoiler) until the player clicks to reveal it.
        private string _externalEndpoint = "";
        private bool _externalRevealed;

        /// <summary>Only one friends window at a time; a second Ctrl+F just raises the first.</summary>
        private static FriendsWindow _current;

        public static void Open()
        {
            if (_current is not null)
            {
                _current.Activate();

                return;
            }

            _current = new FriendsWindow();
            _current.Closed += (_, _) => _current = null;
            _current.Show(RyujinxApp.MainWindow);
        }

        public FriendsWindow() : base(useCustomTitleBar: true, 37)
        {
            Title = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendsWindowTitle];

            InitializeComponent();

            FriendsList.ItemsSource = _friends;
            RequestsList.ItemsSource = _requests;
            OutgoingList.ItemsSource = _outgoing;
            RecentPlayersList.ItemsSource = _recentPlayers;
            BlockedPlayersList.ItemsSource = _blockedPlayers;
            InvitesList.ItemsSource = _invites;

            CopyCodeButton.Click += CopyCode_Click;
            AddFriendButton.Click += async (_, _) => await AddFriend();
            CheckButton.Click += async (_, _) => await RunCheck();
            AcceptAllButton.Click += async (_, _) => await AcceptAll();

            // Click the spoiler block to reveal the external address (stays revealed until the
            // next connection check re-masks it).
            ExternalReveal.PointerPressed += (_, _) =>
            {
                _externalRevealed = true;
                ApplyExternalMask();
            };

            // no list at all. 20s matches what the account server itself considers fresh.
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _refreshTimer.Tick += async (_, _) =>
            {
                RefreshOwnStatus();

                await LoadSocialAndInvites();
            };
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);

            if (!OnlineNetworkManager.IsOpenPak)
            {
                ExternalAccountRecord ext = ExternalNetworkClient.ActiveForCurrentNetwork;
                Title = $"{OnlineNetworkManager.ActiveDisplayName} — Friends";
                MyName.Text = ext?.Username ?? "Not signed in";
                MyFriendCode.Text = ext?.FriendCode ?? "";
            }
            else
            {
                Title = "OpenPak — Friends";
                MyName.Text = OnlineAccount.Username;
                MyFriendCode.Text = OnlineAccount.FriendCode;
            }

            _ = LoadAvatarAsync();
            RefreshOwnStatus();

            // Launching or closing a game changes what friends see of you; reflect it live rather
            // than showing a status that is only true until you start playing.
            TitleIDs.CurrentApplication.Event += OnCurrentApplicationChanged;
            GameInvites.Changed += RefreshInvites;

            _refreshTimer.Start();

            _ = LoadSocialAndInvites();
            _ = RunCheck();
        }

        protected override void OnClosed(EventArgs e)
        {
            TitleIDs.CurrentApplication.Event -= OnCurrentApplicationChanged;
            GameInvites.Changed -= RefreshInvites;

            _refreshTimer.Stop();
            _checkCancel?.Cancel();
            _checkCancel?.Dispose();

            base.OnClosed(e);
        }

        private void OnCurrentApplicationChanged(object sender, ReactiveEventArgs<Optional<string>> e)
            => Dispatcher.UIThread.Post(RefreshOwnStatus);

        /// <summary>
        /// Mirrors back the presence your friends actually see of you.
        ///
        /// Must agree with what OnlineFriends.PublishGame posts: with the emulator open and an
        /// account linked you are Online (1) even with no game running, and OnlinePlay (2) once a
        /// game starts. Showing yourself "Offline" here while friends see you Online would make
        /// the window contradict itself.
        /// </summary>
        private void RefreshOwnStatus()
        {
            bool linked = OnlineNetworkManager.IsOpenPak
                ? OnlineAccount.IsLinked
                : ExternalNetworkClient.IsActiveNetworkSignedIn;

            Optional<string> current = TitleIDs.CurrentApplication.Value;
            string game = current.HasValue ? OnlineGameNames.Resolve(current.Value) : null;

            MyStatusDot.Fill = Brush.Parse(linked ? "#33E86B" : "#55808080");

            if (!linked)
            {
                MyStatusText.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendOffline];

                return;
            }

            if (game is null)
            {
                MyStatusText.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendOnline];

                return;
            }

            string detail = OnlineFriends.CurrentAppDetail ?? "";

            MyStatusText.Text = string.IsNullOrEmpty(detail)
                ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_FriendPlayingFormat, game)
                : LocaleManager.Instance.UpdateAndGetDynamicValue(
                    LocaleKeys.Dialog_OpenJinx_FriendPlayingDetailFormat, game, detail);
        }

        /// <summary>
        /// Loads the avatar from the ACCOUNT, which is the same picture the website shows and the
        /// same one friends see of you.
        ///
        /// Reading the local Switch profile instead looks equivalent and is not: the two are only
        /// The account is the single source of truth here.
        /// </summary>
        private async Task LoadAvatarAsync()
        {
            try
            {
                if (!OnlineNetworkManager.IsOpenPak)
                {
                    ExternalAccountRecord ext = ExternalNetworkClient.ActiveForCurrentNetwork;
                    byte[] extImg = await ExternalNetworkClient.DownloadAvatarAsync(ext);
                    if (extImg is { Length: > 0 })
                    {
                        MyAvatar.Source = new Bitmap(new MemoryStream(extImg));
                    }

                    return;
                }

                (string _, byte[] image) = await OnlineApi.GetProfileSyncAsync();

                if (image is { Length: > 0 })
                {
                    MyAvatar.Source = new Bitmap(new MemoryStream(image));

                    return;
                }

                // No picture on the account: fall back to the bound local profile rather than an
                AccUserProfile profile = FindBoundProfile();
                if (profile?.Image is { Length: > 0 })
                {
                    MyAvatar.Source = new Bitmap(new MemoryStream(profile.Image));
                }
            }
            catch
            {
                // No avatar is a cosmetic loss; never let it stop the window from opening.
            }
        }

        /// <summary>The local profile this OpenPak account is linked to, or null when none matches.</summary>
        private static AccUserProfile FindBoundProfile()
        {
            AccAccountManager am = RyujinxApp.MainWindow?.AccountManager;
            string bound = OnlineAccount.ProfileUserId;

            if (am is null || string.IsNullOrEmpty(bound))
            {
                return null;
            }

            return am.GetAllUsers().FirstOrDefault(p => p.UserId.ToString() == bound);
        }

        private async Task LoadSocial()
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                _friends.Clear();
                _requests.Clear();
                _outgoing.Clear();
                _recentPlayers.Clear();
                _blockedPlayers.Clear();

                OnlineNetworkKind activeKind = OnlineNetworkManager.ActiveNetwork;
                bool isRustendo = activeKind == OnlineNetworkKind.Rustendo;
                string server = ExternalNetworkClient.GetActiveAccount(activeKind)?.Server ?? OnlineNetworkManager.DefaultServerUrl(activeKind);

                try
                {
                    List<ExternalFriendEntry> extList = await ExternalNetworkClient.GetFriendsAsync(activeKind);
                    Task<byte[]>[] avatarTasks = extList
                        .Select(e => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, e.AvatarUrl))
                        .ToArray();
                    byte[][] avatars = await Task.WhenAll(avatarTasks);

                    List<OnlineFriendModel> friendsTemp = [];
                    for (int i = 0; i < extList.Count; i++)
                    {
                        ExternalFriendEntry entry = extList[i];
                        OnlineFriendModel model = new()
                        {
                            Pid = entry.Pid,
                            Name = entry.Username,
                            FriendCode = entry.FriendCode,
                            Image = avatars[i],
                            OnlineStatus = entry.Status == ExternalFriendStatus.Online
                                ? (entry.PresenceStatus != 0 ? entry.PresenceStatus : (string.IsNullOrEmpty(entry.PlayingGame) ? 1 : 2))
                                : 0,
                            AppId = entry.AppId ?? string.Empty,
                            AppDetail = entry.PresenceDescription ?? string.Empty,
                            ServerGame = entry.PlayingGame ?? string.Empty,
                            ShowFavorite = false,
                            CanBlock = isRustendo,
                        };

                        if (entry.Status == ExternalFriendStatus.IncomingRequest)
                        {
                            _requests.Add(model);
                        }
                        else if (entry.Status == ExternalFriendStatus.OutgoingRequest)
                        {
                            _outgoing.Add(model);
                        }
                        else
                        {
                            friendsTemp.Add(model);
                        }
                    }

                    foreach (OnlineFriendModel f in friendsTemp
                        .OrderByDescending(f => f.IsOnline)
                        .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
                    {
                        _friends.Add(f);
                    }

                    if (isRustendo)
                    {
                        try
                        {
                            List<ExternalRecentPlayer> recent = await ExternalNetworkClient.GetRecentPlayersAsync(activeKind);
                            byte[][] recentAvatars = await Task.WhenAll(recent.Select(r => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, r.AvatarUrl)));
                            for (int i = 0; i < recent.Count; i++)
                            {
                                ExternalRecentPlayer r = recent[i];
                                string metStr = r.MetUnixSeconds > 0
                                    ? DateTimeOffset.FromUnixTimeSeconds(r.MetUnixSeconds).ToLocalTime().ToString("g")
                                    : string.Empty;
                                string game = !string.IsNullOrEmpty(r.TitleId)
                                    ? (OnlineGameNames.Resolve(r.TitleId) ?? r.GameName)
                                    : r.GameName;
                                string sub = string.Join(" · ", new[] { game, metStr }.Where(s => !string.IsNullOrWhiteSpace(s)));
                                _recentPlayers.Add(new OnlineFriendModel
                                {
                                    Pid = r.Pid,
                                    Name = r.Username,
                                    Image = recentAvatars[i],
                                    Subtitle = sub,
                                    ShowFavorite = false,
                                    CanBlock = true,
                                });
                            }
                        }
                        catch
                        {
                        }

                        try
                        {
                            List<ExternalBlockedPlayer> blocked = await ExternalNetworkClient.GetBlockedPlayersAsync(activeKind);
                            byte[][] blockedAvatars = await Task.WhenAll(blocked.Select(b => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, b.AvatarUrl)));
                            for (int i = 0; i < blocked.Count; i++)
                            {
                                ExternalBlockedPlayer b = blocked[i];
                                _blockedPlayers.Add(new OnlineFriendModel
                                {
                                    Pid = b.Pid,
                                    Name = b.Username,
                                    Image = blockedAvatars[i],
                                    Subtitle = $"PID {b.Pid}",
                                    ShowFavorite = false,
                                    CanBlock = false,
                                });
                            }
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }

                int extOnline = _friends.Count(f => f.IsOnline);
                NoFriendsText.IsVisible = _friends.Count == 0;
                RequestsPanel.IsVisible = _requests.Count > 0;
                OutgoingPanel.IsVisible = _outgoing.Count > 0;
                RecentPlayersPanel.IsVisible = _recentPlayers.Count > 0;
                BlockedPlayersPanel.IsVisible = _blockedPlayers.Count > 0;
                OnlineCountText.Text = _friends.Count > 0
                    ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_FriendsOnlineTotalFormat, extOnline, _friends.Count)
                    : "";
                return;
            }

            OutgoingPanel.IsVisible = false;
            RecentPlayersPanel.IsVisible = false;
            BlockedPlayersPanel.IsVisible = false;

            (List<OnlineApi.Friend> friends, List<OnlineApi.Friend> requests) = await OnlineApi.GetSocialAsync();

            // Online first, then by name: the people you can actually play with right now belong at
            // the top, and stable alphabetical ordering keeps the list from jumping around on each
            // refresh.
            // Favorites first, then online, then alphabetical: the people you care about most and
            // can play with right now belong at the top.
            Fill(_friends, friends.OrderByDescending(f => f.Favorite).ThenByDescending(f => f.IsOnline).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
            Fill(_requests, requests);

            // Tell the background watcher what is on screen: a request the player is looking at
            // right now must not pop a notification behind the window.
            FriendRequestWatcher.Sync(_requests.Select(r => r.Pid));

            int online = _friends.Count(f => f.IsOnline);

            NoFriendsText.IsVisible = _friends.Count == 0;
            RequestsPanel.IsVisible = _requests.Count > 0;

            OnlineCountText.Text = _friends.Count > 0
                ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_FriendsOnlineTotalFormat, online, _friends.Count)
                : "";
        }

        private static void Fill(ObservableCollection<OnlineFriendModel> target, List<OnlineApi.Friend> source)
        {
            target.Clear();
            foreach (OnlineApi.Friend f in source)
            {
                byte[] img = null;
                if (!string.IsNullOrEmpty(f.ImageBase64))
                {
                    try { img = Convert.FromBase64String(f.ImageBase64); } catch { /* ignore */ }
                }

                target.Add(new OnlineFriendModel
                {
                    Pid = f.Pid,
                    Name = f.Name,
                    FriendCode = f.FriendCode,
                    Image = img,
                    OnlineStatus = f.OnlineStatus,
                    AppId = f.AppId,
                    AppDetail = f.AppDetail,
                    ServerGame = f.Game,
                    Favorite = f.Favorite,
                });
            }
        }

        private async Task RunCheck()
        {
            if (_checking)
            {
                return;
            }

            _checking = true;
            CheckButton.IsEnabled = false;
            CheckButton.Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NetworkCheckTesting];

            try
            {
                _checkCancel?.Dispose();
                _checkCancel = new CancellationTokenSource();

                OnlineNetworkCheck.Result result = await OnlineNetworkCheck.CheckAsync(_checkCancel.Token);

                CheckResults.IsVisible = true;

                LatencyValue.Text = result.Reachable
                    ? $"{result.LatencyMs} ms"
                    : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LatencyUnreachable];
                LatencyValue.Foreground = Brush.Parse(result.LatencyColor);

                (LocaleKeys label, LocaleKeys hint) = result.Nat switch
                {
                    OnlineNetworkCheck.NatType.Open =>
                        (LocaleKeys.Dialog_OpenJinx_NatOpen, LocaleKeys.Dialog_OpenJinx_NatOpenTooltip),
                    OnlineNetworkCheck.NatType.Strict =>
                        (LocaleKeys.Dialog_OpenJinx_NatStrict, LocaleKeys.Dialog_OpenJinx_NatStrictTooltip),
                    _ => (LocaleKeys.Dialog_OpenJinx_NatUnknown, LocaleKeys.Dialog_OpenJinx_NatUnknownTooltip),
                };

                NatValue.Text = LocaleManager.Instance[label];
                NatValue.Foreground = Brush.Parse(result.NatColor);
                NatDot.Fill = Brush.Parse(result.NatColor);

                NatHint.Text = LocaleManager.Instance[hint];
                NatHint.IsVisible = true;

                _externalEndpoint = result.ExternalEndpoint ?? "";
                _externalRevealed = false; // re-mask on every fresh check
                ApplyExternalMask();
            }
            finally
            {
                _checking = false;
                CheckButton.IsEnabled = true;
                CheckButton.Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NetworkCheckButton];
            }
        }

        // [OpenPak] Accepts every pending incoming friend request at once.
        private async Task AcceptAll()
        {
            AcceptAllButton.IsEnabled = false;
            try
            {
                if (!OnlineNetworkManager.IsOpenPak)
                {
                    OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
                    int accepted = 0;
                    foreach (OnlineFriendModel req in _requests.ToList())
                    {
                        try
                        {
                            await ExternalNetworkClient.AcceptFriendAsync(kind, req.Pid, req.FriendCode);
                            accepted++;
                        }
                        catch
                        {
                        }
                    }

                    await LoadSocial();
                    ShowStatus(
                        accepted > 0
                            ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_AcceptAllRequestsResultFormat, accepted.ToString())
                            : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AcceptAllRequestsNone],
                        true);
                    return;
                }

                int n = await OnlineApi.AcceptAllRequestsAsync();
                await LoadSocial();
                ShowStatus(
                    n > 0
                        ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_AcceptAllRequestsResultFormat, n.ToString())
                        : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AcceptAllRequestsNone],
                    true);
            }
            finally
            {
                AcceptAllButton.IsEnabled = true;
            }
        }

        // [OpenPak] Renders the external address as a Discord-style spoiler: a grey block hides it
        // until the player clicks. Hidden entirely when the check didn't yield an endpoint.
        private void ApplyExternalMask()
        {
            if (string.IsNullOrEmpty(_externalEndpoint))
            {
                ExternalRow.IsVisible = false;

                return;
            }

            ExternalRow.IsVisible = true;
            ExternalLabel.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ExternalAddressLabel] + ":";
            ExternalValue.Text = _externalEndpoint;

            if (_externalRevealed)
            {
                ExternalReveal.Background = Brushes.Transparent;
                ExternalValue.Opacity = 0.85;
            }
            else
            {
                // Grey block over the address until the player clicks it.
                ExternalReveal.Background = Brush.Parse("#99808080");
                ExternalValue.Opacity = 0;
            }
        }

        private async void CopyCode_Click(object sender, RoutedEventArgs e)
        {
            string code = OnlineNetworkManager.IsOpenPak
                ? OnlineAccount.FriendCode
                : ExternalNetworkClient.ActiveForCurrentNetwork?.FriendCode;
            if (Clipboard is not null && !string.IsNullOrEmpty(code))
            {
                await Clipboard.SetTextAsync(code);
                ShowStatus("Friend code copied.", true);
            }
        }

        private async Task AddFriend()
        {
            string code = AddFriendBox.Text?.Trim();
            if (string.IsNullOrEmpty(code))
            {
                return;
            }

            if (!OnlineNetworkManager.IsOpenPak)
            {
                try
                {
                    await ExternalNetworkClient.AddFriendAsync(OnlineNetworkManager.ActiveNetwork, code);
                    AddFriendBox.Text = "";
                    ShowStatus("Friend request sent.", true);
                    await LoadSocial();
                }
                catch (Exception ex)
                {
                    ShowStatus(ex.Message, false);
                }

                return;
            }

            (bool ok, string message) = await OnlineApi.AddFriendAsync(code);

            ShowStatus(message, ok);

            if (ok)
            {
                AddFriendBox.Text = "";

                await LoadSocial();
            }
        }

        private async void AcceptRequest_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                if (!OnlineNetworkManager.IsOpenPak)
                {
                    try
                    {
                        OnlineFriendModel req = _requests.FirstOrDefault(r => r.Pid == pid);
                        await ExternalNetworkClient.AcceptFriendAsync(OnlineNetworkManager.ActiveNetwork, pid, req?.FriendCode);
                        ShowStatus("Friend request accepted.", true);
                        await LoadSocial();
                    }
                    catch (Exception ex)
                    {
                        ShowStatus(ex.Message, false);
                    }

                    return;
                }

                bool accepted = await OnlineApi.AcceptFriendAsync(pid);
                await LoadSocial();

                if (!accepted)
                {
                    ShowStatus("Could not accept the friend request. Try again later.", false);
                }
            }
        }

        private async void DeclineRequest_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                if (!OnlineNetworkManager.IsOpenPak)
                {
                    try
                    {
                        OnlineFriendModel req = _requests.FirstOrDefault(r => r.Pid == pid);
                        await ExternalNetworkClient.DeclineFriendAsync(OnlineNetworkManager.ActiveNetwork, pid, req?.FriendCode);
                        ShowStatus("Friend request declined.", true);
                        await LoadSocial();
                    }
                    catch (Exception ex)
                    {
                        ShowStatus(ex.Message, false);
                    }

                    return;
                }

                await OnlineApi.DeclineFriendAsync(pid);
                await LoadSocial();
            }
        }

        private async void RemoveFriend_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                if (!OnlineNetworkManager.IsOpenPak)
                {
                    try
                    {
                        OnlineFriendModel friend = _friends.FirstOrDefault(f => f.Pid == pid);
                        await ExternalNetworkClient.RemoveFriendAsync(OnlineNetworkManager.ActiveNetwork, pid, friend?.FriendCode);
                        ShowStatus("Friend removed.", true);
                        await LoadSocial();
                    }
                    catch (Exception ex)
                    {
                        ShowStatus(ex.Message, false);
                    }

                    return;
                }

                await OnlineApi.RemoveFriendAsync(pid);
                await LoadSocial();
            }
        }

        private async void CancelOutgoing_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid } && !OnlineNetworkManager.IsOpenPak)
            {
                try
                {
                    OnlineFriendModel req = _outgoing.FirstOrDefault(r => r.Pid == pid);
                    await ExternalNetworkClient.RemoveFriendAsync(OnlineNetworkManager.ActiveNetwork, pid, req?.FriendCode);
                    ShowStatus("Friend request cancelled.", true);
                    await LoadSocial();
                }
                catch (Exception ex)
                {
                    ShowStatus(ex.Message, false);
                }
            }
        }

        private async void AddRecentPlayer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid } && !OnlineNetworkManager.IsOpenPak)
            {
                try
                {
                    await ExternalNetworkClient.AddFriendAsync(OnlineNetworkManager.ActiveNetwork, null, pid);
                    ShowStatus("Friend request sent.", true);
                    await LoadSocial();
                }
                catch (Exception ex)
                {
                    ShowStatus(ex.Message, false);
                }
            }
        }

        private async void BlockPlayer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid } && !OnlineNetworkManager.IsOpenPak)
            {
                try
                {
                    string code = _friends.FirstOrDefault(f => f.Pid == pid)?.FriendCode
                        ?? _requests.FirstOrDefault(r => r.Pid == pid)?.FriendCode;
                    await ExternalNetworkClient.BlockPlayerAsync(OnlineNetworkManager.ActiveNetwork, pid, code);
                    ShowStatus("Player blocked.", true);
                    await LoadSocial();
                }
                catch (Exception ex)
                {
                    ShowStatus(ex.Message, false);
                }
            }
        }

        private async void UnblockPlayer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid } && !OnlineNetworkManager.IsOpenPak)
            {
                try
                {
                    await ExternalNetworkClient.UnblockPlayerAsync(OnlineNetworkManager.ActiveNetwork, pid);
                    ShowStatus("Player unblocked.", true);
                    await LoadSocial();
                }
                catch (Exception ex)
                {
                    ShowStatus(ex.Message, false);
                }
            }
        }

        private async void Favorite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                // Toggle from the current state; the server persists it and both the emulator and
                // the website read it back from /api/friends, so the star stays in sync everywhere.
                bool newState = _friends.FirstOrDefault(f => f.Pid == pid) is not { Favorite: true };
                await OnlineApi.SetFavoriteAsync(pid, newState);
                await LoadSocial();
            }
        }

        // Friends first: invite rows borrow the sender's picture from the friends list.
        private async Task LoadSocialAndInvites()
        {
            await LoadSocial();
            await GameInvites.RefreshAsync();
            RefreshInvites();
        }

        private void RefreshInvites()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _invites.Clear();
            foreach (OnlineApi.GameInvitation invite in GameInvites.Pending())
            {
                long minutes = Math.Max(1, (invite.ExpiresAt - now + 59) / 60);
                _invites.Add(new GameInviteModel
                {
                    Id = invite.Id,
                    Name = invite.SenderName,
                    Detail = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_GameInviteLeftFormat,
                        GameInvites.GameName(invite.TitleId), minutes),
                    Image = _friends.FirstOrDefault(f => f.Pid == invite.SenderPid)?.Image,
                });
            }

            InvitesPanel.IsVisible = _invites.Count > 0;
        }

        private void AcceptInvite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string id })
            {
                string error = GameInvites.Accept(id);
                if (error != null)
                {
                    ShowStatus(error, false);
                }
                else
                {
                    Close(); // Get out of the game's way while it joins.
                }
            }
        }

        private void DeclineInvite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string id })
            {
                GameInvites.Decline(id);
            }
        }

        private void ShowStatus(string text, bool ok)
        {
            StatusText.Text = text;
            StatusText.Foreground = Brush.Parse(ok ? "#3EE8C8" : "#E8333E");
            StatusText.IsVisible = !string.IsNullOrEmpty(text);
        }
    }
}
