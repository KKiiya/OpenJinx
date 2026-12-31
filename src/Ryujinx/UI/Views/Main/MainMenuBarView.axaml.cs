using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Gommon;
using LibHac.Common;
using LibHac.Ns;
using Ryujinx.Ava.Common;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Ava.Systems.Configuration;
using Ryujinx.Ava.UI.Controls;
using Ryujinx.Ava.UI.Helpers;
using Ryujinx.Ava.UI.ViewModels;
using Ryujinx.Ava.UI.Views.Dialog;
using Ryujinx.Ava.UI.Windows;
using Ryujinx.Ava.Utilities;
using FluentAvalonia.UI.Controls;
using SkiaSharp;
using System.Net.Http;
using System.Text.Json;
using System.Text;
using Ryujinx.Common;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Network;
using Ryujinx.Common.Logging;
using Ryujinx.Online;
using Ryujinx.Common.Helper;
using Ryujinx.Common.Utilities;
using Ryujinx.HLE.HOS.Services.Nfc.AmiiboDecryption;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Ryujinx.Ava.UI.Views.Main
{
    public partial class MainMenuBarView : RyujinxControl<MainWindowViewModel>
    {
        public MainWindow Window { get; private set; }

        public MainMenuBarView()
        {
            InitializeComponent();

            ToggleFileTypesMenuItem.ItemsSource = GenerateToggleFileTypeItems();
            ChangeLanguageMenuItem.ItemsSource = GenerateLanguageMenuItems();
            MiiEditorMenuItem.Command = Commands.Create(OpenMiiEditor);
            CloseRyujinxMenuItem.Command = Commands.Create(() => Window?.Close());
            OpenSettingsMenuItem.Command = Commands.Create(OpenSettings);
            PauseEmulationMenuItem.Command = Commands.Create(() => ViewModel.AppHost?.Pause());
            ResumeEmulationMenuItem.Command = Commands.Create(() => ViewModel.AppHost?.Resume());
            StopEmulationMenuItem.Command = Commands.Create(() => ViewModel.AppHost?.ShowExitPrompt().OrCompleted());
            RestartEmulationMenuItem.Command = Commands.Create(() => ViewModel.RestartEmulation());
            XCITrimmerMenuItem.Command = Commands.Create(XciTrimmerView.Show);
            HomeMenuMenuItem.Command = Commands.Create(() => Window?.LaunchHomeMenu());
            PostPrinterMenuItem.Command = Commands.Create(() => PostPrinterWindow.Open(Window));
            InGamePostPrinterMenuItem.Command = Commands.Create(() => PostPrinterWindow.Open(Window));
            // [OpenPak, diagnostics] Where every thread of the console is, written to the log.
            OpenPakDiagnosticMenuItem.Command = Commands.Create(() =>
            {
                // the device read here (the interface's thread), the threads written elsewhere
                var device = ViewModel.AppHost?.Device;

                if (device != null)
                {
                    System.Threading.Tasks.Task.Run(device.DumpGuestThreads);
                }
            });
            OpenPakLoginMenuItem.Command = Commands.Create(OpenOpenPakAccount);
            NetworkOpenPakMenuItem.Command = Commands.Create(() => SwitchOnlineNetwork(OnlineNetworkKind.OpenPak));
            NetworkRustendoMenuItem.Command = Commands.Create(() => SwitchOnlineNetwork(OnlineNetworkKind.Rustendo));
            NetworkPandoMenuItem.Command = Commands.Create(() => SwitchOnlineNetwork(OnlineNetworkKind.Pando));
            NetworkLinkSolMenuItem.Command = Commands.Create(() => SwitchOnlineNetwork(OnlineNetworkKind.LinkSol));
            UpdateNetworkMenuHeaders();
            OnlineTopMenuItem.SubmenuOpened += (_, _) => UpdateNetworkMenuHeaders();
            OnlineNetworkManager.ActiveNetworkChanged += _ => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateNetworkMenuHeaders);
            Ryujinx.Common.TitleIDs.CurrentApplication.Event += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateNetworkMenuHeaders);
            HomeMenuSettingsMenuItem.Command = Commands.Create(HomeMenuWindow.Open);
            OpenPakFriendsMenuItem.Command = Commands.Create(async () =>
            {
                if (await AccountPicker.EnsureChosen(Window))
                {
                    FriendsWindow.Open();
                }
            });
            OpenPakLobbyMenuItem.Command = Commands.Create(async () =>
            {
                if (await AccountPicker.EnsureChosen(Window))
                {
                    LobbyWindow.Open(0);
                }
            });
            OpenPakRecentMenuItem.Command = Commands.Create(async () =>
            {
                if (await AccountPicker.EnsureChosen(Window))
                {
                    LobbyWindow.Open(1);
                }
            });
            OpenPakReportMenuItem.Command = Commands.Create(() => ReportWindow.Open());
            AboutWindowMenuItem.Command = Commands.Create(AboutView.Show);
            CompatibilityListMenuItem.Command = Commands.Create(() => CompatibilityListWindow.Show());
            LdnGameListMenuItem.Command = Commands.Create(() => LdnGamesListWindow.Show());

            UpdateMenuItem.Command = MainWindowViewModel.UpdateCommand;

            FaqMenuItem.Command =
                SetupGuideMenuItem.Command =
                    LdnGuideMenuItem.Command =
                        OpenPakWikiMenuItem.Command =
                            OpenPakWebsiteMenuItem.Command =
                                OpenPakDiscordMenuItem.Command = Commands.Create<string>(OpenHelper.OpenUrl);

            WindowSize720PMenuItem.Command =
                WindowSize1080PMenuItem.Command =
                    WindowSize1440PMenuItem.Command =
                        WindowSize2160PMenuItem.Command = Commands.Create<string>(ChangeWindowSize);

            LocaleManager.Instance.LocaleChanged += OnLocaleChanged;
        }

        private void OnLocaleChanged()
        {
            ChangeLanguageMenuItem.ItemsSource = GenerateLanguageMenuItems();
            Menu.Close();
        }

        private IEnumerable<CheckBox> GenerateToggleFileTypeItems() =>
            Enum.GetValues<FileTypes>()
                .Select(it => (FileName: Enum.GetName(it)!, FileType: it))
                .Select(it =>
                    new CheckBox
                    {
                        Margin = new Thickness(10, 0, 0, 0),
                        Content = $".{it.FileName}",
                        IsChecked = it.FileType.GetConfigValue(ConfigurationState.Instance.UI.ShownFileTypes),
                        Command = Commands.Create(() => Window.ToggleFileType(it.FileName))
                    }
                );

        private static IEnumerable<MenuItem> GenerateLanguageMenuItems()
        {
            const string LanguagesPath = "Ryujinx/Assets/Languages.json";

            string languageJson = EmbeddedResources.ReadAllText(LanguagesPath);
            string currentLanguageCode = LocaleManager.Instance.CurrentLanguageCode;

            LanguagesJson languages = JsonHelper.Deserialize(languageJson, LanguagesJsonContext.Default.LanguagesJson);

            foreach ((string code, string language) in languages.Languages)
            {
                string languageName = string.IsNullOrEmpty(language) ? code : language;

                MenuItem menuItem = new()
                {
                    Padding = new Thickness(10, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Header = code == currentLanguageCode ? $"{languageName}  ✔" : languageName,
                    Command = Commands.Create(() => MainWindowViewModel.ChangeLanguage(code))
                };

                yield return menuItem;
            }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);

            if (TopLevel.GetTopLevel(this) is MainWindow window)
            {
                if (Window?.ViewModel != null)
                {
                    Window.ViewModel.PropertyChanged -= OnMainWindowViewModelPropertyChanged;
                }

                Window = window;
                DataContext = ViewModel = window.ViewModel;
                if (ViewModel != null)
                {
                    ViewModel.PropertyChanged += OnMainWindowViewModelPropertyChanged;
                }

                UpdateNetworkMenuHeaders();
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (ViewModel != null)
            {
                ViewModel.PropertyChanged -= OnMainWindowViewModelPropertyChanged;
            }

            base.OnDetachedFromVisualTree(e);
        }

        private void OnMainWindowViewModelPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsGameRunning))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(UpdateNetworkMenuHeaders);
            }
        }

        public async Task OpenSettings()
        {
            Window.SettingsWindow = new(Window.VirtualFileSystem, Window.ContentManager);

            Rainbow.Enable();

            if (ViewModel.SelectedApplication is null) // Checks if game data exists
            {
                await StyleableAppWindow.ShowAsync(Window.SettingsWindow);
            }
            else
            {
                bool customConfigExists = File.Exists(Program.GetDirGameUserConfig(ViewModel.SelectedApplication.IdString));

                if (!ViewModel.IsGameRunning || !customConfigExists)
                {
                    await Window.SettingsWindow.ShowDialog(Window); // The game is not running, or if the user configuration does not exist
                }
                else
                {
                    // If there is a custom configuration in the folder
                    await StyleableAppWindow.ShowAsync(new GameSpecificSettingsWindow(ViewModel, customConfigExists));
                }
            }

            Rainbow.Disable();
            Rainbow.Reset();

            Window.SettingsWindow = null;

            ViewModel.LoadConfigurableHotKeys();
        }

        public AppletMetadata MiiEditor => new(ViewModel.ContentManager, LocaleManager.Instance[LocaleKeys.MenuBar_Actions_MiiEditorButton], 0x0100000000001009);

        public async Task OpenMiiEditor()
        {
            if (!MiiEditor.CanStart(out ApplicationData appData, out BlitStruct<ApplicationControlProperty> nacpData))
                return;

            await ViewModel.LoadApplication(appData, ViewModel.IsFullScreen || ViewModel.StartGamesInFullscreen, nacpData);
        }

        private void ScanAmiiboMenuItem_AttachedToVisualTree(object sender, VisualTreeAttachmentEventArgs e)
        {
            if (sender is MenuItem)
                ViewModel.IsAmiiboRequested = ViewModel.AppHost.Device.System.SearchingForAmiibo(out _);
        }

        private void ScanBinAmiiboMenuItem_AttachedToVisualTree(object sender, VisualTreeAttachmentEventArgs e)
        {
            if (sender is MenuItem)
                ViewModel.IsAmiiboBinRequested = ViewModel.IsAmiiboRequested && AmiiboBinReader.HasAmiiboKeyFile;
        }

        private void SkylanderMenuItem_AttachedToVisualTree(object sender, VisualTreeAttachmentEventArgs e)
        {
            if (sender is MenuItem)
            {
                ViewModel.IsSkylanderRequested = ViewModel.AppHost.Device.System.SearchingForSkylander(out _);
                ViewModel.HasSkylander = ViewModel.AppHost.Device.System.HasSkylander(out _);
            }
        }

        private void ChangeWindowSize(string resolution)
        {
            (int resolutionWidth, int resolutionHeight) = resolution.Split(' ', 2)
                .Into(parts =>
                    (int.Parse(parts[0]), int.Parse(parts[1]))
                );

            // Correctly size window when 'TitleBar' is enabled (Nov. 14, 2024)
            double barsHeight = ((Window.StatusBarHeight + Window.MenuBarHeight) +
                (ConfigurationState.Instance.ShowOldUI ? (int)Window.TitleBar.Height : 0));

            double windowWidthScaled = (resolutionWidth * Program.WindowScaleFactor);
            double windowHeightScaled = ((resolutionHeight + barsHeight) * Program.WindowScaleFactor);

            Dispatcher.UIThread.Post(() =>
            {
                ViewModel.WindowState = WindowState.Normal;

                Window.Width = windowWidthScaled;
                Window.Height = windowHeightScaled;
            });
        }

        // [OpenPak beta] Creates a no-account GUEST online profile: mints the identity on the
        // server (a real persistent PID so online/friends/sync work) and creates/binds the local
        // Ryujinx profile so the player visibly plays as that profile. Shared by the first-run
        public static async Task<(bool ok, string message)> CreateGuestProfileAsync(string nickname)
        {
            string previousLinkedUid = OnlineAccount.ProfileUserId;

            (bool ok, string error) = await Ryujinx.Ava.UI.Windows.AccountDialog.ShowSignInAsync();
            if (!ok)
            {
                return (false, error);
            }

            try
            {
                (bool bound, string bindMessage) = await ApplyOpenPakIdentity(
                    RyujinxApp.MainWindow?.AccountManager,
                    RyujinxApp.MainWindow?.ViewModel?.LibHacHorizonManager?.RyujinxClient,
                    OnlineAccount.Username,
                    OnlineAccount.NexToken,
                    reuseActiveProfile: true,
                    previousLinkedUid);

                if (!bound)
                {
                    return (false, bindMessage);
                }
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(OnlineAccount.ProfileUserId))
                {
                    OnlineAccount.RollbackSignIn(previousLinkedUid);
                }

                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] local profile bind failed: {ex.Message}");
                return (false, ex.Message);
            }

            OnlineAccount.OnlineBlocked = false;
            return (true, "");
        }

        // [OpenPak] Startup heal for accounts linked WITHOUT a bound local profile. Earlier
        // OAuth logins saved the account but never bound/renamed a Ryujinx profile, so the
        // profile by ProfileServer) stopped matching the OpenPak identity, which let an
        // in-game pseudo diverge from the account. Called once at startup: if a link exists
        // but no local profile carries the account pseudo, apply the identity to the ACTIVE
        // profile (rename + avatar + Mii + "N" badge), preserving its save data. No-op when
        // nothing is linked or a matching profile is already bound.
        internal static async Task HealOpenPakProfileAsync()
        {
            if (!OnlineAccount.IsLinked)
            {
                return;
            }

            Ryujinx.HLE.HOS.Services.Account.Acc.AccountManager am = RyujinxApp.MainWindow?.AccountManager;
            if (am == null)
            {
                return;
            }

            try
            {
                Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile bound = FindBoundProfile(am);
                if (bound != null)
                {
                    string uid = bound.UserId.ToString();

                    if (am.LastOpenedUser?.UserId != bound.UserId)
                    {
                        am.OpenUser(bound.UserId);
                    }

                    OnlineAccount.ActivateForProfile(uid);
                    OnlineAccount.RefreshActiveMetadata();

                    if (string.Equals(bound.Name, OnlineAccount.Username, StringComparison.Ordinal))
                    {
                        _ = Task.Run(() => Ryujinx.Online.OnlineSession.Ensure(uid));
                        return; // already bound to a profile that carries the account pseudo
                    }
                }

                (bool healed, string healMessage) = await ApplyOpenPakIdentity(
                    am,
                    RyujinxApp.MainWindow?.ViewModel?.LibHacHorizonManager?.RyujinxClient,
                    OnlineAccount.Username,
                    OnlineAccount.NexToken,
                    reuseActiveProfile: true);

                if (!healed)
                {
                    Ryujinx.Common.Logging.Logger.Warning?.Print(
                        Ryujinx.Common.Logging.LogClass.Application,
                        $"[OpenJinx] startup profile heal failed: {healMessage}");
                }
            }
            catch (Exception ex)
            {
                Ryujinx.Common.Logging.Logger.Warning?.Print(
                    Ryujinx.Common.Logging.LogClass.Application,
                    $"[OpenJinx] startup profile heal failed: {ex.Message}");
            }
        }

        internal static void SignOutActiveOpenPakAccount()
        {
            OnlineAccount.Clear();

            // Signing out only removes the OpenPak account link. The local profile (and its
            // picture, Mii and saves) stays on the console as an unlinked profile, ready to be
            // reused if its owner signs in again from that profile.
            string nextUid = OnlineAccount.ProfileUserId;
            if (!string.IsNullOrEmpty(nextUid))
            {
                AccountPicker.OpenProfile(nextUid);
                OnlineAccount.RefreshActiveMetadata();

                if (Ryujinx.Online.OnlineSession.Enabled)
                {
                    _ = Ryujinx.Online.OnlineSession.EnsureAsync(nextUid);
                }
            }
        }

        public static async Task<(bool ok, string message)> ApplyOpenPakAccountIdentityAsync(bool reuseActiveProfile = true, string previousLinkedUid = null)
        {
            return await ApplyOpenPakIdentity(
                RyujinxApp.MainWindow?.AccountManager,
                RyujinxApp.MainWindow?.ViewModel?.LibHacHorizonManager?.RyujinxClient,
                OnlineAccount.Username,
                OnlineAccount.NexToken,
                reuseActiveProfile,
                previousLinkedUid);
        }

        // ApplyOpenPakIdentity ensures a dedicated Ryujinx user-profile exists for the
        // OpenPak account: created on first login (account pseudo + a random avatar, or
        // the profile saved on the account), reused afterwards, and set as the default /
        // the account is authoritative, so a profile saved on it is restored here.
        private static async Task<(bool ok, string message)> ApplyOpenPakIdentity(Ryujinx.HLE.HOS.Services.Account.Acc.AccountManager am, LibHac.HorizonClient client, string username, string sessionToken, bool reuseActiveProfile = false, string previousLinkedUid = null)
        {
            if (am == null)
            {
                return (false, LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GuestProfileCreateFailed]);
            }

            var profileInfo = await Ryujinx.Ava.Common.OnlineApi.GetProfileSyncAsync();
            string name = !string.IsNullOrEmpty(username) ? username : profileInfo.name;
            if (string.IsNullOrEmpty(name))
            {
                name = "OpenPak";
            }

            byte[] image = profileInfo.image is { Length: > 0 } ? profileInfo.image : GenerateRandomAvatar(name);

            byte[] miiBytes = Ryujinx.HLE.HOS.Services.Mii.OnlineMiiSync.CreateMii();

            Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile bound = FindBoundProfile(am);
            bool activeIsDefault = am.LastOpenedUser?.UserId == Ryujinx.HLE.HOS.Services.Account.Acc.AccountManager.DefaultUserId;
            bool canReuseActiveProfile = !OnlineWebAccount.ActiveNeedsFreshProfile &&
                (OnlineWebAccount.StoredCount <= 1 || !activeIsDefault);

            if (bound == null && reuseActiveProfile && canReuseActiveProfile && am.LastOpenedUser != null &&
                !OnlineAccount.BelongsToOtherAccount(am.LastOpenedUser.UserId.ToString()))
            {
                bound = am.LastOpenedUser;
            }

            Ryujinx.HLE.HOS.Services.Account.Acc.UserId uid;
            bool created = false;
            if (bound != null)
            {
                uid = bound.UserId;
                am.SetUserName(uid, name);
                am.SetUserImage(uid, image);
            }
            else
            {
                uid = new Ryujinx.HLE.HOS.Services.Account.Acc.UserId(Guid.NewGuid().ToString().Replace("-", string.Empty));
                am.AddUser(name, image, uid);
                created = true;
            }

            am.OpenUser(uid);

            bool miiOk = false;
            if (client != null && miiBytes != null)
            {
                try
                {
                    miiOk = Ryujinx.HLE.HOS.Services.Mii.OnlineMiiSync.InjectMii(client, miiBytes);
                    if (miiOk)
                    {
                        OnlineAccount.SetMiiData(Convert.ToBase64String(miiBytes));
                    }
                }
                catch
                {
                }
            }

            string uidText = uid.ToString();
            if (!string.Equals(OnlineAccount.ProfileUserId, uidText, StringComparison.OrdinalIgnoreCase) ||
                !Ryujinx.Online.OnlineSession.Linked(uidText))
            {
                (bool linked, string linkError) = await Ryujinx.Ava.Common.OnlineApi.LinkProfileAsync(uidText);
                if (!linked)
                {
                    Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] profile link failed: {linkError}");

                    bool nowBound = string.Equals(OnlineAccount.ProfileUserId, uidText, StringComparison.OrdinalIgnoreCase);
                    if (!nowBound)
                    {
                        if (created)
                        {
                            try
                            {
                                am.DeleteUser(uid);
                            }
                            catch
                            {
                            }
                        }

                        OnlineAccount.RollbackSignIn(previousLinkedUid);
                        return (false, string.IsNullOrEmpty(linkError) ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_GuestProfileCreateFailed] : linkError);
                    }
                }
            }

            string miiMsg = miiOk ? "\n" + LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ApplyIdentityMiiSyncedMessage] : "";
            string message = "\n" + (created
                ? LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_ApplyIdentityProfileCreatedFormat, name)
                : LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_ApplyIdentityProfileSyncedFormat, name)) + miiMsg;
            return (true, message);
        }

        private static string OpenPakBaseUrl()
        {
            return Ryujinx.Ava.Common.OnlineApi.SiteUrl();
        }

        // GenerateRandomAvatar builds a pleasant random profile picture (a diagonal
        // self-contained (no firmware needed). SkiaSharp ships with Ryujinx.
        private static byte[] GenerateRandomAvatar(string name)
        {
            const int size = 256;
            int seed = (name ?? string.Empty).GetHashCode() ^ Environment.TickCount;
            Random rnd = new(seed);

            float h = (float)rnd.NextDouble() * 360f;
            SKColor top = SKColor.FromHsv(h, 60f, 80f);
            SKColor bottom = SKColor.FromHsv((h + 28f) % 360f, 72f, 55f);

            using SKSurface surface = SKSurface.Create(new SKImageInfo(size, size));
            SKCanvas canvas = surface.Canvas;

            using (SKPaint grad = new())
            {
                grad.Shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0), new SKPoint(size, size),
                    new[] { top, bottom }, null, SKShaderTileMode.Clamp);
                canvas.DrawRect(new SKRect(0, 0, size, size), grad);
            }

            using (SKPaint silhouette = new() { Color = new SKColor(255, 255, 255, 46), IsAntialias = true })
            {
                canvas.DrawCircle(size / 2f, size * 0.40f, size * 0.18f, silhouette);              // head
                canvas.DrawOval(new SKRect(size * 0.24f, size * 0.60f, size * 0.76f, size * 1.06f), silhouette); // shoulders
            }

            using SKImage img = surface.Snapshot();
            using SKData data = img.Encode(SKEncodedImageFormat.Jpeg, 90);
            return data.ToArray();
        }

        private static Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile FindBoundProfile(Ryujinx.HLE.HOS.Services.Account.Acc.AccountManager am)
        {
            string stored = OnlineAccount.ProfileUserId;
            if (string.IsNullOrEmpty(stored))
                return null;

            foreach (Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile p in am.GetAllUsers())
            {
                if (p.UserId.ToString() == stored)
                    return p;
            }
            return null;
        }

        // [OpenPak] "OpenPak sign-in": log into an OpenPak account via the
        // account service, store it (OnlineAccount), so the next game launch presents
        // this account's persistent PID to the private NEX server (= play online as you).
        // settings panel when linked, or the login dialog when not.
        public async Task OpenOpenPakAccount()
        {
            bool forceRustendoAdd = false;
            while (true)
            {
                if (!OnlineNetworkManager.IsOpenPak)
                {
                    PanelNext rustendoNext = await ShowRustendoAccountPanel(forceRustendoAdd);
                    forceRustendoAdd = false;

                    if (rustendoNext == PanelNext.Add)
                    {
                        forceRustendoAdd = true;
                        continue;
                    }

                    if (rustendoNext == PanelNext.SwitchNetwork)
                    {
                        continue;
                    }

                    if (rustendoNext == PanelNext.Switch)
                    {
                        ulong? picked = await AccountPicker.Pick(Window, allowAdd: true);
                        if (picked == AccountPicker.AddAccount)
                        {
                            if (OnlineNetworkManager.IsOpenPak)
                            {
                                await SignInOpenPakAccount();
                            }
                            else
                            {
                                forceRustendoAdd = true;
                            }

                            continue;
                        }

                        if (picked is > 0)
                        {
                            continue;
                        }
                    }

                    return;
                }

                if (!OnlineAccount.IsLinked && OnlineAccount.Count > 0)
                {
                    OnlineAccount.Stored first = OnlineAccount.All.FirstOrDefault();
                    if (first != null && OnlineAccount.ActivateForProfile(first.ProfileUserId))
                    {
                        AccountPicker.OpenProfile(first.ProfileUserId);
                    }
                }

                int totalAccounts = OnlineAccount.Count + ExternalNetworkClient.GetAllAccounts().Count;

                if (OnlineAccount.IsLinked)
                {
                    PanelNext next = await ShowOpenPakAccountPanel();
                    if (next == PanelNext.SwitchNetwork)
                    {
                        continue;
                    }

                    if (next == PanelNext.Switch)
                    {
                        ulong? chosen = await AccountPicker.Pick(Window, allowAdd: true);
                        if (chosen == null)
                        {
                            return;
                        }

                        if (chosen == AccountPicker.AddAccount)
                        {
                            await SignInOpenPakAccount();
                        }

                        continue;
                    }

                    if (next == PanelNext.Add)
                    {
                        await SignInOpenPakAccount();
                        continue;
                    }

                    return;
                }

                await SignInOpenPakAccount();
                return;
            }
        }

        // What the account panel asks for once it closes.
        private enum PanelNext { None, Add, Switch, SwitchNetwork }

        private async Task AccountPanelThen()
        {
            switch (await ShowOpenPakAccountPanel())
            {
                case PanelNext.Add:
                    await SignInOpenPakAccount();
                    break;
                case PanelNext.Switch:
                case PanelNext.SwitchNetwork:
                    await OpenOpenPakAccount();
                    break;
            }
        }

        // OpenPak website account sign-in and profile binding.
        private async Task SignInOpenPakAccount()
        {
            string previousLinkedUid = OnlineAccount.ProfileUserId;

            (bool ok, string error) = await Ryujinx.Ava.UI.Windows.AccountDialog.ShowSignInAsync();
            if (!ok)
            {
                if (!string.IsNullOrEmpty(error) && error != "cancelled")
                {
                    await ContentDialogHelper.CreateErrorDialog(error);
                }

                return;
            }

            try
            {
                (bool bound, string idMsg) = await ApplyOpenPakIdentity(
                    Window?.AccountManager,
                    ViewModel?.LibHacHorizonManager?.RyujinxClient,
                    OnlineAccount.Username,
                    OnlineAccount.NexToken,
                    reuseActiveProfile: true,
                    previousLinkedUid);

                if (!bound)
                {
                    Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] account profile bind failed: {idMsg}");
                    await ContentDialogHelper.CreateErrorDialog(idMsg);
                    return;
                }

                Logger.Info?.Print(LogClass.Application, $"[OpenJinx] account signed in{idMsg}");
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(OnlineAccount.ProfileUserId))
                {
                    OnlineAccount.RollbackSignIn(previousLinkedUid);
                }

                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx] account profile bind failed: {ex.Message}");

                if (string.IsNullOrEmpty(OnlineAccount.ProfileUserId))
                {
                    return;
                }
            }

            await AccountPanelThen();
        }

        // Settings panel shown when an OpenPak account is already linked.
        private async Task<PanelNext> ShowOpenPakAccountPanel()
        {
            PanelNext next = PanelNext.None;

            byte[] avatar = null;
            try { (_, avatar) = await Ryujinx.Ava.Common.OnlineApi.GetProfileSyncAsync(); } catch { /* cosmetic */ }

            TextBlock status = new() { Text = "", TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 360, IsVisible = false };

            StackPanel panel = new()
            {
                Spacing = 10,
                MinWidth = 360,
                Children =
                {
                    new TextBlock { Text = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_AccountPanelConnectedAsFormat, OnlineAccount.Username), FontWeight = Avalonia.Media.FontWeight.Bold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new TextBlock { Text = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_AccountPanelFriendCodeFormat, OnlineAccount.FriendCode), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new TextBlock { Text = LocaleManager.Instance.UpdateAndGetDynamicValue(LocaleKeys.Dialog_OpenJinx_AccountPanelNetworkIdFormat, OnlineAccount.Pid), Foreground = Avalonia.Media.Brushes.Gray, FontSize = 12 },
                    MakeOpenSiteButton("Open my account on openpak.org", "/account"),
                    status,
                },
            };

            FAContentDialog dialog = null;

            panel.Children.Insert(0, BuildNetworkSwitchRow(OnlineNetworkKind.OpenPak, switched =>
            {
                OnlineNetworkManager.SetActiveNetwork(switched);
                next = PanelNext.SwitchNetwork;
                dialog?.Hide();
            }));

            bool gameRunning = OnlineNetworkManager.IsGameRunning || Window?.ViewModel?.IsGameRunning == true;
            string lockTip = gameRunning ? "Stop the running game before changing accounts." : null;
            StackPanel accounts = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            Button addAccount = new()
            {
                Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AccountPickerAdd],
                IsEnabled = !gameRunning,
            };
            ToolTip.SetTip(addAccount, lockTip);
            addAccount.Click += (_, _) => { next = PanelNext.Add; dialog?.Hide(); };
            accounts.Children.Add(addAccount);

            if (OnlineAccount.Count + ExternalNetworkClient.GetAllAccounts().Count > 1)
            {
                Button switchAccount = new()
                {
                    Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AccountPanelSwitchAccount],
                    IsEnabled = !gameRunning,
                };
                ToolTip.SetTip(switchAccount, lockTip);
                switchAccount.Click += (_, _) => { next = PanelNext.Switch; dialog?.Hide(); };
                accounts.Children.Add(switchAccount);
            }

            panel.Children.Insert(panel.Children.IndexOf(status), accounts);

            if (avatar is { Length: > 0 })
            {
                panel.Children.Insert(1, new Avalonia.Controls.Border
                {
                    Width = 76,
                    Height = 76,
                    CornerRadius = new Avalonia.CornerRadius(38),
                    ClipToBounds = true,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    Child = new Avalonia.Controls.Image
                    {
                        Source = new Avalonia.Media.Imaging.Bitmap(new System.IO.MemoryStream(avatar)),
                        Stretch = Avalonia.Media.Stretch.UniformToFill,
                    },
                });
            }

            dialog = new()
            {
                Title = "OpenPak Account",
                Content = panel,
                PrimaryButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogCloseButton],
                SecondaryButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogSignOutButton],
                IsSecondaryButtonEnabled = !gameRunning,
                DefaultButton = FAContentDialogButton.Primary,
            };

            // Disconnect inline (a second dialog after this one closes does not render
            // reliably): clear the link, confirm in-place, keep the dialog open.
            dialog.SecondaryButtonClick += (sender, args) =>
            {
                args.Cancel = true;

                SignOutActiveOpenPakAccount();

                if (OnlineAccount.IsLinked && OnlineAccount.Count > 0)
                {
                    next = PanelNext.Switch;
                    dialog?.Hide();
                    return;
                }

                status.IsVisible = true;
                status.Foreground = Avalonia.Media.Brushes.LightGreen;
                status.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AccountSignedOutMessage];
                sender.IsSecondaryButtonEnabled = false;
            };

            await ContentDialogHelper.ShowAsync(dialog);

            return next;
        }

        private static StackPanel BuildNetworkSwitchRow(OnlineNetworkKind current, Action<OnlineNetworkKind> onSelect)
        {
            StackPanel row = new()
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };

            bool gameRunning = OnlineNetworkManager.IsGameRunning;
            Button MakeNetBtn(OnlineNetworkKind kind)
            {
                bool active = kind == current;
                Avalonia.Media.Color accent = Avalonia.Media.Color.Parse(OnlineNetworkManager.BadgeHexColor(kind));
                Button btn = new()
                {
                    Content = (active ? "● " : "") + OnlineNetworkManager.DisplayName(kind),
                    Padding = new Avalonia.Thickness(12, 5),
                    IsEnabled = active || !gameRunning,
                };

                if (gameRunning && !active)
                {
                    ToolTip.SetTip(btn, "Stop the running game before switching online networks.");
                }

                if (active)
                {
                    btn.Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x40, accent.R, accent.G, accent.B));
                    btn.BorderBrush = new Avalonia.Media.SolidColorBrush(accent);
                }

                btn.Click += (_, _) =>
                {
                    if (!active)
                    {
                        onSelect(kind);
                    }
                };

                return btn;
            }

            row.Children.Add(MakeNetBtn(OnlineNetworkKind.OpenPak));
            row.Children.Add(MakeNetBtn(OnlineNetworkKind.Rustendo));
            row.Children.Add(MakeNetBtn(OnlineNetworkKind.Pando));
            row.Children.Add(MakeNetBtn(OnlineNetworkKind.LinkSol));
            return row;
        }

        public static async Task BindExternalAccountProfileAsync(
            Ryujinx.HLE.HOS.Services.Account.Acc.AccountManager am,
            ExternalAccountRecord record)
        {
            if (am == null || record == null)
            {
                return;
            }

            byte[] downloadedAvatar = await ExternalNetworkClient.DownloadAvatarAsync(record);

            Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile existing = null;
            if (!string.IsNullOrEmpty(record.LinkedUid))
            {
                existing = am.GetAllUsers().FirstOrDefault(u =>
                    string.Equals(u.UserId.ToString(), record.LinkedUid, StringComparison.OrdinalIgnoreCase));
            }

            string displayName = string.IsNullOrWhiteSpace(record.Username) ? "Rustendo" : record.Username;
            Ryujinx.HLE.HOS.Services.Account.Acc.UserId uid;

            if (existing != null)
            {
                uid = existing.UserId;
                am.SetUserName(uid, displayName);
                if (downloadedAvatar is { Length: > 0 })
                {
                    am.SetUserImage(uid, downloadedAvatar);
                }
            }
            else
            {
                byte[] newImage = downloadedAvatar is { Length: > 0 }
                    ? downloadedAvatar
                    : Ryujinx.Common.EmbeddedResources.Read("Ryujinx.HLE/HOS/Services/Account/Acc/DefaultUserImage.jpg");
                uid = new Ryujinx.HLE.HOS.Services.Account.Acc.UserId(Guid.NewGuid().ToString().Replace("-", string.Empty));
                am.AddUser(displayName, newImage, uid);
            }

            am.OpenUser(uid);
            ExternalNetworkClient.SetLinkedUid(record.Network, record.Pid, uid.ToString());
        }

        private async Task<PanelNext> ShowRustendoAccountPanel(bool forceSignIn = false)
        {
            OnlineNetworkKind kind = OnlineNetworkManager.ActiveNetwork;
            string networkName = OnlineNetworkManager.DisplayName(kind);
            PanelNext next = PanelNext.None;
            ExternalAccountRecord account = forceSignIn ? null : ExternalNetworkClient.GetActiveAccount(kind);
            string serverUrl = account?.Server ?? OnlineNetworkManager.DefaultServerUrl(kind);

            TextBlock status = new() { Text = "", TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 380, IsVisible = false };
            FAContentDialog dialog = null;
            System.Threading.CancellationTokenSource signInCts = null;

            StackPanel panel = new() { Spacing = 10, MinWidth = 380 };

            panel.Children.Add(BuildNetworkSwitchRow(kind, switched =>
            {
                signInCts?.Cancel();
                OnlineNetworkManager.SetActiveNetwork(switched);
                next = PanelNext.SwitchNetwork;
                dialog?.Hide();
            }));

            if (account != null)
            {
                byte[] avatarBytes = await ExternalNetworkClient.DownloadAvatarAsync(account);
                if (avatarBytes is { Length: > 0 } && !string.IsNullOrEmpty(account.LinkedUid))
                {
                    try
                    {
                        var am = Window?.AccountManager;
                        var linkedProfile = am?.GetAllUsers().FirstOrDefault(u =>
                            string.Equals(u.UserId.ToString(), account.LinkedUid, StringComparison.OrdinalIgnoreCase));
                        if (linkedProfile != null)
                        {
                            am.SetUserImage(linkedProfile.UserId, avatarBytes);
                        }
                    }
                    catch
                    {
                    }
                }
                else if ((avatarBytes == null || avatarBytes.Length == 0) && !string.IsNullOrEmpty(account.LinkedUid))
                {
                    avatarBytes = Window?.AccountManager?.GetAllUsers()
                        .FirstOrDefault(u => string.Equals(u.UserId.ToString(), account.LinkedUid, StringComparison.OrdinalIgnoreCase))
                        ?.Image;
                }

                if (avatarBytes is { Length: > 0 })
                {
                    panel.Children.Add(new Avalonia.Controls.Border
                    {
                        Width = 76,
                        Height = 76,
                        CornerRadius = new Avalonia.CornerRadius(38),
                        ClipToBounds = true,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        Child = new Avalonia.Controls.Image
                        {
                            Source = new Avalonia.Media.Imaging.Bitmap(new System.IO.MemoryStream(avatarBytes)),
                            Stretch = Avalonia.Media.Stretch.UniformToFill,
                        },
                    });
                }

                panel.Children.Add(new TextBlock
                {
                    Text = $"Signed in as {account.Username}",
                    FontWeight = Avalonia.Media.FontWeight.Bold,
                    FontSize = 15,
                });

                if (!string.IsNullOrWhiteSpace(account.FriendCode))
                {
                    panel.Children.Add(new TextBlock { Text = $"Friend code: {account.FriendCode}" });
                }

                panel.Children.Add(new TextBlock
                {
                    Text = $"Network ID (PID): {account.Pid}",
                    Foreground = Avalonia.Media.Brushes.Gray,
                    FontSize = 12,
                });

                Button openSite = new() { Content = $"Open {new Uri(account.Server).Host}", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                openSite.Click += (_, _) =>
                {
                    try { OpenHelper.OpenUrl(account.Server); } catch { }
                };
                panel.Children.Add(openSite);

                bool extGameRunning = OnlineNetworkManager.IsGameRunning || Window?.ViewModel?.IsGameRunning == true;
                string extLockTip = extGameRunning ? "Stop the running game before changing accounts." : null;
                StackPanel accountActions = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
                Button addAccountBtn = new()
                {
                    Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AccountPickerAdd],
                    IsEnabled = !extGameRunning,
                };
                ToolTip.SetTip(addAccountBtn, extLockTip);
                addAccountBtn.Click += (_, _) => { next = PanelNext.Add; dialog?.Hide(); };
                accountActions.Children.Add(addAccountBtn);

                if (OnlineAccount.Count + ExternalNetworkClient.GetAllAccounts().Count > 1)
                {
                    Button switchBtn = new()
                    {
                        Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_AccountPanelSwitchAccount],
                        IsEnabled = !extGameRunning,
                    };
                    ToolTip.SetTip(switchBtn, extLockTip);
                    switchBtn.Click += (_, _) => { next = PanelNext.Switch; dialog?.Hide(); };
                    accountActions.Children.Add(switchBtn);
                }

                panel.Children.Add(accountActions);
            }
            else if (kind == OnlineNetworkKind.LinkSol)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "Sign in with your LinkSol account (Splatoon 3 community — linksol.doughston.dev).",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    MaxWidth = 380,
                });

                TextBox usernameBox = new() { PlaceholderText = "LinkSol username" };
                TextBox passwordBox = new() { PlaceholderText = "Password", PasswordChar = '*' };
                Button signInBtn = new() { Content = "Sign in to LinkSol", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                Button openSiteBtn = new() { Content = "Create an account on linksol.doughston.dev", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };

                openSiteBtn.Click += (_, _) =>
                {
                    try { OpenHelper.OpenUrl("https://linksol.doughston.dev/"); } catch { }
                };

                signInBtn.Click += async (_, _) =>
                {
                    signInBtn.IsEnabled = false;
                    status.IsVisible = true;
                    status.Foreground = Avalonia.Media.Brushes.Gray;
                    status.Text = "Signing in to LinkSol...";

                    try
                    {
                        ExternalAccountRecord signedIn = await ExternalNetworkClient.SignInWithCredentialsAsync(
                            OnlineNetworkKind.LinkSol,
                            usernameBox.Text,
                            passwordBox.Text,
                            System.Threading.CancellationToken.None);

                        await BindExternalAccountProfileAsync(Window?.AccountManager, signedIn);

                        next = PanelNext.SwitchNetwork;
                        dialog?.Hide();
                    }
                    catch (Exception ex)
                    {
                        status.Foreground = Avalonia.Media.Brushes.IndianRed;
                        status.Text = ex.Message;
                    }
                    finally
                    {
                        signInBtn.IsEnabled = true;
                    }
                };

                panel.Children.Add(usernameBox);
                panel.Children.Add(passwordBox);
                panel.Children.Add(signInBtn);
                panel.Children.Add(openSiteBtn);
            }
            else if (kind == OnlineNetworkKind.Pando && !ExternalNetworkClient.HasPandoOAuthClientId)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "Sign in with your Pando Project account (pandoproject.net).",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    MaxWidth = 380,
                });

                TextBox emailBox = new() { PlaceholderText = "you@example.com" };
                TextBox passwordBox = new() { PlaceholderText = "Password", PasswordChar = '*' };
                Button signInBtn = new() { Content = "Sign in with Email & Password", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                Button discordBtn = new() { Content = "Continue with Discord (Browser)", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                TextBox tokenBox = new() { PlaceholderText = "Paste Pando session_token or #discord=... URL" };
                Button tokenSignInBtn = new() { Content = "Sign in with Discord Token", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                Button openSiteBtn = new() { Content = "Create an account on pandoproject.net", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };

                openSiteBtn.Click += (_, _) =>
                {
                    try { OpenHelper.OpenUrl("https://pandoproject.net/register"); } catch { }
                };

                discordBtn.Click += async (_, _) =>
                {
                    discordBtn.IsEnabled = false;
                    status.IsVisible = true;
                    status.Foreground = Avalonia.Media.Brushes.Gray;
                    status.Text = "Opening Pando Discord sign-in in your browser...";

                    try
                    {
                        string url = await ExternalNetworkClient.GetPandoDiscordAuthUrlAsync();
                        OpenHelper.OpenUrl(url);
                        status.Text = "After signing in with Discord on pandoproject.net, paste your session_token (DevTools -> Application -> Local Storage -> session_token) below.";
                    }
                    catch (Exception ex)
                    {
                        status.Foreground = Avalonia.Media.Brushes.IndianRed;
                        status.Text = ex.Message;
                    }
                    finally
                    {
                        discordBtn.IsEnabled = true;
                    }
                };

                tokenSignInBtn.Click += async (_, _) =>
                {
                    tokenSignInBtn.IsEnabled = false;
                    status.IsVisible = true;
                    status.Foreground = Avalonia.Media.Brushes.Gray;
                    status.Text = "Verifying Pando token...";

                    try
                    {
                        ExternalAccountRecord signedIn = await ExternalNetworkClient.SignInPandoWithTokenOrTicketAsync(
                            tokenBox.Text,
                            System.Threading.CancellationToken.None);

                        await BindExternalAccountProfileAsync(Window?.AccountManager, signedIn);

                        next = PanelNext.SwitchNetwork;
                        dialog?.Hide();
                    }
                    catch (Exception ex)
                    {
                        status.Foreground = Avalonia.Media.Brushes.IndianRed;
                        status.Text = ex.Message;
                    }
                    finally
                    {
                        tokenSignInBtn.IsEnabled = true;
                    }
                };

                signInBtn.Click += async (_, _) =>
                {
                    signInBtn.IsEnabled = false;
                    status.IsVisible = true;
                    status.Foreground = Avalonia.Media.Brushes.Gray;
                    status.Text = "Signing in to Pando...";

                    try
                    {
                        ExternalAccountRecord signedIn = await ExternalNetworkClient.SignInWithCredentialsAsync(
                            OnlineNetworkKind.Pando,
                            emailBox.Text,
                            passwordBox.Text,
                            System.Threading.CancellationToken.None);

                        await BindExternalAccountProfileAsync(Window?.AccountManager, signedIn);

                        next = PanelNext.SwitchNetwork;
                        dialog?.Hide();
                    }
                    catch (Exception ex)
                    {
                        status.Foreground = Avalonia.Media.Brushes.IndianRed;
                        status.Text = ex.Message;
                    }
                    finally
                    {
                        signInBtn.IsEnabled = true;
                    }
                };

                panel.Children.Add(emailBox);
                panel.Children.Add(passwordBox);
                panel.Children.Add(signInBtn);
                panel.Children.Add(new TextBlock
                {
                    Text = "Or sign in with Discord:",
                    Opacity = 0.75,
                    FontSize = 12,
                    Margin = new Thickness(0, 6, 0, 0),
                });
                panel.Children.Add(discordBtn);
                panel.Children.Add(tokenBox);
                panel.Children.Add(tokenSignInBtn);
                panel.Children.Add(openSiteBtn);
            }
            else
            {
                panel.Children.Add(new TextBlock
                {
                    Text = $"Sign in with your {networkName} account in your browser (OAuth 2.0 PKCE).",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    MaxWidth = 380,
                });

                Button signInBtn = new() { Content = $"Sign in with {networkName} (Browser)", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                Button cancelBtn = new() { Content = "Cancel", IsVisible = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };

                signInBtn.Click += async (_, _) =>
                {
                    signInCts?.Cancel();
                    signInCts = new System.Threading.CancellationTokenSource();
                    signInBtn.IsEnabled = false;
                    cancelBtn.IsVisible = true;
                    status.IsVisible = true;
                    status.Foreground = Avalonia.Media.Brushes.Gray;
                    status.Text = $"Waiting for {networkName} sign-in in your browser...";

                    try
                    {
                        ExternalAccountRecord signedIn = await ExternalNetworkClient.SignInWithBrowserAsync(
                            kind,
                            OnlineNetworkManager.DefaultServerUrl(kind),
                            url => OpenHelper.OpenUrl(url),
                            signInCts.Token);

                        await BindExternalAccountProfileAsync(Window?.AccountManager, signedIn);

                        next = PanelNext.SwitchNetwork;
                        dialog?.Hide();
                    }
                    catch (OperationCanceledException)
                    {
                        status.Foreground = Avalonia.Media.Brushes.Gray;
                        status.Text = "Sign-in cancelled.";
                    }
                    catch (Exception ex)
                    {
                        status.Foreground = Avalonia.Media.Brushes.IndianRed;
                        status.Text = ex.Message;
                    }
                    finally
                    {
                        signInBtn.IsEnabled = true;
                        cancelBtn.IsVisible = false;
                    }
                };

                cancelBtn.Click += (_, _) => signInCts?.Cancel();

                panel.Children.Add(signInBtn);
                panel.Children.Add(cancelBtn);
            }

            panel.Children.Add(status);

            bool dialogGameRunning = OnlineNetworkManager.IsGameRunning || Window?.ViewModel?.IsGameRunning == true;
            dialog = new()
            {
                Title = $"{networkName} Account",
                Content = panel,
                PrimaryButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogCloseButton],
                SecondaryButtonText = account != null ? LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_DialogSignOutButton] : null,
                IsSecondaryButtonEnabled = !dialogGameRunning,
                DefaultButton = FAContentDialogButton.Primary,
            };

            if (account != null)
            {
                dialog.SecondaryButtonClick += async (_, args) =>
                {
                    var deferral = args.GetDeferral();
                    args.Cancel = true;
                    await ExternalNetworkClient.SignOutAsync(kind, account.Pid);
                    next = PanelNext.SwitchNetwork;
                    deferral.Complete();
                    dialog?.Hide();
                };
            }

            await ContentDialogHelper.ShowAsync(dialog);
            signInCts?.Cancel();
            return next;
        }

        private async void SwitchOnlineNetwork(OnlineNetworkKind kind)
        {
            if (OnlineNetworkManager.IsGameRunning || Window?.ViewModel?.IsGameRunning == true)
            {
                await ContentDialogHelper.CreateInfoDialog(
                    "Online Network",
                    "Stop the running game before switching online networks.",
                    LocaleManager.Instance[LocaleKeys.InputDialogOk],
                    string.Empty,
                    "Online Network");
                return;
            }

            OnlineNetworkManager.SetActiveNetwork(kind);
            UpdateNetworkMenuHeaders();
        }

        private void UpdateNetworkMenuHeaders()
        {
            OnlineNetworkKind active = OnlineNetworkManager.ActiveNetwork;
            string name = OnlineNetworkManager.DisplayName(active);
            bool gameRunning = OnlineNetworkManager.IsGameRunning || Window?.ViewModel?.IsGameRunning == true;
            OnlineTopMenuItem.Header = $"Online ({name})";
            SwitchNetworkMenuItem.Header = $"Switch Network ({name})";
            SwitchNetworkMenuItem.IsEnabled = !gameRunning;
            NetworkOpenPakMenuItem.Header = (active == OnlineNetworkKind.OpenPak ? "✓ " : "   ") + "OpenPak (openpak.org)";
            NetworkRustendoMenuItem.Header = (active == OnlineNetworkKind.Rustendo ? "✓ " : "   ") + "Rustendo (rustendo.network)";
            NetworkPandoMenuItem.Header = (active == OnlineNetworkKind.Pando ? "✓ " : "   ") + "Pando (pandoproject.net)";
            NetworkLinkSolMenuItem.Header = (active == OnlineNetworkKind.LinkSol ? "✓ " : "   ") + "LinkSol (linksol.doughston.dev)";
        }

        // A button (placed inside a dialog) that opens the OpenPak website at a path.
        private static Button MakeOpenSiteButton(string text, string path)
        {
            Button btn = new() { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
            btn.Click += (_, _) =>
            {
                try { OpenHelper.OpenUrl(OpenPakBaseUrl() + path); } catch { /* ignore */ }
            };
            return btn;
        }

    }
}
