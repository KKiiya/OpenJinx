using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using FluentAvalonia.UI.Controls;
using Ryujinx.Ava;
using Ryujinx.Ava.Common;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.Systems.Configuration;
using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Ava.UI.Views.Main;
using Ryujinx.Ava.UI.Controls;
using Ryujinx.Ava.UI.Helpers;
using Ryujinx.Ava.UI.Models;
using Ryujinx.Ava.UI.ViewModels;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Helper;
using Ryujinx.Common.Network;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AccAccountManager = Ryujinx.HLE.HOS.Services.Account.Acc.AccountManager;
using AccUserProfile = Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile;
using System.Net;

namespace Ryujinx.Ava.UI.Views.Settings
{
    public partial class SettingsOnlineView : RyujinxControl<SettingsViewModel>
    {
        private readonly ObservableCollection<OnlineFriendModel> _friends = [];
        private readonly ObservableCollection<OnlineFriendModel> _requests = [];
        private readonly ObservableCollection<HistoryModel> _history = [];
        private bool _loaded;
        private bool _suppressNetworkSelection;
        private CancellationTokenSource _externalSignInCts;

        public SettingsOnlineView()
        {
            InitializeComponent();

            FriendsList.ItemsSource = _friends;
            RequestsList.ItemsSource = _requests;
            HistoryList.ItemsSource = _history;

            // In-game notifications toggle: reflects the persisted flag; saves immediately on change.
            NotificationsToggle.IsChecked = NotificationSettings.Enabled;

            OpenSiteButton.Click += (_, _) => TryOpenSite("/register");
            SignInButton.Click += async (_, _) => await SignInFromSettings();
            OpenPakAddAccountButton.Click += async (_, _) => await SignInFromSettings();
            OpenPakSwitchAccountButton.Click += async (_, _) =>
            {
                await Ryujinx.Ava.UI.Windows.AccountPicker.Pick(TopLevel.GetTopLevel(this) as Window, allowAdd: false);
                Refresh();
            };
            OpenPakSignOutButton.Click += (_, _) =>
            {
                OnlineAccount.Clear();
                Refresh();
            };

            ChangePseudoButton.Click += async (_, _) => await ChangeNickname();
            ChangePpButton.Click += async (_, _) => await ChangeProfileImage();
            AddFriendButton.Click += async (_, _) => await AddFriend();
            AcceptAllButton.Click += async (_, _) => await AcceptAll();

            NetworkProviderCombo.SelectionChanged += NetworkProviderCombo_SelectionChanged;
            ExternalSignInButton.Click += async (_, _) => await SignInExternalAsync();
            ExternalAddAccountButton.Click += async (_, _) => await SignInExternalAsync();
            ExternalSwitchAccountButton.Click += async (_, _) =>
            {
                await Ryujinx.Ava.UI.Windows.AccountPicker.Pick(TopLevel.GetTopLevel(this) as Window, allowAdd: false);
                Refresh();
            };
            ExternalCancelSignInButton.Click += (_, _) => _externalSignInCts?.Cancel();
            ExternalSignOutButton.Click += async (_, _) => await SignOutExternalAsync();
            ExternalAddFriendButton.Click += async (_, _) => await AddExternalFriendAsync();
            ExternalRefreshStatusButton.Click += async (_, _) => await LoadExternalStatusAsync(OnlineNetworkManager.ActiveNetwork);
            ExternalRefreshSavesButton.Click += async (_, _) => await LoadExternalCloudSavesAsync(OnlineNetworkManager.ActiveNetwork);

            SyncNetworkSelector();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);

            bool gameRunning = OnlineNetworkManager.IsGameRunning || RyujinxApp.MainWindow?.ViewModel?.IsGameRunning == true;
            if (!gameRunning && OnlineAccount.Count > 1)
            {
                _loaded = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                {
                    await Ryujinx.Ava.UI.Windows.AccountPicker.EnsureChosen(TopLevel.GetTopLevel(this) as Window);
                    Refresh();
                });

                return;
            }

            if (_loaded)
            {
                return;
            }

            _loaded = true;
            Refresh();
        }

        private void SyncNetworkSelector()
        {
            _suppressNetworkSelection = true;
            try
            {
                OnlineNetworkKind active = OnlineNetworkManager.ActiveNetwork;
                NetworkProviderCombo.SelectedIndex = active switch
                {
                    OnlineNetworkKind.Rustendo => 1,
                    OnlineNetworkKind.Pando => 2,
                    OnlineNetworkKind.LinkSol => 3,
                    _ => 0,
                };

                Color badgeColor = Color.Parse(OnlineNetworkManager.BadgeHexColor(active));
                ActiveNetworkBadge.Background = new SolidColorBrush(Color.FromArgb(0x33, badgeColor.R, badgeColor.G, badgeColor.B));
                ActiveNetworkBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, badgeColor.R, badgeColor.G, badgeColor.B));
                ActiveNetworkBadgeText.Foreground = new SolidColorBrush(badgeColor);
                ActiveNetworkBadgeText.Text = OnlineNetworkManager.DisplayName(active);

                bool gameRunning = OnlineNetworkManager.IsGameRunning || RyujinxApp.MainWindow?.ViewModel?.IsGameRunning == true;
                NetworkProviderCombo.IsEnabled = !gameRunning;
                ToolTip.SetTip(NetworkProviderCombo, gameRunning ? "Stop the running game before switching online networks." : null);
            }
            finally
            {
                _suppressNetworkSelection = false;
            }
        }

        private void NetworkProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressNetworkSelection)
            {
                return;
            }

            if (OnlineNetworkManager.IsGameRunning || RyujinxApp.MainWindow?.ViewModel?.IsGameRunning == true)
            {
                SyncNetworkSelector();
                return;
            }

            OnlineNetworkKind selected = NetworkProviderCombo.SelectedIndex switch
            {
                1 => OnlineNetworkKind.Rustendo,
                2 => OnlineNetworkKind.Pando,
                3 => OnlineNetworkKind.LinkSol,
                _ => OnlineNetworkKind.OpenPak,
            };

            OnlineNetworkManager.SetActiveNetwork(selected);
            SyncNetworkSelector();
            Refresh();
        }

        private void Refresh()
        {
            SyncNetworkSelector();

            if (!OnlineNetworkManager.IsOpenPak)
            {
                NotLinkedPanel.IsVisible = false;
                LinkedPanel.IsVisible = false;
                ExternalNetworkPanel.IsVisible = true;
                RefreshExternalPanel(OnlineNetworkManager.ActiveNetwork);
                return;
            }

            ExternalNetworkPanel.IsVisible = false;

            bool linked = OnlineAccount.IsLinked;
            NotLinkedPanel.IsVisible = !linked;
            LinkedPanel.IsVisible = linked;

            if (!linked)
            {
                GuestExplainText.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GuestProfileExplain];
                SignInButton.Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogSignInButton];
                OpenSiteButton.Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GuestRegisterFullAccount];
                return;
            }

            UsernameText.Text = OnlineAccount.Username;
            FriendCodeText.Text = OnlineAccount.FriendCode;
            PidText.Text = "PID " + OnlineAccount.Pid;
            PseudoBox.Text = OnlineAccount.Username;
            bool gameRunning = OnlineNetworkManager.IsGameRunning || RyujinxApp.MainWindow?.ViewModel?.IsGameRunning == true;
            OpenPakSwitchAccountButton.IsVisible = OnlineAccount.Count + ExternalNetworkClient.GetAllAccounts().Count > 1;
            OpenPakAddAccountButton.IsEnabled = !gameRunning;
            OpenPakSwitchAccountButton.IsEnabled = !gameRunning;
            OpenPakSignOutButton.IsEnabled = !gameRunning;
            string lockTip = gameRunning ? "Stop the running game before changing accounts." : null;
            ToolTip.SetTip(OpenPakAddAccountButton, lockTip);
            ToolTip.SetTip(OpenPakSwitchAccountButton, lockTip);
            ToolTip.SetTip(OpenPakSignOutButton, lockTip);

            try
            {
                AccUserProfile prof = FindBoundProfile(RyujinxApp.MainWindow?.AccountManager);
                if (prof?.Image is { Length: > 0 })
                {
                    PpImage.Source = new Bitmap(new MemoryStream(prof.Image));
                }
            }
            catch { /* ignore */ }

            _ = PullAccountProfile();

            _ = LoadSocial();
            _ = LoadHistory();
        }

        private void RefreshExternalPanel(OnlineNetworkKind kind)
        {
            string displayName = OnlineNetworkManager.DisplayName(kind);
            string serverUrl = OnlineNetworkManager.DefaultServerUrl(kind);

            ExternalAccountRecord account = ExternalNetworkClient.GetActiveAccount(kind);
            bool signedIn = account != null;

            ExternalNotLinkedPanel.IsVisible = !signedIn;
            ExternalLinkedPanel.IsVisible = signedIn;
            ExternalStatusText.IsVisible = false;

            if (!signedIn)
            {
                ExternalExplainText.Text = kind == OnlineNetworkKind.LinkSol
                    ? $"Sign in with your LinkSol account (Splatoon 3 community) on {serverUrl}."
                    : $"Sign in with your {displayName} account to play online and use friends on {serverUrl}.";
                ExternalSignInButton.Content = kind == OnlineNetworkKind.LinkSol
                    ? "Sign in to LinkSol"
                    : (kind == OnlineNetworkKind.Pando && !ExternalNetworkClient.HasPandoOAuthClientId)
                        ? "Sign in to Pando"
                        : "Sign in with Browser";
            }
            else
            {
                Color accent = Color.Parse(OnlineNetworkManager.BadgeHexColor(kind));
                ExternalAccountBadge.Background = new SolidColorBrush(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
                ExternalAccountBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, accent.R, accent.G, accent.B));
                ExternalAccountBadge.BorderThickness = new Thickness(1);
                ExternalAccountBadgeText.Foreground = new SolidColorBrush(accent);
                ExternalAccountBadgeText.Text = displayName;

                ExternalUsernameText.Text = account.Username;
                ExternalFriendCodeText.Text = account.FriendCode;
                ExternalFriendCodeText.IsVisible = !string.IsNullOrWhiteSpace(account.FriendCode);
                ExternalPidText.Text = $"PID {account.Pid}";
                ExternalServerInfoText.Text = account.Server;
                bool gameRunning = OnlineNetworkManager.IsGameRunning || RyujinxApp.MainWindow?.ViewModel?.IsGameRunning == true;
                ExternalSwitchAccountButton.IsVisible = OnlineAccount.Count + ExternalNetworkClient.GetAllAccounts().Count > 1;
                ExternalAddAccountButton.IsEnabled = !gameRunning;
                ExternalSwitchAccountButton.IsEnabled = !gameRunning;
                ExternalSignOutButton.IsEnabled = !gameRunning;
                string lockTip = gameRunning ? "Stop the running game before changing accounts." : null;
                ToolTip.SetTip(ExternalAddAccountButton, lockTip);
                ToolTip.SetTip(ExternalSwitchAccountButton, lockTip);
                ToolTip.SetTip(ExternalSignOutButton, lockTip);

                ExternalPpImage.Source = null;
                try
                {
                    if (!string.IsNullOrEmpty(account.LinkedUid))
                    {
                        AccUserProfile extProf = RyujinxApp.MainWindow?.AccountManager?.GetAllUsers()
                            .FirstOrDefault(u => string.Equals(u.UserId.ToString(), account.LinkedUid, StringComparison.OrdinalIgnoreCase));
                        if (extProf?.Image is { Length: > 0 })
                        {
                            ExternalPpImage.Source = new Bitmap(new MemoryStream(extProf.Image));
                        }
                    }
                }
                catch
                {
                }

                _ = LoadExternalAvatarAsync(account);
                _ = LoadExternalFriendsAsync(kind);
                _ = LoadExternalCloudSavesAsync(kind);
            }

            _ = LoadExternalStatusAsync(kind);
        }

        private async Task LoadExternalAvatarAsync(ExternalAccountRecord account)
        {
            try
            {
                byte[] bytes = await ExternalNetworkClient.DownloadAvatarAsync(account);
                if (bytes is { Length: > 0 })
                {
                    ExternalPpImage.Source = new Bitmap(new MemoryStream(bytes));

                    if (!string.IsNullOrEmpty(account.LinkedUid))
                    {
                        var am = RyujinxApp.MainWindow?.AccountManager;
                        var linkedProfile = am?.GetAllUsers().FirstOrDefault(u =>
                            string.Equals(u.UserId.ToString(), account.LinkedUid, StringComparison.OrdinalIgnoreCase));
                        if (linkedProfile != null)
                        {
                            am.SetUserImage(linkedProfile.UserId, bytes);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private async Task SignInExternalAsync()
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            if (kind == OnlineNetworkKind.OpenPak)
            {
                return;
            }

            if (kind == OnlineNetworkKind.LinkSol)
            {
                await SignInLinkSolFromSettingsAsync();
                return;
            }

            if (kind == OnlineNetworkKind.Pando && !ExternalNetworkClient.HasPandoOAuthClientId)
            {
                await SignInPandoFromSettingsAsync();
                return;
            }

            _externalSignInCts?.Cancel();
            _externalSignInCts = new CancellationTokenSource();

            ExternalSignInButton.IsEnabled = false;
            ExternalCancelSignInButton.IsVisible = true;
            ShowExternalStatus($"Waiting for {OnlineNetworkManager.DisplayName(kind)} sign-in in your browser...", isError: false);

            try
            {
                ExternalAccountRecord record = await ExternalNetworkClient.SignInWithBrowserAsync(
                    kind,
                    OnlineNetworkManager.DefaultServerUrl(kind),
                    url => OpenHelper.OpenUrl(url),
                    _externalSignInCts.Token);

                await MainMenuBarView.BindExternalAccountProfileAsync(RyujinxApp.MainWindow?.AccountManager, record);

                RefreshExternalPanel(kind);
                ShowExternalStatus($"Signed in as {record.Username} ({OnlineNetworkManager.DisplayName(kind)}).", isError: false);
            }
            catch (OperationCanceledException)
            {
                ShowExternalStatus("Sign-in cancelled.", isError: false);
            }
            catch (Exception ex)
            {
                ShowExternalStatus(ex.Message, isError: true);
            }
            finally
            {
                ExternalSignInButton.IsEnabled = true;
                ExternalCancelSignInButton.IsVisible = false;
            }
        }

        private async Task SignOutExternalAsync()
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            if (kind == OnlineNetworkKind.OpenPak)
            {
                return;
            }

            await ExternalNetworkClient.SignOutAsync(kind);
            RefreshExternalPanel(kind);
            ShowExternalStatus($"Signed out of {OnlineNetworkManager.DisplayName(kind)}.", isError: false);
        }

        private async Task AddExternalFriendAsync()
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            string code = ExternalFriendCodeBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                return;
            }

            try
            {
                await ExternalNetworkClient.AddFriendAsync(kind, code);
                ExternalFriendCodeBox.Text = string.Empty;
                ShowExternalStatus("Friend request sent.", isError: false);
                await LoadExternalFriendsAsync(kind);
            }
            catch (Exception ex)
            {
                ShowExternalStatus(ex.Message, isError: true);
            }
        }

        private static Control BuildAvatarThumb(byte[] bytes)
        {
            Image img = new() { Stretch = Stretch.UniformToFill };
            if (bytes is { Length: > 0 })
            {
                try
                {
                    img.Source = new Bitmap(new MemoryStream(bytes));
                }
                catch
                {
                }
            }

            return new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.Parse("#33000000")),
                Child = img,
            };
        }

        private async Task LoadExternalFriendsAsync(OnlineNetworkKind kind)
        {
            ExternalFriendsListPanel.Children.Clear();
            ExternalRecentListPanel.Children.Clear();
            ExternalBlockedListPanel.Children.Clear();
            ExternalRecentSection.IsVisible = false;
            ExternalBlockedSection.IsVisible = false;

            bool isRustendo = kind == OnlineNetworkKind.Rustendo;
            string server = ExternalNetworkClient.GetActiveAccount(kind)?.Server ?? OnlineNetworkManager.DefaultServerUrl(kind);

            try
            {
                List<ExternalFriendEntry> list = await ExternalNetworkClient.GetFriendsAsync(kind);
                byte[][] avatars = list.Count > 0
                    ? await Task.WhenAll(list.Select(f => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, f.AvatarUrl)))
                    : [];

                ExternalFriendsListPanel.Children.Clear();
                if (list.Count == 0)
                {
                    ExternalFriendsListPanel.Children.Add(new TextBlock { Text = "No friends yet.", Opacity = 0.6 });
                }
                else
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        ExternalFriendEntry friend = list[i];
                        string statusText = friend.Status switch
                        {
                            ExternalFriendStatus.Online => string.IsNullOrEmpty(friend.PlayingGame)
                                ? "Online"
                                : string.IsNullOrEmpty(friend.PresenceDescription)
                                    ? $"Playing {friend.PlayingGame}"
                                    : $"Playing {friend.PlayingGame} — {friend.PresenceDescription}",
                            ExternalFriendStatus.IncomingRequest => "Incoming friend request",
                            ExternalFriendStatus.OutgoingRequest => "Friend request sent",
                            _ => "Offline",
                        };

                        Grid row = new()
                        {
                            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                            ColumnSpacing = 10,
                            Margin = new Thickness(0, 2),
                        };

                        Control thumb = BuildAvatarThumb(avatars[i]);
                        Grid.SetColumn(thumb, 0);
                        row.Children.Add(thumb);

                        StackPanel info = new()
                        {
                            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                            Spacing = 1,
                        };
                        info.Children.Add(new TextBlock { Text = friend.Username, FontWeight = FontWeight.SemiBold, FontSize = 13 });
                        info.Children.Add(new TextBlock { Text = statusText, FontSize = 11, Opacity = 0.75 });
                        if (!string.IsNullOrEmpty(friend.FriendCode))
                        {
                            info.Children.Add(new TextBlock { Text = friend.FriendCode, FontSize = 10, Opacity = 0.5 });
                        }

                        Grid.SetColumn(info, 1);
                        row.Children.Add(info);

                        StackPanel actions = new()
                        {
                            Orientation = Avalonia.Layout.Orientation.Horizontal,
                            Spacing = 6,
                            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        };

                        if (friend.Status == ExternalFriendStatus.IncomingRequest)
                        {
                            Button acceptBtn = new() { Content = "Accept" };
                            acceptBtn.Click += async (_, _) =>
                            {
                                try
                                {
                                    await ExternalNetworkClient.AcceptFriendAsync(kind, friend.Pid, friend.FriendCode);
                                    ShowExternalStatus($"Accepted {friend.Username}.", isError: false);
                                    await LoadExternalFriendsAsync(kind);
                                }
                                catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                            };
                            Button declineBtn = new() { Content = "Decline" };
                            declineBtn.Click += async (_, _) =>
                            {
                                try
                                {
                                    await ExternalNetworkClient.DeclineFriendAsync(kind, friend.Pid, friend.FriendCode);
                                    ShowExternalStatus($"Declined {friend.Username}.", isError: false);
                                    await LoadExternalFriendsAsync(kind);
                                }
                                catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                            };
                            actions.Children.Add(acceptBtn);
                            actions.Children.Add(declineBtn);
                        }
                        else if (friend.Status == ExternalFriendStatus.OutgoingRequest)
                        {
                            Button cancelBtn = new() { Content = "Cancel" };
                            cancelBtn.Click += async (_, _) =>
                            {
                                try
                                {
                                    await ExternalNetworkClient.RemoveFriendAsync(kind, friend.Pid, friend.FriendCode);
                                    ShowExternalStatus($"Cancelled request to {friend.Username}.", isError: false);
                                    await LoadExternalFriendsAsync(kind);
                                }
                                catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                            };
                            actions.Children.Add(cancelBtn);
                        }
                        else
                        {
                            if (isRustendo)
                            {
                                Button blockBtn = new() { Content = "Block" };
                                blockBtn.Click += async (_, _) =>
                                {
                                    try
                                    {
                                        await ExternalNetworkClient.BlockPlayerAsync(kind, friend.Pid, friend.FriendCode);
                                        ShowExternalStatus($"Blocked {friend.Username}.", isError: false);
                                        await LoadExternalFriendsAsync(kind);
                                    }
                                    catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                                };
                                actions.Children.Add(blockBtn);
                            }

                            Button removeBtn = new() { Content = "Remove" };
                            removeBtn.Click += async (_, _) =>
                            {
                                try
                                {
                                    await ExternalNetworkClient.RemoveFriendAsync(kind, friend.Pid, friend.FriendCode);
                                    ShowExternalStatus($"Removed {friend.Username}.", isError: false);
                                    await LoadExternalFriendsAsync(kind);
                                }
                                catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                            };
                            actions.Children.Add(removeBtn);
                        }

                        Grid.SetColumn(actions, 2);
                        row.Children.Add(actions);

                        ExternalFriendsListPanel.Children.Add(row);
                    }
                }

                if (isRustendo)
                {
                    try
                    {
                        List<ExternalRecentPlayer> recent = await ExternalNetworkClient.GetRecentPlayersAsync(kind);
                        if (recent.Count > 0)
                        {
                            byte[][] recentAvatars = await Task.WhenAll(recent.Select(r => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, r.AvatarUrl)));
                            ExternalRecentListPanel.Children.Clear();
                            ExternalRecentSection.IsVisible = true;
                            for (int i = 0; i < recent.Count; i++)
                            {
                                ExternalRecentPlayer r = recent[i];
                                string metStr = r.MetUnixSeconds > 0
                                    ? DateTimeOffset.FromUnixTimeSeconds(r.MetUnixSeconds).ToLocalTime().ToString("g")
                                    : string.Empty;
                                string game = !string.IsNullOrEmpty(r.TitleId)
                                    ? (OnlineGameNames.Resolve(r.TitleId) ?? r.GameName)
                                    : r.GameName;

                                Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
                                Control thumb = BuildAvatarThumb(recentAvatars[i]);
                                Grid.SetColumn(thumb, 0);
                                row.Children.Add(thumb);

                                StackPanel info = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                                info.Children.Add(new TextBlock { Text = r.Username, FontWeight = FontWeight.SemiBold, FontSize = 13 });
                                info.Children.Add(new TextBlock
                                {
                                    Text = string.Join(" · ", new[] { game, metStr }.Where(s => !string.IsNullOrWhiteSpace(s))),
                                    FontSize = 11,
                                    Opacity = 0.7,
                                });
                                Grid.SetColumn(info, 1);
                                row.Children.Add(info);

                                StackPanel actions = new()
                                {
                                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                                    Spacing = 6,
                                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                                };
                                Button addBtn = new() { Content = "Add" };
                                addBtn.Click += async (_, _) =>
                                {
                                    try
                                    {
                                        await ExternalNetworkClient.AddFriendAsync(kind, null, r.Pid);
                                        ShowExternalStatus($"Sent request to {r.Username}.", isError: false);
                                        await LoadExternalFriendsAsync(kind);
                                    }
                                    catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                                };
                                Button blockBtn = new() { Content = "Block" };
                                blockBtn.Click += async (_, _) =>
                                {
                                    try
                                    {
                                        await ExternalNetworkClient.BlockPlayerAsync(kind, r.Pid);
                                        ShowExternalStatus($"Blocked {r.Username}.", isError: false);
                                        await LoadExternalFriendsAsync(kind);
                                    }
                                    catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                                };
                                actions.Children.Add(addBtn);
                                actions.Children.Add(blockBtn);
                                Grid.SetColumn(actions, 2);
                                row.Children.Add(actions);

                                ExternalRecentListPanel.Children.Add(row);
                            }
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        List<ExternalBlockedPlayer> blocked = await ExternalNetworkClient.GetBlockedPlayersAsync(kind);
                        if (blocked.Count > 0)
                        {
                            byte[][] blockedAvatars = await Task.WhenAll(blocked.Select(b => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, b.AvatarUrl)));
                            ExternalBlockedListPanel.Children.Clear();
                            ExternalBlockedSection.IsVisible = true;
                            for (int i = 0; i < blocked.Count; i++)
                            {
                                ExternalBlockedPlayer b = blocked[i];
                                Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
                                Control thumb = BuildAvatarThumb(blockedAvatars[i]);
                                Grid.SetColumn(thumb, 0);
                                row.Children.Add(thumb);

                                StackPanel info = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                                info.Children.Add(new TextBlock { Text = b.Username, FontWeight = FontWeight.SemiBold, FontSize = 13 });
                                info.Children.Add(new TextBlock { Text = $"PID {b.Pid}", FontSize = 11, Opacity = 0.6 });
                                Grid.SetColumn(info, 1);
                                row.Children.Add(info);

                                Button unblockBtn = new() { Content = "Unblock", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                                unblockBtn.Click += async (_, _) =>
                                {
                                    try
                                    {
                                        await ExternalNetworkClient.UnblockPlayerAsync(kind, b.Pid);
                                        ShowExternalStatus($"Unblocked {b.Username}.", isError: false);
                                        await LoadExternalFriendsAsync(kind);
                                    }
                                    catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                                };
                                Grid.SetColumn(unblockBtn, 2);
                                row.Children.Add(unblockBtn);

                                ExternalBlockedListPanel.Children.Add(row);
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                ExternalFriendsListPanel.Children.Add(new TextBlock { Text = $"Could not load friends: {ex.Message}", Opacity = 0.7 });
            }
        }

        private async Task LoadExternalCloudSavesAsync(OnlineNetworkKind kind)
        {
            ExternalCloudSavesListPanel.Children.Clear();
            if (kind != OnlineNetworkKind.Rustendo || !ExternalNetworkClient.IsActiveNetworkSignedIn)
            {
                ExternalCloudSavesSection.IsVisible = false;
                return;
            }

            ExternalCloudSavesSection.IsVisible = true;
            try
            {
                List<ExternalCloudSaveInfo> saves = await ExternalNetworkClient.ListCloudSavesAsync(kind);
                if (saves.Count == 0)
                {
                    ExternalCloudSavesListPanel.Children.Add(new TextBlock { Text = "No cloud saves uploaded yet. Right-click a game to upload or download.", Opacity = 0.6, TextWrapping = TextWrapping.Wrap });
                    return;
                }

                foreach (ExternalCloudSaveInfo save in saves.OrderByDescending(s => s.ModifiedUnixSeconds))
                {
                    string name = OnlineGameNames.Resolve(save.ApplicationId) ?? save.ApplicationId.ToUpperInvariant();
                    string sizeText = save.Size >= 1024 * 1024
                        ? $"{save.Size / (1024.0 * 1024.0):0.00} MB"
                        : $"{save.Size / 1024.0:0.0} KB";
                    string modText = save.ModifiedUnixSeconds > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(save.ModifiedUnixSeconds).ToLocalTime().ToString("g")
                        : string.Empty;

                    Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
                    StackPanel info = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    info.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = 13 });
                    info.Children.Add(new TextBlock
                    {
                        Text = string.Join(" · ", new[] { save.ApplicationId.ToUpperInvariant(), sizeText, modText }.Where(s => !string.IsNullOrWhiteSpace(s))),
                        FontSize = 11,
                        Opacity = 0.65,
                    });
                    Grid.SetColumn(info, 0);
                    row.Children.Add(info);

                    Button deleteBtn = new() { Content = "Delete", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    deleteBtn.Click += async (_, _) =>
                    {
                        try
                        {
                            await ExternalNetworkClient.DeleteCloudSaveAsync(kind, save.ApplicationId);
                            ShowExternalStatus($"Deleted cloud save for {name}.", isError: false);
                            await LoadExternalCloudSavesAsync(kind);
                        }
                        catch (Exception ex) { ShowExternalStatus(ex.Message, isError: true); }
                    };
                    Grid.SetColumn(deleteBtn, 1);
                    row.Children.Add(deleteBtn);

                    ExternalCloudSavesListPanel.Children.Add(row);
                }
            }
            catch (Exception ex)
            {
                ExternalCloudSavesListPanel.Children.Add(new TextBlock { Text = $"Could not load cloud saves: {ex.Message}", Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            }
        }

        private async Task SignInPandoFromSettingsAsync()
        {
            TextBox emailBox = new() { PlaceholderText = "you@example.com", Width = 360 };
            TextBox passwordBox = new() { PlaceholderText = "Password", PasswordChar = '*', Width = 360 };
            Button discordBtn = new() { Content = "Continue with Discord (Browser)", Width = 360 };
            TextBox tokenBox = new() { PlaceholderText = "Or paste Pando session_token / #discord=... URL", Width = 360 };
            TextBlock status = new() { Text = "", TextWrapping = TextWrapping.Wrap, MaxWidth = 360, IsVisible = false };

            discordBtn.Click += async (_, _) =>
            {
                discordBtn.IsEnabled = false;
                status.IsVisible = true;
                status.Foreground = Brushes.Gray;
                status.Text = "Opening Pando Discord sign-in in your browser...";

                try
                {
                    string url = await ExternalNetworkClient.GetPandoDiscordAuthUrlAsync();
                    OpenHelper.OpenUrl(url);
                    status.Text = "After signing in with Discord on pandoproject.net, paste your session_token (Local Storage -> session_token) below and click Sign in.";
                }
                catch (Exception ex)
                {
                    status.Foreground = Brushes.IndianRed;
                    status.Text = ex.Message;
                }
                finally
                {
                    discordBtn.IsEnabled = true;
                }
            };

            StackPanel content = new()
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Sign in with your Pando Project account (email/password or Discord).", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                    emailBox,
                    passwordBox,
                    new TextBlock { Text = "Or sign in with Discord:", Opacity = 0.75, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) },
                    discordBtn,
                    tokenBox,
                    status,
                },
            };

            FAContentDialog dialog = new()
            {
                Title = "Pando Account",
                Content = content,
                PrimaryButtonText = "Sign in",
                CloseButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogCloseButton],
                DefaultButton = FAContentDialogButton.Primary,
            };

            dialog.PrimaryButtonClick += async (sender, args) =>
            {
                var deferral = args.GetDeferral();
                args.Cancel = true;
                sender.IsPrimaryButtonEnabled = false;
                status.IsVisible = true;
                status.Foreground = Brushes.Gray;
                status.Text = "Signing in to Pando...";

                try
                {
                    ExternalAccountRecord record = !string.IsNullOrWhiteSpace(tokenBox.Text)
                        ? await ExternalNetworkClient.SignInPandoWithTokenOrTicketAsync(tokenBox.Text, CancellationToken.None)
                        : await ExternalNetworkClient.SignInWithCredentialsAsync(
                            OnlineNetworkKind.Pando,
                            emailBox.Text,
                            passwordBox.Text,
                            CancellationToken.None);

                    await MainMenuBarView.BindExternalAccountProfileAsync(RyujinxApp.MainWindow?.AccountManager, record);
                    args.Cancel = false;
                }
                catch (Exception ex)
                {
                    status.Foreground = Brushes.IndianRed;
                    status.Text = ex.Message;
                }
                finally
                {
                    sender.IsPrimaryButtonEnabled = true;
                    deferral.Complete();
                }
            };

            await ContentDialogHelper.ShowAsync(dialog);
            RefreshExternalPanel(OnlineNetworkKind.Pando);
        }

        private async Task SignInLinkSolFromSettingsAsync()
        {
            TextBox usernameBox = new() { PlaceholderText = "LinkSol username", Width = 360 };
            TextBox passwordBox = new() { PlaceholderText = "Password", PasswordChar = '*', Width = 360 };
            Button registerBtn = new() { Content = "Create an account on linksol.doughston.dev", Width = 360 };
            TextBlock status = new() { Text = "", TextWrapping = TextWrapping.Wrap, MaxWidth = 360, IsVisible = false };

            registerBtn.Click += (_, _) =>
            {
                try { OpenHelper.OpenUrl("https://linksol.doughston.dev/"); } catch { }
            };

            StackPanel content = new()
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Sign in with your LinkSol account (Splatoon 3 community).", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                    usernameBox,
                    passwordBox,
                    registerBtn,
                    status,
                },
            };

            FAContentDialog dialog = new()
            {
                Title = "LinkSol Account",
                Content = content,
                PrimaryButtonText = "Sign in",
                CloseButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogCloseButton],
                DefaultButton = FAContentDialogButton.Primary,
            };

            dialog.PrimaryButtonClick += async (sender, args) =>
            {
                var deferral = args.GetDeferral();
                args.Cancel = true;
                sender.IsPrimaryButtonEnabled = false;
                status.IsVisible = true;
                status.Foreground = Brushes.Gray;
                status.Text = "Signing in to LinkSol...";

                try
                {
                    ExternalAccountRecord record = await ExternalNetworkClient.SignInWithCredentialsAsync(
                        OnlineNetworkKind.LinkSol,
                        usernameBox.Text,
                        passwordBox.Text,
                        CancellationToken.None);

                    await MainMenuBarView.BindExternalAccountProfileAsync(RyujinxApp.MainWindow?.AccountManager, record);
                    args.Cancel = false;
                }
                catch (Exception ex)
                {
                    status.Foreground = Brushes.IndianRed;
                    status.Text = ex.Message;
                }
                finally
                {
                    sender.IsPrimaryButtonEnabled = true;
                    deferral.Complete();
                }
            };

            await ContentDialogHelper.ShowAsync(dialog);
            RefreshExternalPanel(OnlineNetworkKind.LinkSol);
        }

        private async Task LoadExternalStatusAsync(OnlineNetworkKind kind)
        {
            ExternalServiceStatusPanel.Children.Clear();
            if (kind == OnlineNetworkKind.Pando)
            {
                try
                {
                    using System.Net.Http.HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenJinx");
                    using var resp = await http.GetAsync("https://pandoproject.net/api/health");
                    bool ok = resp.IsSuccessStatusCode;
                    ExternalServiceStatusPanel.Children.Add(new TextBlock
                    {
                        Text = ok ? "Pando Project: operational" : $"Pando Project: HTTP {(int)resp.StatusCode}",
                        Foreground = ok ? new SolidColorBrush(Color.Parse("#33E86B")) : Brushes.IndianRed,
                        FontSize = 12,
                    });
                }
                catch (Exception ex)
                {
                    ExternalServiceStatusPanel.Children.Add(new TextBlock { Text = $"Status unavailable: {ex.Message}", Opacity = 0.6, FontSize = 12 });
                }

                return;
            }

            try
            {
                List<ExternalServiceStatus> services = await ExternalNetworkClient.GetServerStatusAsync(kind);
                if (services.Count == 0)
                {
                    ExternalServiceStatusPanel.Children.Add(new TextBlock { Text = "No status reported.", Opacity = 0.6 });
                    return;
                }

                foreach (ExternalServiceStatus svc in services)
                {
                    IBrush color = svc.State?.ToLowerInvariant() switch
                    {
                        "operational" => new SolidColorBrush(Color.Parse("#33E86B")),
                        "degraded" => new SolidColorBrush(Color.Parse("#F59E0B")),
                        _ => Brushes.IndianRed,
                    };

                    ExternalServiceStatusPanel.Children.Add(new TextBlock
                    {
                        Text = $"{svc.Name}: {svc.State}",
                        Foreground = color,
                        FontSize = 12,
                    });
                }
            }
            catch (Exception ex)
            {
                ExternalServiceStatusPanel.Children.Add(new TextBlock { Text = $"Status unavailable: {ex.Message}", Opacity = 0.6, FontSize = 12 });
            }
        }

        private void ShowExternalStatus(string message, bool isError)
        {
            ExternalStatusText.Text = message;
            ExternalStatusText.Foreground = isError ? Brushes.IndianRed : new SolidColorBrush(Color.Parse("#3EE8C8"));
            ExternalStatusText.IsVisible = !string.IsNullOrWhiteSpace(message);
        }

        private async Task PullAccountProfile()
        {
            try
            {
                (string name, byte[] image) = await OnlineApi.GetProfileSyncAsync();
                var am = RyujinxApp.MainWindow?.AccountManager;
                AccUserProfile prof = FindBoundProfile(am);

                // Show what the account says FIRST, and unconditionally. This used to return early
                // when no local profile matched the bound uuid, which threw away the name and
                // uuid showed a blank avatar while the website showed the real one.
                if (!string.IsNullOrEmpty(name))
                {
                    UsernameText.Text = name;
                    OnlineAccount.Save(OnlineAccount.Pid, name, OnlineAccount.FriendCode, OnlineAccount.NexToken, isGuest: OnlineAccount.IsGuest);
                }

                if (image is { Length: > 0 })
                {
                    PpImage.Source = new Bitmap(new MemoryStream(image));
                }

                // Mirroring onto the local Switch profile is a bonus, not a prerequisite: it only
                // applies when this install actually has the linked profile.
                if (am == null || prof == null)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(name))
                {
                    am.SetUserName(prof.UserId, name);
                }

                if (image is { Length: > 0 })
                {
                    am.SetUserImage(prof.UserId, image);
                }
            }
            catch { /* best effort */ }
        }

        private void NotificationsToggle_Changed(object sender, RoutedEventArgs e)
        {
            NotificationSettings.Enabled = NotificationsToggle.IsChecked == true;
        }

        private async Task LoadSocial()
        {
            (List<OnlineApi.Friend> friends, List<OnlineApi.Friend> requests) = await OnlineApi.GetSocialAsync();

            Fill(_friends, friends);
            Fill(_requests, requests);

            NoFriendsText.IsVisible = _friends.Count == 0;
            RequestsPanel.IsVisible = _requests.Count > 0;

            FriendsCountText.Text = _friends.Count > 0
                ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_FriendsOnlineTotalFormat, _friends.Count(f => f.IsOnline), _friends.Count)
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
                });
            }
        }

        private async Task LoadHistory()
        {
            List<OnlineApi.HistoryItem> merged = await OnlineApi.SyncHistoryAsync(HistorySync.CollectLocalHistory());

            ApplyAccountTimeToLibrary(merged);

            _history.Clear();
            foreach (OnlineApi.HistoryItem h in merged)
            {
                _history.Add(HistoryModel.Create(h, FormatPlayed(h.Seconds), FormatLast(h.LastPlayed)));
            }

            NoHistoryText.IsVisible = _history.Count == 0;
        }

        private void ApplyAccountTimeToLibrary(List<OnlineApi.HistoryItem> merged)
        {
            var apps = RyujinxApp.MainWindow?.ViewModel?.Applications;
            if (apps == null)
            {
                return;
            }

            bool changed = false;
            foreach (OnlineApi.HistoryItem h in merged)
            {
                if (string.IsNullOrEmpty(h.TitleId) || h.Seconds <= 0)
                {
                    continue;
                }

                ApplicationData app = null;
                foreach (ApplicationData a in apps)
                {
                    if (string.Equals(a.IdString, h.TitleId, StringComparison.OrdinalIgnoreCase))
                    {
                        app = a;
                        break;
                    }
                }
                if (app == null)
                {
                    continue;
                }

                TimeSpan accountTime = TimeSpan.FromSeconds(h.Seconds);
                if (accountTime <= app.TimePlayed)
                {
                    continue;
                }

                DateTime? last = null;
                if (!string.IsNullOrEmpty(h.LastPlayed) &&
                    DateTime.TryParse(h.LastPlayed, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime dt))
                {
                    last = dt.ToUniversalTime();
                }

                app.TimePlayed = accountTime;
                if (last.HasValue)
                {
                    app.LastPlayed = last;
                }

                ApplicationLibrary.LoadAndSaveMetaData(app.IdString, m =>
                {
                    m.TimePlayed = accountTime;
                    if (last.HasValue)
                    {
                        m.LastPlayed = last;
                    }
                });
                changed = true;
            }

            if (changed)
            {
                RyujinxApp.MainWindow?.ViewModel?.RefreshView();
            }
        }

        private static string FormatPlayed(long seconds)
        {
            if (seconds < 60)
            {
                return LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_PlayedBriefly];
            }
            if (seconds < 3600)
            {
                return LocaleManager.GetFormatted(LocaleKeys.Dialog_OpenJinx_PlayedMinutesFormat, seconds / 60);
            }
            long hours = seconds / 3600;
            return hours <= 1 ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_PlayedOneHourOrMore] : LocaleManager.GetFormatted(LocaleKeys.Dialog_OpenJinx_PlayedHoursFormat, hours);
        }

        private static string FormatLast(string iso)
        {
            if (string.IsNullOrEmpty(iso) ||
                !DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime dt))
            {
                return "";
            }

            int days = (int)(DateTime.UtcNow.Date - dt.ToUniversalTime().Date).TotalDays;
            if (days <= 0)
            {
                return LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_PlayedToday];
            }
            if (days == 1)
            {
                return LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_PlayedYesterday];
            }
            if (days < 30)
            {
                return LocaleManager.GetFormatted(LocaleKeys.Dialog_OpenJinx_PlayedDaysAgoFormat, days);
            }
            int months = days / 30;
            return months == 1 ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_PlayedOneMonthAgo] : LocaleManager.GetFormatted(LocaleKeys.Dialog_OpenJinx_PlayedMonthsAgoFormat, months);
        }

        private async Task SignInFromSettings()
        {
            SignInButton.IsEnabled = false;
            (bool ok, string err) = await MainMenuBarView.CreateGuestProfileAsync(string.Empty);
            SignInButton.IsEnabled = true;

            if (ok)
            {
                Refresh();
            }
            else if (!string.IsNullOrEmpty(err) && err != "cancelled")
            {
                ShowGuestStatus(err, ok: false);
            }
        }

        private void ShowGuestStatus(string text, bool ok)
        {
            GuestStatusText.Text = text;
            GuestStatusText.IsVisible = !string.IsNullOrEmpty(text);
            GuestStatusText.Foreground = new SolidColorBrush(ok ? Color.Parse("#3EE8C8") : Color.Parse("#FF6B6B"));
        }

        private async Task ChangeNickname()
        {
            string name = PseudoBox.Text?.Trim() ?? "";
            if (name.Length == 0)
            {
                return;
            }

            (bool ok, string msg) = await OnlineApi.SetUsernameAsync(name);
            if (ok)
            {
                OnlineAccount.Save(OnlineAccount.Pid, name, OnlineAccount.FriendCode, OnlineAccount.NexToken, isGuest: OnlineAccount.IsGuest);
                UsernameText.Text = name;

                try
                {
                    AccAccountManager am = RyujinxApp.MainWindow?.AccountManager;
                    AccUserProfile prof = FindBoundProfile(am);
                    if (am != null && prof != null)
                    {
                        am.SetUserName(prof.UserId, name);
                    }
                }
                catch { /* ignore */ }

                ShowStatus(LocaleManager.GetFormatted(LocaleKeys.Dialog_OpenJinx_NicknameChangedFormat, name), true);
            }
            else
            {
                ShowStatus("✗ " + msg, false);
            }
        }

        private async Task AddFriend()
        {
            string code = FriendCodeBox.Text?.Trim() ?? "";
            if (code.Length == 0)
            {
                return;
            }

            (bool ok, string msg) = await OnlineApi.AddFriendAsync(code);
            if (ok)
            {
                FriendCodeBox.Text = "";
                ShowStatus(msg, true);
                await LoadSocial();
            }
            else
            {
                ShowStatus("✗ " + msg, false);
            }
        }

        private async void AcceptRequest_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                await OnlineApi.AcceptFriendAsync(pid);
                await LoadSocial();
            }
        }

        // [OpenPak] Accepts every pending incoming friend request at once.
        private async Task AcceptAll()
        {
            AcceptAllButton.IsEnabled = false;
            try
            {
                int n = await OnlineApi.AcceptAllRequestsAsync();
                await LoadSocial();
                ShowStatus(
                    n > 0
                        ? LocaleManager.GetFormatted(LocaleKeys.Dialog_OpenJinx_AcceptAllRequestsResultFormat, n)
                        : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AcceptAllRequestsNone],
                    true);
            }
            finally
            {
                AcceptAllButton.IsEnabled = true;
            }
        }

        private async void DeclineRequest_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                await OnlineApi.DeclineFriendAsync(pid);
                await LoadSocial();
            }
        }

        private async void RemoveFriend_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                await OnlineApi.RemoveFriendAsync(pid);
                await LoadSocial();
            }
        }

        private async Task ChangeProfileImage()
        {
            if (RyujinxApp.MainWindow?.ViewModel == null)
            {
                return;
            }

            IReadOnlyDictionary<string, byte[]> avatars;
            try
            {
                avatars = UserFirmwareAvatarSelectorViewModel.GetAvatars(RyujinxApp.MainWindow.ContentManager, RyujinxApp.MainWindow.VirtualFileSystem);
            }
            catch
            {
                avatars = null;
            }

            if (avatars == null || avatars.Count == 0)
            {
                ShowStatus(LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AvatarsUnavailableMessage], false);
                return;
            }

            SKColor background = SKColors.White;
            byte[] chosenPng = null;
            FAContentDialog dialog = null;

            // Full background-colour picker (the exact control from Ryujinx's profile image
            // editor): a colour button that opens the full picker (ANY colour), instead of a
            // handful of fixed swatches. The inline preview grid is hidden so only the button
            // shows, opening the picker in a flyout.
            ColorPicker colorPicker = new()
            {
                IsAlphaEnabled = false,
                Color = Colors.White,
            };
            Style hideInline = new(s => s.OfType<Grid>().Name("Root").Child().OfType<DockPanel>().Child().OfType<Grid>());
            hideInline.Setters.Add(new Setter(Avalonia.Visual.IsVisibleProperty, false));
            colorPicker.Styles.Add(hideInline);

            WrapPanel grid = new();
            foreach (KeyValuePair<string, byte[]> kv in avatars)
            {
                byte[] png = kv.Value;
                Button btn = new()
                {
                    Margin = new Thickness(3),
                    Padding = new Thickness(2),
                    Content = new Image { Width = 64, Height = 64, Source = new Bitmap(new MemoryStream(png)) },
                };
                btn.Click += (_, _) =>
                {
                    chosenPng = png;
                    Color c = colorPicker.Color;
                    background = new SKColor(c.R, c.G, c.B);
                    dialog?.Hide();
                };
                grid.Children.Add(btn);
            }

            StackPanel content = new()
            {
                MinWidth = 440,
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_BackgroundColorLabel] },
                    colorPicker,
                    new ScrollViewer { Content = grid, MaxHeight = 340 },
                },
            };

            dialog = new FAContentDialog
            {
                Title = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ChoosePictureDialogTitle],
                Content = content,
                CloseButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_CancelButton],
            };

            await ContentDialogHelper.ShowAsync(dialog);

            if (chosenPng == null)
            {
                return;
            }

            byte[] jpeg = PngToJpeg(chosenPng, background);

            bool ok = await OnlineApi.SetProfileImageAsync(jpeg);
            if (ok)
            {
                PpImage.Source = new Bitmap(new MemoryStream(jpeg));

                try
                {
                    AccAccountManager am = RyujinxApp.MainWindow?.AccountManager;
                    AccUserProfile prof = FindBoundProfile(am);
                    if (am != null && prof != null)
                    {
                        am.SetUserImage(prof.UserId, jpeg);
                    }
                }
                catch { /* ignore */ }

                ShowStatus(LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_PictureUpdatedMessage], true);
            }
            else
            {
                ShowStatus(LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_PictureUpdateFailedMessage], false);
            }
        }

        private static byte[] PngToJpeg(byte[] png, SKColor background)
        {
            using SKBitmap bmp = SKBitmap.Decode(png);
            using SKBitmap flat = new(bmp.Width, bmp.Height);
            using (SKCanvas canvas = new(flat))
            {
                canvas.Clear(background);
                canvas.DrawBitmap(bmp, 0, 0);
            }

            using SKImage image = SKImage.FromBitmap(flat);
            using SKData data = image.Encode(SKEncodedImageFormat.Jpeg, 90);

            return data.ToArray();
        }

        private void ShowStatus(string text, bool ok)
        {
            StatusText.Text = text;
            StatusText.Foreground = ok ? Brushes.LightGreen : Brushes.IndianRed;
            StatusText.IsVisible = true;
        }

        private static void TryOpenSite(string path)
        {
            try { OpenHelper.OpenUrl(OnlineApi.SiteUrl() + path); } catch { /* ignore */ }
        }

        private static AccUserProfile FindBoundProfile(AccAccountManager am)
        {
            string stored = OnlineAccount.ProfileUserId;
            if (am == null || string.IsNullOrEmpty(stored))
            {
                return null;
            }

            foreach (AccUserProfile p in am.GetAllUsers())
            {
                if (p.UserId.ToString() == stored)
                {
                    return p;
                }
            }

            return null;
        }
    
}
}
