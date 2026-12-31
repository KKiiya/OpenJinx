using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ryujinx.Ava.Common;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.UI.Helpers;
using Ryujinx.Ava.UI.Models;
using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Ava.Systems.Configuration;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using Ryujinx.Common.Network;
using Ryujinx.HLE.HOS.Applets.MyPage;
using FluentAvalonia.UI.Controls;
using IGamepad = Ryujinx.Input.IGamepad;
using GamepadStateSnapshot = Ryujinx.Input.GamepadStateSnapshot;
using GamepadButtonInputId = Ryujinx.Input.GamepadButtonInputId;
using StickInputId = Ryujinx.Input.StickInputId;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Avalonia.Input.Platform;
namespace Ryujinx.Ava.UI.Views.Misc
{
    /// <summary>
    /// [OpenPak] Central dashboard hosted in the main emulator window. It reuses the existing
    /// account, friends, activity and history APIs while keeping the game running behind it.
    /// </summary>
    public partial class OnlineProfileView : UserControl
    {
        private readonly ObservableCollection<OnlineFriendModel> _friends = [];
        private readonly ObservableCollection<OnlineFriendModel> _requests = [];
        private readonly ObservableCollection<LobbyPlayerModel> _recent = [];
        private readonly ObservableCollection<LobbyPlayerModel> _lobby = [];
        private readonly ObservableCollection<HistoryModel> _history = [];
        private readonly ObservableCollection<HistoryModel> _selectedFriendHistory = [];
        private readonly ObservableCollection<GameInviteModel> _invites = [];
        private readonly ObservableCollection<OnlineFriendModel> _gameInviteFriends = [];
        private readonly HashSet<ulong> _selectedGameInviteRecipients = [];
        private readonly Dictionary<ulong, string> _recentCodes = [];
        private readonly Dictionary<ulong, string> _lobbyCodes = [];
        private List<OnlineApi.HistoryItem> _syncedHistory = [];
        private string _selectedProfileFriendCode = "";
        private string _selectedProfileTitleId = "";
        private string _selectedProfileGameName = "";
        private byte[] _selectedProfileImage;
        private bool _selectedProfileIsFriend;
        private bool _profileReturnToRecentlyMet;
        private FriendInvitationRequest _gameInvitationRequest;
        private Action<bool> _gameInvitationCompleted;
        private IGamepad _navigationGamepad;
        private string _navigationGamepadId;
        private bool _navigationUpDown;
        private bool _navigationDownDown;
        private bool _navigationRightDown;
        private bool _navigationLeftDown;
        private bool _navigationConfirmDown;
        private bool _navigationBackDown;
        private bool _closeDashboardOnBackRelease;
        private int _contentFocusIndex;
        private int _selectedNavigationIndex;
        private Control _selectedPanel;
        private Control _reportReturnPanel;
        private Control _problemReturnPanel;
        private bool _problemSending;
        private bool _accountNetworkCheckRunning;
        private bool _navigatingSidebar = true;
        private readonly bool _isGameRunningContext;

        private ulong _reportTarget;
        private string _reportReason = "";

        private static readonly (string Id, string Title, string Desc, string Hint)[] _reportReasons =
        [
            ("cheating",         LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ReportReasonCheating],                      LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileCheatsEmuladorDeTecladoMacros],              LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileDescribeLaTrampaCuandoLa]),
            ("name",             LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ReportReasonName],           LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileElNombreIncluyeInsultosContenido],    LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileQueNombreConcretoMuestra]),
            ("name_mismatch",    LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileNombreIncoherente],           LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileElNombreNoCoincideCon],     LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileQueNombreMuestraQueDeberias]),
            ("avatar",           LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileImagenDePerfilInapropiada], LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileAvatarOfensivoFueraDeLa],           LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileDescribeLaImagenPorQue]),
            ("harassment",       LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileAcosoInsultos],             LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileMensajesOfensivosAmenazasAcoso],             LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileQueTeEscribioDonde]),
            ("griefing",         LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileSabotaje],                     LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileArruinaElJuegoPropositoMolesta],   LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileCuentanosQueHizo]),
            ("impersonation",    LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileSuplantacion],                 LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileSeHacePasarPorOtra],    LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileQuienSuplanta]),
            ("other",            LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileOtro],                         LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileEligeEsteMotivoDetallaloEn],       LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileQuePaso]),
        ];

        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _navigationTimer;

        public event EventHandler CloseRequested;
        public Grid DashboardDragHandle => DashboardHeaderGrid;

        public OnlineProfileView() : this(false)
        {
        }

        public OnlineProfileView(bool isGameRunning)
        {
            InitializeComponent();
            RenderOptions.SetBitmapInterpolationMode(DashboardBrandImage, BitmapInterpolationMode.HighQuality);

            _isGameRunningContext = isGameRunning;
            EmulationTabButton.IsVisible = isGameRunning;

            FriendsList.ItemsSource = _friends;
            RequestsList.ItemsSource = _requests;
            RecentList.ItemsSource = _recent;
            LobbyList.ItemsSource = _lobby;
            AccountHistoryList.ItemsSource = _history;
            SelectedFriendHistoryList.ItemsSource = _selectedFriendHistory;
            InvitesList.ItemsSource = _invites;
            GameInviteFriendsList.ItemsSource = _gameInviteFriends;
            _selectedPanel = AccountTab;
            SelectedFriendFavoriteButton.Tag = 0UL;
            SelectedFriendRemoveButton.Tag = 0UL;
            SelectedFriendAddButton.Tag = 0UL;
            SelectedFriendReportButton.Tag = 0UL;

            SignOutButton.Click += SignOut_Click;
            ConnectButton.Click += async (_, _) => await ConnectAccount();
            AddFriendButton.Click += async (_, _) => await AddFriend();
            ProfileName.PointerPressed += (_, _) => OpenAccountPage();
            AvatarImage.PointerPressed += (_, _) => OpenAccountPage();
            GameInvites.Changed += RefreshInvites;

            // Presence goes stale fast; 20s matches the account server's own freshness window.
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _refreshTimer.Tick += async (_, _) =>
            {
                RefreshOwnStatus();
                _ = LoadFriends();
                _ = LoadActivity();
                _ = LoadLobby();
            };
            _navigationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
            _navigationTimer.Tick += (_, _) => PollDashboardGamepad();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);

            RefreshOwnStatus();

            _ = LoadProfileAsync();
            _ = LoadFriends();
            _ = LoadActivity();
            _ = LoadHistory();
            _ = LoadLobby();
            _ = GameInvites.RefreshAsync();
            RefreshInvites();
            _ = CheckAccountNetworkAsync();

            _refreshTimer.Start();
            _navigationTimer.Start();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _refreshTimer.Stop();
            _navigationTimer.Stop();
            _navigationGamepad?.Dispose();
            _navigationGamepad = null;
            _navigationGamepadId = null;
            GameInvites.Changed -= RefreshInvites;
            base.OnDetachedFromVisualTree(e);
        }

        private async Task LoadProfileAsync()
        {
            try
            {
                string name;
                byte[] image;

                if (!OnlineNetworkManager.IsOpenPak)
                {
                    ExternalAccountRecord ext = ExternalNetworkClient.ActiveForCurrentNetwork;
                    if (ext == null)
                    {
                        return;
                    }

                    name = ext.Username;
                    image = await ExternalNetworkClient.DownloadAvatarAsync(ext);
                }
                else
                {
                    (name, image) = await OnlineApi.GetProfileSyncAsync();
                }

                if (!string.IsNullOrEmpty(name))
                {
                    ProfileName.Text = name;
                }

                if (image is { Length: > 0 })
                {
                    Bitmap profileImage = new(new MemoryStream(image));
                    AvatarImage.Source = profileImage;
                    HeaderAvatarImage.Fill = new ImageBrush
                    {
                        Source = profileImage,
                        Stretch = Stretch.UniformToFill,
                    };
                }
            }
            catch
            {
                // Cosmetic only.
            }
        }

        private void RefreshOwnStatus()
        {
            bool isOpenPak = OnlineNetworkManager.IsOpenPak;
            ExternalAccountRecord ext = isOpenPak ? null : ExternalNetworkClient.ActiveForCurrentNetwork;
            bool linked = isOpenPak ? OnlineAccount.IsLinked : ext != null;
            string username = isOpenPak ? OnlineAccount.Username : ext?.Username;
            string friendCode = isOpenPak ? OnlineAccount.FriendCode : ext?.FriendCode;

            ProfileName.Text = string.IsNullOrEmpty(username)
                ? (linked ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxCarouselPerfil] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileNoConectado])
                : username;
            ProfileFriendCode.Text = string.IsNullOrEmpty(friendCode)
                ? "SW-…"
                : friendCode;

            ProfileStatusDot.Fill = Brush.Parse(linked ? "#33E86B" : "#55808080");
            ProfileStatusText.Text = linked ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileEnLinea] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileSinCuentaOnline];

            SignOutButton.IsVisible = linked;
            ConnectButton.IsVisible = !linked;
            ProfileFriendCodeButton.IsEnabled = linked && !string.IsNullOrWhiteSpace(friendCode);
        }

        private void OpenAccountCard(object sender, PointerPressedEventArgs e) => OpenAccountPage();

        private void OpenAccountPage()
        {
            string url = OnlineNetworkManager.ActiveNetwork switch
            {
                OnlineNetworkKind.Rustendo => OnlineNetworkManager.GetServerUrl(OnlineNetworkKind.Rustendo),
                OnlineNetworkKind.Pando => OnlineNetworkManager.GetServerUrl(OnlineNetworkKind.Pando),
                OnlineNetworkKind.LinkSol => OnlineNetworkManager.GetServerUrl(OnlineNetworkKind.LinkSol),
                _ => "https://openpak.org/login",
            };
            try { Ryujinx.Common.Helper.OpenHelper.OpenUrl(url); }
            catch { /* The system browser is optional. */ }
        }

        private void SelectAccountTab(object sender, RoutedEventArgs e)
        {
            _navigatingSidebar = false;
            SetSelectedPanel(AccountTab);
        }

        private void SelectFriendsTab(object sender, RoutedEventArgs e)
        {
            _navigatingSidebar = false;
            SetSelectedPanel(FriendsTab);
        }

        private void SelectRequestsTab(object sender, RoutedEventArgs e)
        {
            _navigatingSidebar = false;
            SetSelectedPanel(RequestsTab);
        }

        public void ShowInvitesTab()
        {
            SelectRequestsTab(this, null);
            Dispatcher.UIThread.Post(FocusFirstContentControl);
        }

        /// <summary>Shows the game's MyPage invite picker inside the Invites dashboard category.</summary>
        public void BeginGameInvitation(FriendInvitationRequest request, Action<bool> completed)
        {
            _gameInvitationRequest = request;
            _gameInvitationCompleted = completed;
            _selectedGameInviteRecipients.Clear();
            GameInviteSection.IsVisible = true;
            GameInviteStatusText.Text = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_InvitePickerChooseFormat, Math.Min(request.RecipientLimit, 15));
            SendGameInviteButton.IsEnabled = false;
            _navigatingSidebar = false;
            SetSelectedPanel(RequestsTab);
            Dispatcher.UIThread.Post(FocusFirstContentControl);
            _ = LoadFriends();
        }

        public void CancelPendingGameInvitation()
        {
            CompleteGameInvitation(false);
        }

        private void CompleteGameInvitation(bool sent)
        {
            Action<bool> completed = _gameInvitationCompleted;
            if (_gameInvitationRequest == null)
            {
                return;
            }

            _gameInvitationRequest = null;
            _gameInvitationCompleted = null;
            _selectedGameInviteRecipients.Clear();
            _gameInviteFriends.Clear();
            GameInviteSection.IsVisible = false;
            completed?.Invoke(sent);
        }

        private void GameInviteSelection_Click(object sender, RoutedEventArgs e)
        {
            if (_gameInvitationRequest == null || sender is not CheckBox { Tag: ulong pid } checkBox)
            {
                return;
            }

            if (checkBox.IsChecked == true)
            {
                if (_selectedGameInviteRecipients.Count >= Math.Min(_gameInvitationRequest.RecipientLimit, 15))
                {
                    checkBox.IsChecked = false;
                    GameInviteStatusText.Text = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_InvitePickerLimitFormat, Math.Min(_gameInvitationRequest.RecipientLimit, 15));
                    return;
                }

                _selectedGameInviteRecipients.Add(pid);
            }
            else
            {
                _selectedGameInviteRecipients.Remove(pid);
            }

            SendGameInviteButton.IsEnabled = _selectedGameInviteRecipients.Count > 0;
        }

        private async void SendGameInvite_Click(object sender, RoutedEventArgs e)
        {
            if (_gameInvitationRequest == null || _selectedGameInviteRecipients.Count == 0)
            {
                return;
            }

            SendGameInviteButton.IsEnabled = false;
            GameInviteStatusText.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_InvitePickerSending];
            (bool ok, string message) = await OnlineApi.SendGameInvitationAsync(
                _gameInvitationRequest.TitleId,
                _selectedGameInviteRecipients.ToList(),
                _gameInvitationRequest.UserData,
                _gameInvitationRequest.Description);

            if (ok)
            {
                CompleteGameInvitation(true);
            }
            else
            {
                GameInviteStatusText.Text = message;
                SendGameInviteButton.IsEnabled = _selectedGameInviteRecipients.Count > 0;
            }
        }

        private void CancelGameInvite_Click(object sender, RoutedEventArgs e)
        {
            CompleteGameInvitation(false);
        }

        private void SelectActivityTab(object sender, RoutedEventArgs e)
        {
            _navigatingSidebar = false;
            SetSelectedPanel(ActivityTab);

            _ = LoadActivity();
        }

        private void ReportProblem_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPanel != ReportProblemTab)
            {
                _problemReturnPanel = _selectedPanel;
            }

            ProblemErrorCodeBox.Text = "";
            ProblemCommentBox.Text = "";
            ProblemAttachLogCheck.IsChecked = true;
            ShowStatus(ProblemReportStatusText, "", true);
            SetSelectedPanel(ReportProblemTab);
            _navigatingSidebar = false;
            Dispatcher.UIThread.Post(FocusFirstContentControl);
        }

        private void CancelProblemReport_Click(object sender, RoutedEventArgs e)
        {
            SetSelectedPanel(_problemReturnPanel ?? AccountTab);
            _navigatingSidebar = false;
            Dispatcher.UIThread.Post(FocusFirstContentControl);
        }

        private async void SendProblemReport_Click(object sender, RoutedEventArgs e)
        {
            if (_problemSending)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(ProblemErrorCodeBox.Text) && string.IsNullOrWhiteSpace(ProblemCommentBox.Text))
            {
                ShowStatus(ProblemReportStatusText, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ReportEmpty], false);
                return;
            }

            if (!OnlineAccount.IsLinked)
            {
                ShowStatus(ProblemReportStatusText, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ReportNeedsAccount], false);
                return;
            }

            _problemSending = true;
            ProblemReportSendButton.IsEnabled = false;
            ShowStatus(ProblemReportStatusText, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ReportSending], true);

            (bool ok, string message) = ProblemAttachLogCheck.IsChecked == true
                ? await OnlineApi.SendReportAsync(ProblemErrorCodeBox.Text?.Trim(), ProblemCommentBox.Text?.Trim())
                : await OnlineApi.SendReportAsync(ProblemErrorCodeBox.Text?.Trim(), ProblemCommentBox.Text?.Trim(), attachLog: false);

            _problemSending = false;
            ProblemReportSendButton.IsEnabled = true;
            ShowStatus(ProblemReportStatusText, ok ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ReportSent] : message, ok);
        }

        private void SelectLobbyTab(object sender, RoutedEventArgs e)
        {
            _navigatingSidebar = false;
            SetSelectedPanel(LobbyTab);
            _ = LoadLobby();
        }

        private void SelectEmulationTab(object sender, RoutedEventArgs e)
        {
            if (!_isGameRunningContext)
            {
                return;
            }

            _navigatingSidebar = false;
            SetSelectedPanel(EmulationTab);
        }

        private static Ryujinx.Ava.UI.ViewModels.MainWindowViewModel RunningViewModel => RyujinxApp.MainWindow?.ViewModel;

        private void ToggleFullscreen_Click(object sender, RoutedEventArgs e)
        {
            Ryujinx.Ava.UI.Windows.MainWindow mainWindow = RyujinxApp.MainWindow;
            RunningViewModel?.ToggleFullscreen();
            CloseRequested?.Invoke(this, EventArgs.Empty);
            Dispatcher.UIThread.Post(() => mainWindow?.Activate());
        }

        private void PauseGame_Click(object sender, RoutedEventArgs e)
        {
            if (RunningViewModel?.AppHost is not { } host)
            {
                return;
            }

            if (host.Device.System.IsPaused)
            {
                host.Resume();
            }
            else
            {
                host.Pause();
            }

            PauseGameButton.Content = host.Device.System.IsPaused ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardResumeGame] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardPauseGame];
        }

        private void RestartGame_Click(object sender, RoutedEventArgs e) => RunningViewModel?.RestartEmulation();

        private async void StopGame_Click(object sender, RoutedEventArgs e)
        {
            if (RunningViewModel?.AppHost is { } host)
            {
                if (!ConfigurationState.Instance.ShowConfirmExit)
                {
                    host.Stop();
                    CloseRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }

                FAContentDialog dialog = new()
                {
                    Title = LocaleManager.Instance[LocaleKeys.DialogStopEmulationTitle],
                    Content = LocaleManager.Instance[LocaleKeys.DialogStopEmulationMessage],
                    PrimaryButtonText = LocaleManager.Instance[LocaleKeys.InputDialogYes],
                    SecondaryButtonText = LocaleManager.Instance[LocaleKeys.InputDialogNo],
                    DefaultButton = FAContentDialogButton.None,
                };

                Style gamepadSelectedButtonStyle = new(x => x.OfType<Button>().Class("gamepad-selected"));
                gamepadSelectedButtonStyle.Setters.Add(new Setter(Button.BackgroundProperty, Brush.Parse("#FF3EE8C8")));
                gamepadSelectedButtonStyle.Setters.Add(new Setter(Button.ForegroundProperty, Brush.Parse("#FF17191D")));
                gamepadSelectedButtonStyle.Setters.Add(new Setter(Button.BorderBrushProperty, Brush.Parse("#FF3EE8C8")));
                gamepadSelectedButtonStyle.Setters.Add(new Setter(Button.BorderThicknessProperty, new Thickness(2)));
                gamepadSelectedButtonStyle.Setters.Add(new Setter(Button.FontWeightProperty, FontWeight.SemiBold));
                dialog.Styles.Add(gamepadSelectedButtonStyle);

                bool confirmed = false;
                dialog.PrimaryButtonClick += (_, _) => confirmed = true;

                // Let the dashboard's gamepad poll drive this choice while the confirmation is
                // open. In game context A accepts and B cancels, matching the dashboard controls.
                _navigationTimer.Stop();
                bool selectedPrimary = true;
                void UpdateDialogSelection()
                {
                    Button[] buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
                    Button primaryButton = buttons.FirstOrDefault(button =>
                        string.Equals(button.Content?.ToString(), dialog.PrimaryButtonText, StringComparison.Ordinal));
                    Button secondaryButton = buttons.FirstOrDefault(button =>
                        string.Equals(button.Content?.ToString(), dialog.SecondaryButtonText, StringComparison.Ordinal));

                    primaryButton?.Classes.Set("gamepad-selected", selectedPrimary);
                    secondaryButton?.Classes.Set("gamepad-selected", !selectedPrimary);
                }

                dialog.Opened += (_, _) => UpdateDialogSelection();
                bool upWasDown = false;
                bool downWasDown = false;
                bool leftWasDown = false;
                bool rightWasDown = false;
                bool confirmWasDown = false;
                bool backWasDown = false;
                IGamepad initialGamepad = GetNavigationGamepad();
                if (initialGamepad != null)
                {
                    GamepadStateSnapshot initialSnapshot = initialGamepad.GetMappedStateSnapshot();
                    (float initialStickX, float initialStickY) = initialSnapshot.GetStick(StickInputId.Left);
                    upWasDown = initialSnapshot.IsPressed(GamepadButtonInputId.DpadUp) || initialStickY > 0.5f;
                    downWasDown = initialSnapshot.IsPressed(GamepadButtonInputId.DpadDown) || initialStickY < -0.5f;
                    leftWasDown = initialSnapshot.IsPressed(GamepadButtonInputId.DpadLeft) || initialStickX < -0.5f;
                    rightWasDown = initialSnapshot.IsPressed(GamepadButtonInputId.DpadRight) || initialStickX > 0.5f;
                    confirmWasDown = initialSnapshot.IsPressed(GamepadButtonInputId.A);
                    backWasDown = initialSnapshot.IsPressed(GamepadButtonInputId.B);
                }

                DispatcherTimer dialogNavigationTimer = new() { Interval = TimeSpan.FromMilliseconds(75) };
                dialogNavigationTimer.Tick += (_, _) =>
                {
                    IGamepad gamepad = GetNavigationGamepad();
                    if (gamepad == null)
                    {
                        return;
                    }

                    GamepadStateSnapshot snapshot = gamepad.GetMappedStateSnapshot();
                    (float stickX, float stickY) = snapshot.GetStick(StickInputId.Left);
                    bool up = snapshot.IsPressed(GamepadButtonInputId.DpadUp) || stickY > 0.5f;
                    bool down = snapshot.IsPressed(GamepadButtonInputId.DpadDown) || stickY < -0.5f;
                    bool left = snapshot.IsPressed(GamepadButtonInputId.DpadLeft) || stickX < -0.5f;
                    bool right = snapshot.IsPressed(GamepadButtonInputId.DpadRight) || stickX > 0.5f;
                    bool confirm = snapshot.IsPressed(GamepadButtonInputId.A);
                    bool back = snapshot.IsPressed(GamepadButtonInputId.B);

                    if ((up && !upWasDown) || (down && !downWasDown) ||
                        (left && !leftWasDown) || (right && !rightWasDown))
                    {
                        selectedPrimary = !selectedPrimary;
                        UpdateDialogSelection();
                    }

                    if (confirm && !confirmWasDown)
                    {
                        confirmed = selectedPrimary;
                        dialog.Hide(selectedPrimary ? FAContentDialogResult.Primary : FAContentDialogResult.Secondary);
                    }
                    else if (back && !backWasDown)
                    {
                        dialog.Hide(FAContentDialogResult.Secondary);
                    }

                    upWasDown = up;
                    downWasDown = down;
                    leftWasDown = left;
                    rightWasDown = right;
                    confirmWasDown = confirm;
                    backWasDown = back;
                };

                try
                {
                    Task<FAContentDialogResult> dialogTask = ContentDialogHelper.ShowAsync(dialog);
                    dialogNavigationTimer.Start();
                    await dialogTask;

                    if (confirmed)
                    {
                        host.Stop();
                    }
                }
                finally
                {
                    dialogNavigationTimer.Stop();
                    _navigationTimer.Start();
                }

                if (confirmed)
                {
                    CloseRequested?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        private void SetSelectedPanel(Control selected, bool closeProfile = true)
        {
            if (closeProfile && FriendProfileScroll.IsVisible)
            {
                FriendProfileScroll.IsVisible = false;
                _selectedPanel.IsVisible = true;
                FriendsListScroll.IsVisible = _selectedPanel == FriendsTab;
                AddFriendPanel.IsVisible = _selectedPanel == FriendsTab;
                _selectedProfileIsFriend = false;
                _profileReturnToRecentlyMet = false;
            }

            AddFriendPanel.IsVisible = selected == FriendsTab && !FriendProfileScroll.IsVisible;
            if (selected == FriendsTab)
            {
                FriendsSectionTitle.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendList];
            }

            if (ReportOverlay.IsVisible)
            {
                ReportOverlay.IsVisible = false;
                _reportTarget = 0;
                _reportReason = "";
            }

            _selectedPanel = selected;
            FriendsListScroll.IsVisible = selected == FriendsTab && !FriendProfileScroll.IsVisible;
            _selectedNavigationIndex = selected == AccountTab ? 0 :
                selected == FriendsTab ? 1 :
                selected == RequestsTab ? 2 :
                selected == LobbyTab ? 3 :
                selected == ActivityTab ? 4 :
                selected == ReportProblemTab ? 5 : 6;
            AccountTab.IsVisible = selected == AccountTab;
            FriendsTab.IsVisible = selected == FriendsTab;
            RequestsTab.IsVisible = selected == RequestsTab;
            LobbyTab.IsVisible = selected == LobbyTab;
            ActivityTab.IsVisible = selected == ActivityTab;
            ReportProblemTab.IsVisible = selected == ReportProblemTab;
            EmulationTab.IsVisible = selected == EmulationTab && _isGameRunningContext;

            SetNavigationSelection(AccountTabButton, selected == AccountTab);
            SetNavigationSelection(FriendsTabButton, selected == FriendsTab);
            SetNavigationSelection(RequestsTabButton, selected == RequestsTab);
            SetNavigationSelection(LobbyTabButton, selected == LobbyTab);
            SetNavigationSelection(ActivityTabButton, selected == ActivityTab);
            SetNavigationSelection(ReportProblemButton, selected == ReportProblemTab);
            SetNavigationSelection(EmulationTabButton, selected == EmulationTab);
        }

        private void FriendCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                _profileReturnToRecentlyMet = false;
                ShowFriendProfile(pid);
                Dispatcher.UIThread.Post(FocusFirstContentControl);
            }
        }

        private void ShowFriendProfile(ulong pid)
        {
            OnlineFriendModel friend = _friends.FirstOrDefault(item => item.Pid == pid);
            if (friend is null)
            {
                return;
            }

            SelectedFriendBackButton.Content = _profileReturnToRecentlyMet ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardBackToRecentlyMet] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardBackToFriends];
            FriendsSectionTitle.Text = _profileReturnToRecentlyMet ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LobbyTabRecent] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendList];
            SelectedFriendName.Text = friend.Name;
            SelectedFriendCode.Text = friend.FriendCode;
            SelectedFriendStatus.Text = friend.StatusText;
            SelectedFriendImage.Source = friend.Image is { Length: > 0 } ? new Bitmap(new MemoryStream(friend.Image)) : null;
            SelectedFriendPresence.Text = friend.IsOnline ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendOnline] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendOffline];
            if (_profileReturnToRecentlyMet)
            {
                SelectedFriendPresence.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LobbyTabRecent];
            }
            SelectedFriendPresence.Foreground = friend.StatusTextColor;
            SelectedFriendPresenceDot.Fill = friend.StatusColor;
            SelectedFriendStatus.Foreground = friend.StatusTextColor;
            SelectedFriendGameInitial.Text = "";
            SelectedFriendGameImage.Source = null;
            SelectedFriendGameImage.IsVisible = false;

            string gameName = OnlineGameNames.Resolve(friend.AppId);
            if (friend.IsOnline && !string.IsNullOrWhiteSpace(friend.AppId))
            {
                SelectedFriendStatus.Text = gameName is null ? friend.StatusText : LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_DashboardPlayingFormat, gameName);
                SelectedFriendGameInitial.Text = string.IsNullOrEmpty(gameName) ? "?" : gameName[..1].ToUpperInvariant();
            }
            else
            {
                SelectedFriendStatus.Text = friend.IsOnline ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendMainMenu] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendOffline];
                SelectedFriendGameInitial.Text = "-";
            }
            SelectedFriendFavoriteButton.Tag = pid;
            SelectedFriendFavoriteButton.Content = friend.Favorite ? "★" : "☆";
            SelectedFriendFavoriteButton.Foreground = friend.Favorite ? Brush.Parse("#F5C518") : Brush.Parse("#FFCCCCCC");
            SelectedFriendRemoveButton.Tag = pid;
            SelectedFriendReportButton.Tag = pid;
            _selectedProfileFriendCode = friend.FriendCode;
            _selectedProfileTitleId = friend.AppId;
            _selectedProfileGameName = gameName ?? "";
            _selectedProfileImage = friend.Image;
            _selectedProfileIsFriend = true;
            if (friend.IsOnline)
            {
                _ = SetSelectedFriendGameCover(pid, friend.AppId);
            }

            SelectedFriendFavoriteButton.IsVisible = true;
            SelectedFriendAddButton.IsVisible = false;
            SelectedFriendCodeButton.IsEnabled = !string.IsNullOrWhiteSpace(friend.FriendCode);
            SelectedFriendRemoveButton.IsVisible = true;
            SelectedFriendReportButton.IsVisible = true;
            SelectedFriendHistorySection.IsVisible = true;
            FriendsListScroll.IsVisible = false;
            AddFriendPanel.IsVisible = false;
            _selectedPanel.IsVisible = false;
            FriendProfileScroll.IsVisible = true;
            _selectedFriendHistory.Clear();
            NoSelectedFriendHistoryText.IsVisible = true;
            _ = LoadSelectedFriendHistory(pid);
        }

        private void OtherUserProfile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                _profileReturnToRecentlyMet = _recent.Any(player => player.Pid == pid);
                _navigatingSidebar = false;
                SetSelectedPanel(_profileReturnToRecentlyMet ? ActivityTab : FriendsTab);
                ShowOtherUserProfile(pid);
                Dispatcher.UIThread.Post(FocusFirstContentControl);
            }
        }

        private void ShowOtherUserProfile(ulong pid)
        {
            OnlineFriendModel friend = _friends.FirstOrDefault(item => item.Pid == pid);
            if (friend is not null)
            {
                ShowFriendProfile(pid);
                return;
            }

            LobbyPlayerModel player = _recent.FirstOrDefault(item => item.Pid == pid)
                ?? _lobby.FirstOrDefault(item => item.Pid == pid);
            if (player is null)
            {
                return;
            }

            _selectedProfileFriendCode = _recentCodes.GetValueOrDefault(pid)
                ?? _lobbyCodes.GetValueOrDefault(pid)
                ?? "";
            _selectedProfileTitleId = player.TitleId;
            _selectedProfileGameName = player.GameName;
            _selectedProfileImage = player.Image;
            _selectedProfileIsFriend = false;

            SelectedFriendName.Text = player.Name;
            SelectedFriendBackButton.Content = _profileReturnToRecentlyMet ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardBackToRecentlyMet] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardBackToFriends];
            SelectedFriendCode.Text = string.IsNullOrWhiteSpace(_selectedProfileFriendCode)
                ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardFriendCodeUnavailable]
                : _selectedProfileFriendCode;
            SelectedFriendImage.Source = player.Image is { Length: > 0 }
                ? new Bitmap(new MemoryStream(player.Image))
                : null;
            SelectedFriendPresence.Text = player.IsMe ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardYou] : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LobbyTabRecent];
            SelectedFriendPresence.Foreground = Brush.Parse("#FF9298A1");
            SelectedFriendPresenceDot.Fill = Brush.Parse("#55808080");
            SelectedFriendStatus.Text = player.SeenLine;
            SelectedFriendStatus.Foreground = Brush.Parse("#FF9298A1");
            SelectedFriendGameInitial.Text = string.IsNullOrEmpty(player.GameName) ? "" : player.GameName[..1].ToUpperInvariant();
            SelectedFriendGameImage.Source = null;
            SelectedFriendGameImage.IsVisible = false;

            SelectedFriendFavoriteButton.IsVisible = false;
            SelectedFriendAddButton.Tag = pid;
            SelectedFriendAddButton.IsVisible = player.CanAdd && !string.IsNullOrWhiteSpace(_selectedProfileFriendCode);
            SelectedFriendCodeButton.IsEnabled = !string.IsNullOrWhiteSpace(_selectedProfileFriendCode);
            SelectedFriendRemoveButton.Tag = pid;
            SelectedFriendRemoveButton.IsVisible = false;
            SelectedFriendReportButton.Tag = pid;
            SelectedFriendReportButton.IsVisible = player.CanAct;
            FriendsSectionTitle.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LobbyTabRecent];
            SelectedFriendHistorySection.IsVisible = true;

            FriendsListScroll.IsVisible = false;
            AddFriendPanel.IsVisible = false;
            _selectedPanel.IsVisible = false;
            FriendProfileScroll.IsVisible = true;
            _selectedFriendHistory.Clear();
            NoSelectedFriendHistoryText.IsVisible = true;
            _ = SetSelectedFriendGameCover(pid, player.TitleId);
            _ = LoadSelectedFriendHistory(pid);
        }

        private async void AddSelectedProfileFriend_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_selectedProfileFriendCode))
            {
                return;
            }

            (bool ok, string message) = await OnlineApi.AddFriendAsync(_selectedProfileFriendCode);
            ShowStatus(FriendsStatusText, message, ok);
            if (ok)
            {
                await LoadFriends();
                if (SelectedFriendAddButton.Tag is ulong pid && _friends.Any(item => item.Pid == pid))
                {
                    ShowFriendProfile(pid);
                }
            }
        }

        private void ReportSelectedProfile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                OpenPlayerReport(
                    pid,
                    SelectedFriendName.Text,
                    SelectedFriendStatus.Text,
                    _selectedProfileImage,
                    _profileReturnToRecentlyMet ? ActivityTab : FriendsTab);
            }
        }

        private async Task LoadSelectedFriendHistory(ulong pid)
        {
            _selectedFriendHistory.Clear();
            NoSelectedFriendHistoryText.IsVisible = false;

            List<OnlineApi.HistoryItem> history = await OnlineApi.GetFriendHistoryAsync(pid);
            if (!FriendProfileScroll.IsVisible || SelectedFriendRemoveButton.Tag is not ulong selectedPid || selectedPid != pid)
            {
                return;
            }

            ApplyProfileGameIcon(history);
            foreach (OnlineApi.HistoryItem item in history)
            {
                _selectedFriendHistory.Add(HistoryModel.Create(item, FormatPlayed(item.Seconds), FormatLast(item.LastPlayed)));
            }

            NoSelectedFriendHistoryText.IsVisible = _selectedFriendHistory.Count == 0;
        }

        private async void AccountNetworkCheck_Click(object sender, RoutedEventArgs e)
        {
            await CheckAccountNetworkAsync();
        }

        private async Task CheckAccountNetworkAsync()
        {
            if (_accountNetworkCheckRunning)
            {
                return;
            }

            _accountNetworkCheckRunning = true;
            AccountNetworkCheckButton.IsEnabled = false;
            AccountNetworkCheckButton.Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardChecking];

            try
            {
                OnlineNetworkCheck.Result result = await OnlineNetworkCheck.CheckAsync();
                AccountPingValue.Text = result.Reachable ? $"{result.LatencyMs} ms" : LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LatencyUnreachable];
                AccountPingValue.Foreground = Brush.Parse(result.LatencyColor);
                (LocaleKeys natLabel, _) = result.Nat switch
                {
                    OnlineNetworkCheck.NatType.Open => (LocaleKeys.Dialog_OpenJinx_NatOpen, LocaleKeys.Dialog_OpenJinx_NatOpenTooltip),
                    OnlineNetworkCheck.NatType.Strict => (LocaleKeys.Dialog_OpenJinx_NatStrict, LocaleKeys.Dialog_OpenJinx_NatStrictTooltip),
                    _ => (LocaleKeys.Dialog_OpenJinx_NatUnknown, LocaleKeys.Dialog_OpenJinx_NatUnknownTooltip),
                };
                AccountNatValue.Text = LocaleManager.Instance[natLabel];
                AccountNatValue.Foreground = Brush.Parse(result.NatColor);
            }
            finally
            {
                _accountNetworkCheckRunning = false;
                AccountNetworkCheckButton.IsEnabled = true;
                AccountNetworkCheckButton.Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardCheck];
            }
        }

        private async Task SetSelectedFriendGameCover(ulong pid, string appId)
        {
            try
            {
                if (!TryParseTitleId(appId, out ulong titleId))
                {
                    return;
                }

                byte[] icon = await OnlineGameIcons.GetAsync(titleId.ToString("x16"));

                // Another profile, or another game, may be on screen by now.
                if (icon is null || SelectedFriendRemoveButton.Tag is not ulong shown || shown != pid || _selectedProfileTitleId != appId)
                {
                    return;
                }

                SelectedFriendGameImage.Source = new Bitmap(new MemoryStream(icon));
                SelectedFriendGameImage.IsVisible = true;
            }
            catch
            {
                // A missing or unsupported local icon should not prevent viewing a friend's profile.
            }
        }

        private void ApplyProfileGameIcon(List<OnlineApi.HistoryItem> history)
        {
            if (SelectedFriendGameImage.IsVisible || string.IsNullOrWhiteSpace(_selectedProfileTitleId))
            {
                return;
            }

            bool hasProfileTitleId = TryParseTitleId(_selectedProfileTitleId, out ulong titleId);

            OnlineApi.HistoryItem matchingHistory = history.FirstOrDefault(item =>
                (hasProfileTitleId &&
                 TryParseTitleId(item.TitleId, out ulong historyTitleId) &&
                 (historyTitleId == titleId || (historyTitleId & ~0x1FFFUL) == (titleId & ~0x1FFFUL))) ||
                (!string.IsNullOrWhiteSpace(_selectedProfileGameName) &&
                 string.Equals(
                     OnlineGameNames.Resolve(item.TitleId) ?? item.Name,
                     _selectedProfileGameName,
                     StringComparison.OrdinalIgnoreCase)));
            if (matchingHistory is null || string.IsNullOrWhiteSpace(matchingHistory.IconBase64))
            {
                return;
            }

            try
            {
                byte[] icon = Convert.FromBase64String(matchingHistory.IconBase64);
                if (icon.Length == 0)
                {
                    return;
                }

                SelectedFriendGameImage.Source = new Bitmap(new MemoryStream(icon));
                SelectedFriendGameImage.IsVisible = true;
            }
            catch (FormatException)
            {
                // Invalid API artwork is ignored; the title initial remains visible.
            }
        }

        private static bool TryParseTitleId(string titleId, out ulong value)
        {
            if (string.IsNullOrWhiteSpace(titleId))
            {
                value = 0;
                return false;
            }

            string normalized = titleId.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? titleId[2..] : titleId;
            return ulong.TryParse(normalized, System.Globalization.NumberStyles.HexNumber, null, out value)
                || ulong.TryParse(normalized, System.Globalization.NumberStyles.Integer, null, out value);
        }

        private void BackToFriends_Click(object sender, RoutedEventArgs e)
        {
            FriendProfileScroll.IsVisible = false;
            _selectedPanel.IsVisible = true;
            FriendsListScroll.IsVisible = _selectedPanel == FriendsTab;
            AddFriendPanel.IsVisible = _selectedPanel == FriendsTab;
            _selectedProfileIsFriend = false;
            FriendsSectionTitle.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_FriendList];
            if (_profileReturnToRecentlyMet)
            {
                _profileReturnToRecentlyMet = false;
                SetSelectedPanel(ActivityTab);
                return;
            }

            _profileReturnToRecentlyMet = false;
        }

        private IGamepad GetNavigationGamepad()
        {
            Ryujinx.Input.HLE.InputManager inputManager = RyujinxApp.MainWindow?.InputManager;
            if (inputManager?.GamepadDriver == null)
            {
                return null;
            }

            Ryujinx.Common.Configuration.Hid.InputConfig config = RyujinxApp.MainWindow.ViewModel.AppHost?.NpadManager?.GetPlayerInputConfigByIndex(0);
            string targetId = config is Ryujinx.Common.Configuration.Hid.Controller.StandardControllerInputConfig ? config.Id : null;

            if (string.IsNullOrEmpty(targetId))
            {
                targetId = inputManager.GamepadDriver.GetGamepads().FirstOrDefault(gamepad => gamepad.IsConnected)?.Id;
            }

            if (string.IsNullOrEmpty(targetId))
            {
                _navigationGamepad?.Dispose();
                _navigationGamepad = null;
                _navigationGamepadId = null;
                return null;
            }

            if (_navigationGamepad is { IsConnected: true } && _navigationGamepadId == targetId)
            {
                return _navigationGamepad;
            }

            _navigationGamepad?.Dispose();
            _navigationGamepad = null;
            _navigationGamepadId = targetId;

            try
            {
                _navigationGamepad = inputManager.GamepadDriver.GetGamepad(targetId);
                if (_navigationGamepad != null && config != null)
                {
                    _navigationGamepad.SetConfiguration(config);
                }
            }
            catch
            {
                _navigationGamepad = null;
            }

            return _navigationGamepad;
        }

        private void PollDashboardGamepad()
        {
            IGamepad gamepad = GetNavigationGamepad();
            if (gamepad == null)
            {
                bool closeDashboard = _closeDashboardOnBackRelease;
                _closeDashboardOnBackRelease = false;
                ResetNavigationButtons();
                if (closeDashboard)
                {
                    CloseRequested?.Invoke(this, EventArgs.Empty);
                }

                return;
            }

            GamepadStateSnapshot snapshot = gamepad.GetMappedStateSnapshot();
            (float stickX, float stickY) = snapshot.GetStick(StickInputId.Left);
            (_, float rightStickY) = snapshot.GetStick(StickInputId.Right);
            bool up = snapshot.IsPressed(GamepadButtonInputId.DpadUp) || stickY > 0.5f;
            bool down = snapshot.IsPressed(GamepadButtonInputId.DpadDown) || stickY < -0.5f;
            bool right = snapshot.IsPressed(GamepadButtonInputId.DpadRight) || stickX > 0.5f;
            bool left = snapshot.IsPressed(GamepadButtonInputId.DpadLeft) || stickX < -0.5f;
            // On the launcher the console layout uses B to activate and A to return. While a
            // title is running, honor the swapped in-game A/B mapping for dashboard navigation.
            bool confirm = snapshot.IsPressed(_isGameRunningContext ? GamepadButtonInputId.A : GamepadButtonInputId.B);
            bool back = snapshot.IsPressed(_isGameRunningContext ? GamepadButtonInputId.B : GamepadButtonInputId.A);
            bool showingFriend = FriendProfileScroll.IsVisible && !ReportOverlay.IsVisible;

            if (_closeDashboardOnBackRelease)
            {
                _navigationBackDown = back;
                if (!back)
                {
                    _closeDashboardOnBackRelease = false;
                    CloseRequested?.Invoke(this, EventArgs.Empty);
                }

                return;
            }

            ScrollSelectedPanel(rightStickY);

            if (ReportOverlay.IsVisible)
            {
                if (back && !_navigationBackDown)
                {
                    ReportCancel_Click(this, null);
                }
                else if (up && !_navigationUpDown)
                {
                    MoveContentFocus(0, -1);
                }
                else if (down && !_navigationDownDown)
                {
                    MoveContentFocus(0, 1);
                }
                else if (left && !_navigationLeftDown)
                {
                    MoveContentFocus(-1, 0);
                }
                else if (right && !_navigationRightDown)
                {
                    MoveContentFocus(1, 0);
                }
                else if (confirm && !_navigationConfirmDown)
                {
                    ActivateFocusedContentControl();
                }
            }
            else if (ReportProblemTab.IsVisible && back && !_navigationBackDown)
            {
                CancelProblemReport_Click(this, null);
            }
            else if (showingFriend && back && !_navigationBackDown)
            {
                BackToFriends_Click(this, null);
                Dispatcher.UIThread.Post(FocusFirstContentControl);
            }
            else if (showingFriend)
            {
                if (up && !_navigationUpDown)
                    MoveContentFocus(0, -1);
                else if (down && !_navigationDownDown)
                    MoveContentFocus(0, 1);
                else if (left && !_navigationLeftDown)
                    MoveContentFocus(-1, 0);
                else if (right && !_navigationRightDown)
                    MoveContentFocus(1, 0);
                else if (confirm && !_navigationConfirmDown)
                    ActivateFocusedContentControl();
            }
            else if (_navigatingSidebar)
            {
                if (up && !_navigationUpDown)
                {
                    MovePanelSelection(-1);
                    FocusSelectedNavigationButton();
                }
                else if (down && !_navigationDownDown)
                {
                    MovePanelSelection(1);
                    FocusSelectedNavigationButton();
                }
                if ((right && !_navigationRightDown) || (confirm && !_navigationConfirmDown))
                {
                    ActivateSelectedCategory();
                }
                else if (back && !_navigationBackDown)
                {
                    _closeDashboardOnBackRelease = true;
                }
            }
            else
            {
                if (back && !_navigationBackDown)
                {
                    _navigatingSidebar = true;
                    FocusSelectedNavigationButton();
                }
                else if (up && !_navigationUpDown)
                {
                    MoveContentFocus(0, -1);
                }
                else if (down && !_navigationDownDown)
                {
                    MoveContentFocus(0, 1);
                }
                else if (left && !_navigationLeftDown)
                {
                    MoveContentFocus(-1, 0);
                }
                else if (right && !_navigationRightDown)
                {
                    MoveContentFocus(1, 0);
                }
                else if (confirm && !_navigationConfirmDown)
                {
                    ActivateFocusedContentControl();
                }
            }

            _navigationUpDown = up;
            _navigationDownDown = down;
            _navigationLeftDown = left;
            _navigationRightDown = right;
            _navigationConfirmDown = confirm;
            _navigationBackDown = back;
        }

        private void ScrollSelectedPanel(float rightStickY)
        {
            if (Math.Abs(rightStickY) < 0.2f)
            {
                return;
            }

            Control focusRoot = GetContentFocusRoot();
            IEnumerable<ScrollViewer> scrollViewers = focusRoot is ScrollViewer rootScrollViewer
                ? new[] { rootScrollViewer }.Concat(focusRoot.GetLogicalDescendants().OfType<ScrollViewer>())
                : focusRoot.GetLogicalDescendants().OfType<ScrollViewer>();
            ScrollViewer scrollViewer = scrollViewers
                .FirstOrDefault(viewer => IsVisibleInLogicalTree(viewer) && viewer.Extent.Height > viewer.Viewport.Height);

            if (scrollViewer == null)
            {
                return;
            }

            double maxOffset = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
            double offsetY = Math.Clamp(scrollViewer.Offset.Y - rightStickY * 45, 0, maxOffset);
            scrollViewer.Offset = new Vector(scrollViewer.Offset.X, offsetY);
        }

        private List<Control> GetVisibleFocusableControls()
        {
            return GetContentFocusRoot().GetLogicalDescendants()
                .OfType<Control>()
                .Where(control => control.Focusable && control.IsEnabled && IsVisibleInLogicalTree(control))
                .ToList();
        }

        private Control GetContentFocusRoot() => ReportOverlay.IsVisible
            ? ReportOverlay
            : FriendProfileScroll.IsVisible ? FriendProfileScroll : _selectedPanel;

        private static bool IsVisibleInLogicalTree(ILogical logical)
        {
            for (ILogical current = logical; current != null; current = current.LogicalParent)
            {
                if (current is Control control && !control.IsVisible)
                {
                    return false;
                }
            }

            return true;
        }

        private void FocusFirstContentControl()
        {
            List<Control> controls = GetVisibleFocusableControls();
            _contentFocusIndex = 0;
            controls.FirstOrDefault()?.Focus(NavigationMethod.Directional);
        }

        private void MoveContentFocus(int horizontalDirection, int verticalDirection)
        {
            List<Control> controls = GetVisibleFocusableControls();
            if (controls.Count == 0)
            {
                return;
            }

            int focusedIndex = controls.FindIndex(control => control.IsFocused);
            if (focusedIndex < 0)
            {
                focusedIndex = Math.Clamp(_contentFocusIndex, 0, controls.Count - 1);
            }
            Control current = controls[focusedIndex];
            Control focusRoot = GetContentFocusRoot();
            Point? currentCenter = current.TranslatePoint(new Point(current.Bounds.Width / 2, current.Bounds.Height / 2), focusRoot);
            if (currentCenter is null)
            {
                return;
            }

            Control candidate = null;
            double bestScore = double.PositiveInfinity;
            for (int index = 0; index < controls.Count; index++)
            {
                Control control = controls[index];
                if (control == current)
                {
                    continue;
                }

                Point? point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), focusRoot);
                if (point is null)
                {
                    continue;
                }

                double dx = point.Value.X - currentCenter.Value.X;
                double dy = point.Value.Y - currentCenter.Value.Y;
                double primary;
                double cross;
                if (horizontalDirection != 0)
                {
                    if (dx * horizontalDirection <= 1)
                    {
                        continue;
                    }
                    primary = Math.Abs(dx);
                    cross = Math.Abs(dy);
                }
                else
                {
                    if (dy * verticalDirection <= 1)
                    {
                        continue;
                    }
                    primary = Math.Abs(dy);
                    cross = Math.Abs(dx);
                }

                double score = primary + cross * 1.5;
                if (score < bestScore)
                {
                    bestScore = score;
                    candidate = control;
                    _contentFocusIndex = index;
                }
            }

            candidate?.Focus(NavigationMethod.Directional);
        }

        private void ActivateFocusedContentControl()
        {
            List<Control> controls = GetVisibleFocusableControls();
            if (controls.Count == 0)
            {
                return;
            }

            int focused = controls.FindIndex(control => control.IsFocused);
            if (focused >= 0)
            {
                _contentFocusIndex = focused;
            }

            Control selected = controls[_contentFocusIndex % controls.Count];
            if (selected is Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else
            {
                selected.Focus(NavigationMethod.Directional);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (FriendProfileScroll.IsVisible)
                {
                    FocusFirstContentControl();
                }
            });
        }

        private void FocusSelectedNavigationButton()
        {
            GetNavigationButtons()[_selectedNavigationIndex].Focus(NavigationMethod.Directional);
        }

        private void MovePanelSelection(int direction)
        {
            Button[] buttons = GetNavigationButtons();
            _selectedNavigationIndex = (_selectedNavigationIndex + direction + buttons.Length) % buttons.Length;
        }

        private void ActivateSelectedCategory()
        {
            _navigatingSidebar = false;
            switch (_selectedNavigationIndex)
            {
                case 0: SelectAccountTab(this, null); break;
                case 1: SelectFriendsTab(this, null); break;
                case 2: SelectRequestsTab(this, null); break;
                case 3: SelectLobbyTab(this, null); break;
                case 4: SelectActivityTab(this, null); break;
                case 5: ReportProblem_Click(this, null); return;
                case 6: SelectEmulationTab(this, null); break;
            }

            _navigatingSidebar = false;
            FocusFirstContentControl();
        }

        private Button[] GetNavigationButtons()
        {
            return _isGameRunningContext
                ? [AccountTabButton, FriendsTabButton, RequestsTabButton, LobbyTabButton, ActivityTabButton, ReportProblemButton, EmulationTabButton]
                : [AccountTabButton, FriendsTabButton, RequestsTabButton, LobbyTabButton, ActivityTabButton, ReportProblemButton];
        }

        private void ResetNavigationButtons()
        {
            _navigationUpDown = _navigationDownDown = _navigationLeftDown = _navigationRightDown = false;
            _navigationConfirmDown = _navigationBackDown = false;
        }

        private static void SetNavigationSelection(Button button, bool selected)
        {
            bool hasSelectedClass = button.Classes.Contains("selected");

            if (selected && !hasSelectedClass)
            {
                button.Classes.Add("selected");
            }
            else if (!selected && hasSelectedClass)
            {
                button.Classes.Remove("selected");
            }
        }

        private void CloseDashboard_Click(object sender, RoutedEventArgs e)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private async Task ConnectAccount()
        {
            string previousLinkedUid = OnlineAccount.ProfileUserId;

            (bool ok, string error) = await Ryujinx.Ava.UI.Windows.AccountDialog.ShowSignInAsync();
            if (ok)
            {
                bool bound = false;
                try
                {
                    (bound, error) = await Ryujinx.Ava.UI.Views.Main.MainMenuBarView.ApplyOpenPakAccountIdentityAsync(true, previousLinkedUid);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                if (!bound)
                {
                    if (string.IsNullOrEmpty(OnlineAccount.ProfileUserId))
                    {
                        OnlineAccount.RollbackSignIn(previousLinkedUid);
                    }

                    ShowStatus(FriendsStatusText, error, false);
                    return;
                }

                ShowStatus(FriendsStatusText, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileCuentaConectada], true);
                RefreshOwnStatus();
                _ = LoadProfileAsync();
                _ = LoadFriends();
                _ = LoadActivity();
                _ = LoadHistory();
            }
            else if (!string.IsNullOrEmpty(error) && error != "cancelled")
            {
                ShowStatus(FriendsStatusText, error, false);
            }
        }

        private async void SignOut_Click(object sender, RoutedEventArgs e)
        {
            bool confirm = await ContentDialogHelper.CreateConfirmationDialog(
                LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileSeCerraraTuSesionDe],
                LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileContinuar],
                LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogSignOutButton],
                LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_CancelButton],
                LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogSignOutButton]) == UserResult.Yes;

            if (!confirm)
            {
                return;
            }

            if (!OnlineNetworkManager.IsOpenPak)
            {
                await ExternalNetworkClient.SignOutAsync(OnlineNetworkManager.ActiveNetwork);
            }
            else
            {
                Ryujinx.Ava.UI.Views.Main.MainMenuBarView.SignOutActiveOpenPakAccount();
            }

            _friends.Clear();
            _requests.Clear();
            _history.Clear();
            _recent.Clear();
            _lobby.Clear();
            _invites.Clear();
            _syncedHistory.Clear();

            UpdateInviteCountBadge();
            RefreshOwnStatus();

            bool stillLinked = OnlineNetworkManager.IsOpenPak ? OnlineAccount.IsLinked : ExternalNetworkClient.IsActiveNetworkSignedIn;
            if (stillLinked)
            {
                _ = LoadProfileAsync();
                _ = LoadFriends();
                _ = LoadActivity();
                _ = LoadHistory();
                _ = LoadLobby();
            }
        }

        private async Task LoadFriends()
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                OnlineNetworkKind activeKind = OnlineNetworkManager.ActiveNetwork;
                string server = ExternalNetworkClient.GetActiveAccount(activeKind)?.Server ?? OnlineNetworkManager.DefaultServerUrl(activeKind);

                _friends.Clear();
                _requests.Clear();

                if (ExternalNetworkClient.IsActiveNetworkSignedIn)
                {
                    try
                    {
                        List<ExternalFriendEntry> extList = await ExternalNetworkClient.GetFriendsAsync(activeKind);
                        byte[][] avatars = await Task.WhenAll(extList.Select(e => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, e.AvatarUrl)));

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
                                CanBlock = activeKind == OnlineNetworkKind.Rustendo,
                            };

                            if (entry.Status == ExternalFriendStatus.IncomingRequest)
                            {
                                _requests.Add(model);
                            }
                            else if (entry.Status != ExternalFriendStatus.OutgoingRequest)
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
                    }
                    catch
                    {
                        // Network error: keep list empty cleanly.
                    }
                }

                UpdateInviteCountBadge();
                NoFriendsText.IsVisible = _friends.Count == 0;
                FriendRequestsSection.IsVisible = _requests.Count > 0;
                NoRequestsText.IsVisible = !GameInviteSection.IsVisible && _requests.Count == 0 && _invites.Count == 0;

                int extOnline = _friends.Count(friend => friend.IsOnline);
                SidebarOnlineCountText.Text = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_OnlineColon, extOnline);
                return;
            }

            (List<OnlineApi.Friend> friends, List<OnlineApi.Friend> requests) = await OnlineApi.GetSocialAsync();

            Fill(_friends, OrderFriendsByPriority(friends));
            Fill(_requests, requests);
            UpdateInviteCountBadge();
            RefreshGameInviteFriends(friends);
            NoFriendsText.IsVisible = _friends.Count == 0;
            FriendRequestsSection.IsVisible = _requests.Count > 0;
            NoRequestsText.IsVisible = !GameInviteSection.IsVisible && _requests.Count == 0 && _invites.Count == 0;

            if (FriendProfileScroll.IsVisible)
            {
                ulong selectedPid = (ulong)(SelectedFriendRemoveButton.Tag ?? 0UL);
                OnlineFriendModel selected = _friends.FirstOrDefault(friend => friend.Pid == selectedPid);
                if (_selectedProfileIsFriend && selected is null)
                {
                    FriendProfileScroll.IsVisible = false;
                    FriendsListScroll.IsVisible = _selectedPanel == FriendsTab;
                    _selectedPanel.IsVisible = true;
                    AddFriendPanel.IsVisible = _selectedPanel == FriendsTab;
                }
                else if (selected is not null)
                {
                    ShowFriendProfile(selected.Pid);
                    SelectedFriendFavoriteButton.Content = selected.Favorite ? "★" : "☆";
                    SelectedFriendFavoriteButton.Foreground = selected.Favorite ? Brush.Parse("#F5C518") : Brush.Parse("#FFCCCCCC");
                }
            }

            int online = _friends.Count(friend => friend.IsOnline);
            SidebarOnlineCountText.Text = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_OnlineColon, online);
        }

        private void RefreshGameInviteFriends(List<OnlineApi.Friend> friends)
        {
            if (_gameInvitationRequest == null)
            {
                return;
            }

            IEnumerable<OnlineApi.Friend> eligible = friends.Where(friend => friend.IsOnline);
            if (_gameInvitationRequest.Mode == 9)
            {
                eligible = eligible.Where(friend => _gameInvitationRequest.AccountIds.Contains(friend.Pid));
            }

            List<OnlineApi.Friend> ordered = OrderFriendsByPriority(eligible.ToList());
            HashSet<ulong> eligiblePids = ordered.Select(friend => friend.Pid).ToHashSet();
            _selectedGameInviteRecipients.IntersectWith(eligiblePids);
            Fill(_gameInviteFriends, ordered);
            foreach (OnlineFriendModel friend in _gameInviteFriends)
            {
                bool requestedByApplet = _gameInvitationRequest.Mode == 9 &&
                    _gameInvitationRequest.AccountIds.Contains(friend.Pid) &&
                    _selectedGameInviteRecipients.Count < Math.Min(_gameInvitationRequest.RecipientLimit, 15);
                if (requestedByApplet)
                {
                    _selectedGameInviteRecipients.Add(friend.Pid);
                }

                friend.IsSelected = _selectedGameInviteRecipients.Contains(friend.Pid);
            }

            GameInviteStatusText.Text = ordered.Count == 0
                ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardNoOnlineFriends]
                : LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_DashboardChooseOnlineFriendsFormat, Math.Min(_gameInvitationRequest.RecipientLimit, 15));
            SendGameInviteButton.IsEnabled = _selectedGameInviteRecipients.Count > 0;
            NoRequestsText.IsVisible = false;
        }

        private static List<OnlineApi.Friend> OrderFriendsByPriority(IEnumerable<OnlineApi.Friend> friends)
        {
            static int Priority(OnlineApi.Friend friend)
            {
                if (!friend.IsOnline) return 4;
                bool playing = !string.IsNullOrWhiteSpace(friend.AppId);
                if (friend.Favorite) return playing ? 0 : 1;
                return playing ? 2 : 3;
            }

            return friends.OrderBy(Priority)
                .ThenBy(friend => friend.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private async Task LoadActivity()
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                _recentCodes.Clear();
                _recent.Clear();

                if (OnlineNetworkManager.ActiveNetwork == OnlineNetworkKind.Rustendo && ExternalNetworkClient.IsActiveNetworkSignedIn)
                {
                    try
                    {
                        string server = ExternalNetworkClient.GetActiveAccount(OnlineNetworkKind.Rustendo)?.Server ?? OnlineNetworkManager.DefaultServerUrl(OnlineNetworkKind.Rustendo);
                        List<ExternalRecentPlayer> extRecent = await ExternalNetworkClient.GetRecentPlayersAsync(OnlineNetworkKind.Rustendo);
                        byte[][] avatars = await Task.WhenAll(extRecent.Select(r => ExternalNetworkClient.DownloadAvatarByUrlAsync(server, r.AvatarUrl)));

                        for (int i = 0; i < extRecent.Count; i++)
                        {
                            ExternalRecentPlayer r = extRecent[i];
                            _recent.Add(new LobbyPlayerModel
                            {
                                Pid = r.Pid,
                                Name = r.Username,
                                Image = avatars[i],
                                Known = true,
                                IsFriend = _friends.Any(f => f.Pid == r.Pid),
                                GameName = ResolveGame(r.TitleId),
                                TitleId = r.TitleId ?? string.Empty,
                            });
                        }
                    }
                    catch
                    {
                    }
                }

                RecentText.IsVisible = _recent.Count == 0;
                return;
            }

            (List<OnlineApi.Friend> friends, _) = await OnlineApi.GetSocialAsync();
            // Recent encounters: people met online, with avatar fetched separately.
            List<OnlineApi.OnlinePlayer> recent = await OnlineApi.GetRecentPlayersAsync();

            _recentCodes.Clear();
            _recent.Clear();
            foreach (OnlineApi.OnlinePlayer p in recent)
            {
                byte[] avatar = await OnlineApi.GetAvatarAsync(p.Pid, p.AvatarUrl);

                if (!string.IsNullOrEmpty(p.FriendCode))
                {
                    _recentCodes[p.Pid] = p.FriendCode;
                }

                _recent.Add(new LobbyPlayerModel
                {
                    Pid = p.Pid,
                    Name = p.Name,
                    Image = avatar,
                    Known = p.Known,
                    IsFriend = p.Known && friends.Any(f => f.Pid == p.Pid),
                    IsMe = p.IsMe,
                    GameName = ResolveGame(p.TitleId),
                    TitleId = p.TitleId,
                    SeenAt = p.SeenAt,
                });
            }

            RecentText.IsVisible = _recent.Count == 0;
        }

        private async Task LoadHistory()
        {
            List<OnlineApi.HistoryItem> merged = OnlineNetworkManager.IsOpenPak
                ? await OnlineApi.SyncHistoryAsync(HistorySync.CollectLocalHistory())
                : HistorySync.CollectLocalHistory();

            if (merged.Count == 0 && _syncedHistory.Count > 0)
            {
                merged = _syncedHistory;
            }
            else
            {
                _syncedHistory = merged;
            }
            _history.Clear();
            foreach (OnlineApi.HistoryItem h in merged)
            {
                _history.Add(HistoryModel.Create(h, FormatPlayed(h.Seconds), FormatLast(h.LastPlayed)));
            }

            NoAccountHistoryText.IsVisible = _history.Count == 0;
        }

        private async Task LoadLobby()
        {
            if (!OnlineNetworkManager.IsOpenPak)
            {
                _lobby.Clear();
                _lobbyCodes.Clear();
                NoLobbyText.IsVisible = true;
                LobbyScroll.IsVisible = false;
                LobbyGameText.Text = "-";
                LobbyStateText.Text = "";
                return;
            }

            OnlineApi.OnlineLobby lobby = await OnlineApi.GetMyLobbyAsync();
            if (!lobby.InLobby)
            {
                _lobby.Clear();
                _lobbyCodes.Clear();
                NoLobbyText.IsVisible = true;
                LobbyScroll.IsVisible = false;
                LobbyGameText.Text = "-";
                LobbyStateText.Text = "";
                return;
            }

            NoLobbyText.IsVisible = false;
            LobbyScroll.IsVisible = true;
            LobbyGameText.Text = ResolveGame(lobby.TitleId);
            LocaleKeys? state = lobby.StateCode switch
            {
                "searching" => LocaleKeys.Dialog_OpenJinx_LobbyStateSearching,
                "matched" => LocaleKeys.Dialog_OpenJinx_LobbyStateMatched,
                _ => null,
            };
            LobbyStateText.Text = state is null
                ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_LobbyCountFormat, lobby.Count, lobby.Max)
                : LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_LobbyStateFormat, lobby.Count, lobby.Max, LocaleManager.Instance[state.Value]);

            (List<OnlineApi.Friend> friends, _) = await OnlineApi.GetSocialAsync();
            _lobby.Clear();
            _lobbyCodes.Clear();
            foreach (OnlineApi.OnlinePlayer player in lobby.Players)
            {
                if (!string.IsNullOrWhiteSpace(player.FriendCode))
                {
                    _lobbyCodes[player.Pid] = player.FriendCode;
                }

                _lobby.Add(new LobbyPlayerModel
                {
                    Pid = player.Pid,
                    Name = string.IsNullOrEmpty(player.Name) ? $"#{player.Pid}" : player.Name,
                    Image = await OnlineApi.GetAvatarAsync(player.Pid, player.AvatarUrl),
                    Known = player.Known,
                    Host = player.Host,
                    IsMe = player.IsMe,
                    IsFriend = friends.Any(friend => friend.Pid == player.Pid),
                    GameName = ResolveGame(player.TitleId),
                    TitleId = player.TitleId,
                });
            }
        }

        private void RefreshInvites()
        {
            Dispatcher.UIThread.Post(() =>
            {
                _invites.Clear();
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (OnlineApi.GameInvitation invite in GameInvites.Pending())
                {
                    _invites.Add(new GameInviteModel
                    {
                        Id = invite.Id,
                        Name = invite.SenderName,
                        FriendCode = _friends.FirstOrDefault(friend => friend.Pid == invite.SenderPid)?.FriendCode ?? "",
                        Detail = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_GameInviteLeftFormat,
                            GameInvites.GameName(invite.TitleId), Math.Max(1, (invite.ExpiresAt - now + 59) / 60)),
                        Image = _friends.FirstOrDefault(friend => friend.Pid == invite.SenderPid)?.Image,
                    });
                }
                UpdateInviteCountBadge();
                InvitesPanel.IsVisible = _invites.Count > 0;
                NoRequestsText.IsVisible = !GameInviteSection.IsVisible && _invites.Count == 0 && _requests.Count == 0;
            });
        }

        private void UpdateInviteCountBadge()
        {
            int pendingCount = _requests.Count + _invites.Count;
            InviteCountText.Text = pendingCount.ToString();
            InviteCountBadge.IsVisible = pendingCount > 0;
        }

        private void AcceptInvite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string id })
            {
                string error = GameInvites.Accept(id);
                if (error != null) ShowStatus(FriendsStatusText, error, false);
            }
        }

        private void DeclineInvite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string id }) GameInvites.Decline(id);
        }

        private async void AddLobbyFriend_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: ulong pid }) return;
            OnlineApi.OnlinePlayer player = (await OnlineApi.GetMyLobbyAsync()).Players.FirstOrDefault(item => item.Pid == pid);
            if (player is null || string.IsNullOrEmpty(player.FriendCode)) return;
            (bool ok, string message) = await OnlineApi.AddFriendAsync(player.FriendCode);
            ShowStatus(RecentStatusText, message, ok);
            if (ok) await LoadFriends();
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

        private static string ResolveGame(string titleId)
        {
            if (string.IsNullOrEmpty(titleId))
            {
                return "";
            }

            return OnlineGameNames.Resolve(titleId) ?? "";
        }

        private async Task AddFriend()
        {
            string code = AddFriendBox.Text?.Trim();
            if (string.IsNullOrEmpty(code))
            {
                return;
            }

            bool ok;
            string message;
            if (OnlineNetworkManager.IsOpenPak)
            {
                (ok, message) = await OnlineApi.AddFriendAsync(code);
            }
            else
            {
                try
                {
                    await ExternalNetworkClient.AddFriendAsync(OnlineNetworkManager.ActiveNetwork, code);
                    ok = true;
                    message = "Friend request sent.";
                }
                catch (Exception ex)
                {
                    ok = false;
                    message = ex.Message;
                }
            }
            ShowStatus(FriendsStatusText, message, ok);

            if (ok)
            {
                AddFriendBox.Text = "";
                await LoadFriends();
            }
        }

        private async void AcceptRequest_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                if (OnlineNetworkManager.IsOpenPak)
                {
                    await OnlineApi.AcceptFriendAsync(pid);
                }
                else
                {
                    OnlineFriendModel req = _requests.FirstOrDefault(r => r.Pid == pid);
                    await ExternalNetworkClient.AcceptFriendAsync(OnlineNetworkManager.ActiveNetwork, pid, req?.FriendCode);
                }

                await LoadFriends();
            }
        }

        private async void DeclineRequest_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                if (OnlineNetworkManager.IsOpenPak)
                {
                    await OnlineApi.DeclineFriendAsync(pid);
                }
                else
                {
                    OnlineFriendModel req = _requests.FirstOrDefault(r => r.Pid == pid);
                    await ExternalNetworkClient.DeclineFriendAsync(OnlineNetworkManager.ActiveNetwork, pid, req?.FriendCode);
                }

                await LoadFriends();
            }
        }

        private async void RemoveFriend_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                if (OnlineNetworkManager.IsOpenPak)
                {
                    await OnlineApi.RemoveFriendAsync(pid);
                }
                else
                {
                    OnlineFriendModel friend = _friends.FirstOrDefault(f => f.Pid == pid);
                    await ExternalNetworkClient.RemoveFriendAsync(OnlineNetworkManager.ActiveNetwork, pid, friend?.FriendCode);
                }

                await LoadFriends();
            }
        }

        private async void Favorite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ulong pid })
            {
                if (!OnlineNetworkManager.IsOpenPak)
                {
                    return;
                }

                bool newState = _friends.FirstOrDefault(f => f.Pid == pid) is not { Favorite: true };
                await OnlineApi.SetFavoriteAsync(pid, newState);
                await LoadFriends();
            }
        }

        private void ProfileFriendCode_PointerPressed(object sender, PointerPressedEventArgs e)
        {
            e.Handled = true;
        }

        private async void CopyProfileFriendCode_Click(object sender, RoutedEventArgs e)
        {
            string friendCode = OnlineNetworkManager.IsOpenPak
                ? OnlineAccount.FriendCode
                : ExternalNetworkClient.ActiveForCurrentNetwork?.FriendCode;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null && !string.IsNullOrWhiteSpace(friendCode))
            {
                await clipboard.SetTextAsync(friendCode);
            }
        }

        private async void CopyFriendCode_Click(object sender, RoutedEventArgs e)
        {
            string friendCode = SelectedFriendCode.Text;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null && !string.IsNullOrWhiteSpace(friendCode))
            {
                await clipboard.SetTextAsync(friendCode);
                ShowStatus(FriendsStatusText, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DashboardFriendCodeCopied], true);
            }
        }

        // ============================================================ [OpenPak]
        // ============================================================

        private async void AddRecentFriend_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: ulong pid })
            {
                return;
            }

            if (!_recentCodes.TryGetValue(pid, out string code) || string.IsNullOrEmpty(code))
            {
                ShowStatus(RecentStatusText, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileNoHayUnCodigoDe], false);

                return;
            }

            (bool ok, string message) = await OnlineApi.AddFriendAsync(code);
            ShowStatus(RecentStatusText, message, ok);

            if (ok)
            {
                _ = LoadFriends();
            }
        }

        private void Report_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: ulong pid })
            {
                return;
            }

            LobbyPlayerModel player = _recent.FirstOrDefault(p => p.Pid == pid)
                ?? _lobby.FirstOrDefault(p => p.Pid == pid);
            OnlineFriendModel friend = _friends.FirstOrDefault(item => item.Pid == pid);
            Control returnPanel = FriendProfileScroll.IsVisible
                ? (_profileReturnToRecentlyMet ? ActivityTab : FriendsTab)
                : ActivityTab.IsVisible ? ActivityTab : LobbyTab;
            OpenPlayerReport(
                pid,
                player?.Name ?? friend?.Name,
                player?.SeenLine ?? friend?.StatusText,
                player?.Image ?? friend?.Image,
                returnPanel);
        }

        private void OpenPlayerReport(ulong pid, string name, string detail, byte[] image, Control returnPanel)
        {
            _reportReturnPanel = returnPanel;
            _reportTarget = pid;
            _reportReason = "";

            ReportTargetText.Text = name ?? $"#{pid}";
            ReportTargetSubText.Text = detail ?? "";
            ReportInitialText.Text = string.IsNullOrEmpty(name) ? "?" : name[..1].ToUpperInvariant();
            PlaceAvatar(image);

            ReportCommentBox.Text = "";
            ShowReportStep1();

            ShowStatus(RecentStatusText, "", true);
            ReportOverlay.IsVisible = true;
            _selectedPanel = ReportOverlay;
            _navigatingSidebar = false;
            Dispatcher.UIThread.Post(FocusFirstContentControl);
        }

        private void PlaceAvatar(byte[] octets)
        {
            if (octets is not { Length: > 0 })
            {
                ReportAvatarImage.Source = null;
                ReportAvatarImage.IsVisible = false;
                ReportInitialText.IsVisible = true;

                return;
            }

            try
            {
                using MemoryStream flujo = new(octets);
                ReportAvatarImage.Source = new Bitmap(flujo);
                ReportAvatarImage.IsVisible = true;
                ReportInitialText.IsVisible = false;
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] avatar decode failed: {ex.Message}");
                ReportAvatarImage.IsVisible = false;
                ReportInitialText.IsVisible = true;
            }
        }

        private void ShowReportStep1()
        {
            ReportModalSubtitleText.IsVisible = true;
            ReportReasonScroll.IsVisible = true;
            ReportChosenBox.IsVisible = false;
            ReportCommentArea.IsVisible = false;
            ReportBackButton.IsVisible = false;
            ReportSendButton.IsVisible = false;
            ShowStatus(ModalReportStatus, "", true);
        }

        private void ReportReason_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string reason } || !_reportReasons.Any(m => m.Id == reason))
            {
                return;
            }

            var details = _reportReasons.First(m => m.Id == reason);
            _reportReason = reason;

            ReportChosenText.Text = details.Title;
            ReportChosenDescText.Text = details.Desc;
            ReportCommentBox.Watermark = details.Hint;

            ReportModalSubtitleText.IsVisible = false;
            ReportReasonScroll.IsVisible = false;
            ReportChosenBox.IsVisible = true;
            ReportCommentArea.IsVisible = true;
            ReportBackButton.IsVisible = true;
            ReportSendButton.IsVisible = true;
            ReportCommentBox.Focus();
        }

        private void ReportBack_Click(object sender, RoutedEventArgs e)
        {
            _reportReason = "";
            ShowReportStep1();
        }

        private void ReportCancel_Click(object sender, RoutedEventArgs e) => CloseModal();

        private void CloseModal()
        {
            _reportTarget = 0;
            _reportReason = "";
            ReportOverlay.IsVisible = false;
            SetSelectedPanel(_reportReturnPanel ?? ActivityTab, closeProfile: false);
            _navigatingSidebar = false;
            Dispatcher.UIThread.Post(FocusFirstContentControl);
        }

        private async void ReportSend_Click(object sender, RoutedEventArgs e)
        {
            if (_reportTarget == 0 || string.IsNullOrEmpty(_reportReason))
            {
                return;
            }

            ulong targetId = _reportTarget;

            ReportSendButton.IsEnabled = false;
            (bool ok, string error) = await OnlineApi.ReportPlayerAsync(targetId, _reportReason, ReportCommentBox.Text ?? "");
            ReportSendButton.IsEnabled = true;

            if (ok)
            {
                CloseModal();
                ShowStatus(RecentStatusText, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileReporteEnviadoGracias], true);

                return;
            }

            string message = error switch
            {
                "not_encountered" => LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileNoSePudoConfirmarQue],
                "quota" => LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileYaHasEnviadoDemasiadosReportes],
                _ => LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_NxProfileElReporteNoSePudo, error),
            };

            Logger.Info?.Print(LogClass.Application, $"[OpenJinx] report refused: {error}");
            ShowStatus(ModalReportStatus, message, false);
        }

        private static void ShowStatus(TextBlock target, string text, bool ok)
        {
            target.Text = text;
            target.Foreground = Brush.Parse(ok ? "#3EE8C8" : "#E8333E");
            target.IsVisible = !string.IsNullOrEmpty(text);
        }

        private static string FormatPlayed(long seconds)
        {
            if (seconds < 60)
            {
                return LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileUnInstante];
            }
            if (seconds < 3600)
            {
                return $"{seconds / 60} min";
            }
            long hours = seconds / 3600;
            return hours <= 1 ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileHoraMas] : LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_NxProfileHeureCourte, hours);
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
                return LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileHoy];
            }
            if (days == 1)
            {
                return LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileAyer];
            }
            if (days < 30)
            {
                return LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_NxProfileHaceDias, days);
            }
            int months = days / 30;
            return months == 1 ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_NxProfileHaceMes] : LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_NxProfileHaceMeses, months);
        }
    }
}
