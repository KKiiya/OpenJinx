using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Ryujinx.Ava.Common;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.UI.Helpers;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Helper;
using Ryujinx.Online;
using System;
using System.Threading.Tasks;

namespace Ryujinx.Ava.UI.Windows
{
    /// <summary>OpenPak website account sign-in and registration dialog.</summary>
    public static class AccountDialog
    {
        public static Task<(bool ok, string error)> ShowSignInAsync()
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                return ShowOnUiThreadAsync();
            }

            TaskCompletionSource<(bool ok, string error)> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    completion.SetResult(await ShowOnUiThreadAsync());
                }
                catch (Exception ex)
                {
                    completion.SetResult((false, ex.Message));
                }
            });
            return completion.Task;
        }

        private static async Task<(bool ok, string error)> ShowOnUiThreadAsync()
        {
            string resultError = "cancelled";
            bool succeeded = false;

            TextBox emailBox = new() { Watermark = "you@example.com", Width = 360 };
            TextBox passwordBox = new() { Watermark = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogPasswordWatermark], PasswordChar = '*', Width = 360 };
            TextBox displayBox = new() { Watermark = "Online nickname", Width = 360 };
            CheckBox registerBox = new() { Content = "Create a new online account", IsChecked = false };
            TextBlock status = new() { Text = "", TextWrapping = TextWrapping.Wrap, MaxWidth = 380, IsVisible = false };

            Button siteButton = new() { Content = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogCreateAccountButton], HorizontalAlignment = HorizontalAlignment.Stretch };
            siteButton.Click += (_, _) =>
            {
                try
                {
                    OpenHelper.OpenUrl(OnlineApi.SiteUrl() + (registerBox.IsChecked == true ? "/register" : "/login"));
                }
                catch
                {
                }
            };

            string pendingBearer = string.Empty;

            Button resendButton = new() { Content = "Resend verification email", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
            resendButton.Click += async (_, _) =>
            {
                OnlineAccountStatus sendStatus = await Task.Run(() => OnlineWebAccount.ResendVerification(pendingBearer));
                status.IsVisible = true;
                status.Foreground = sendStatus == OnlineAccountStatus.Ok ? Brushes.LightGreen : Brushes.IndianRed;
                status.Text = sendStatus == OnlineAccountStatus.Ok
                    ? "Verification email sent."
                    : "Could not resend the verification email.";
            };

            void UpdateMode()
            {
                bool creating = registerBox.IsChecked == true;
                displayBox.IsVisible = creating;
                resendButton.IsVisible = false;
            }

            registerBox.IsCheckedChanged += (_, _) => UpdateMode();
            UpdateMode();

            StackPanel panel = new()
            {
                Spacing = 10,
                MinWidth = 380,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Sign in with your online account. The emulator links this firmware user to that account.",
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 380,
                    },
                    emailBox,
                    passwordBox,
                    registerBox,
                    displayBox,
                    siteButton,
                    resendButton,
                    status,
                },
            };

            FAContentDialog dialog = new()
            {
                Title = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogTitle],
                Content = panel,
                PrimaryButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogSignInButton],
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
                status.Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_LoginDialogConnecting];

                string previousLinkedUid = OnlineAccount.ProfileUserId;
                bool switched = false;

                try
                {
                    string email = emailBox.Text?.Trim() ?? string.Empty;
                    string password = passwordBox.Text ?? string.Empty;
                    if (registerBox.IsChecked == true)
                    {
                        (bool ok, string message) = await OnlineApi.RegisterAsync(email, password, displayBox.Text ?? string.Empty);
                        status.Foreground = ok ? Brushes.LightGreen : Brushes.IndianRed;
                        status.Text = message;
                        return;
                    }

                    (bool signedIn, string error) = await OnlineApi.SignInAsync(email, password);
                    if (!signedIn)
                    {
                        status.Foreground = Brushes.IndianRed;
                        status.Text = error;
                        return;
                    }

                    switched = true;

                    bool emailVerified = await Task.Run(() =>
                    {
                        OnlineWebAccount.Me(out _);
                        return OnlineWebAccount.EmailVerified;
                    });
                    if (!emailVerified)
                    {
                        pendingBearer = OnlineWebAccount.Bearer;
                        OnlineAccount.RollbackSignIn(previousLinkedUid);
                        switched = false;
                        status.Foreground = Brushes.IndianRed;
                        status.Text = "Your account email is not verified yet. Check your inbox, then try again.";
                        resendButton.IsVisible = true;
                        return;
                    }

                    succeeded = true;
                    resultError = string.Empty;
                    OnlineAccountLink.SignedIn = true;
                    args.Cancel = false;
                }
                catch (Exception ex)
                {
                    if (switched)
                    {
                        OnlineAccount.RollbackSignIn(previousLinkedUid);
                    }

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
            return (succeeded, resultError);
        }
    }
}
