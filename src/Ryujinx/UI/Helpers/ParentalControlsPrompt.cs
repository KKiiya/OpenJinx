using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using LibHac.Common;
using LibHac.Ns;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Ava.Systems.Configuration;
using Ryujinx.HLE.HOS;
using Ryujinx.HLE.HOS.SystemState;
using System.Threading.Tasks;

namespace Ryujinx.Ava.UI.Helpers
{
    /// <summary>
    /// Asks for the PIN of the parental controls before a restricted game starts from the emulator's own list,
    /// as the HOME Menu does for the games started there.
    /// </summary>
    internal static class ParentalControlsPrompt
    {
        /// <summary>Tells whether the parental controls keep a game from starting.</summary>
        public static bool IsRestricted(ApplicationData application, RegionCode region, SystemLanguage language)
        {
            sbyte[] ratings = [];

            // Without its properties a game has no rating, which is restricted too.
            if (application.HasControlHolder)
            {
                ref ApplicationControlProperty properties = ref application.ControlHolder.Value;

                ratings = new sbyte[properties.RatingAge.Length];

                for (int i = 0; i < ratings.Length; i++)
                {
                    ratings[i] = properties.RatingAge[i];
                }
            }

            return ParentalControls.IsRatingRestricted(ratings, region, language);
        }

        /// <returns>True when the game may start</returns>
        public static async Task<bool> ConfirmLaunchAsync(ApplicationData application)
        {
            RegionCode region = (RegionCode)ConfigurationState.Instance.System.Region.Value;
            SystemLanguage language = (SystemLanguage)ConfigurationState.Instance.System.Language.Value;

            if (!IsRestricted(application, region, language))
            {
                return true;
            }

            bool wrongPin = false;

            while (await AskAsync(application.Name, wrongPin) is { } pin)
            {
                if (ParentalControls.IsPin(pin))
                {
                    ParentalControls.Unlock();

                    return true;
                }

                wrongPin = true;
            }

            return false;
        }

        private static async Task<string> AskAsync(string gameName, bool wrongPin)
        {
            TextBox pinBox = new()
            {
                PasswordChar = '*',
                MaxLength = ParentalControls.MaxPinLength,
                Watermark = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ParentalControlsPin],
            };

            StackPanel content = new()
            {
                Spacing = 10,
                MinWidth = 380,
                Children =
                {
                    new TextBlock
                    {
                        Text = LocaleManager.GetFormatted(LocaleKeys.Dialog_OpenJinx_ParentalControlsMessage, gameName),
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 420,
                    },
                    pinBox,
                    new TextBlock
                    {
                        Text = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ParentalControlsWrongPin],
                        Foreground = Brushes.IndianRed,
                        IsVisible = wrongPin,
                    },
                },
            };

            FAContentDialog dialog = new()
            {
                Title = LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_ParentalControlsTitle],
                Content = content,
                PrimaryButtonText = LocaleManager.Instance[LocaleKeys.InputDialogOk],
                CloseButtonText = LocaleManager.Instance[LocaleKeys.Common_Buttons_Cancel],
                DefaultButton = FAContentDialogButton.Primary,
            };

            dialog.Opened += (_, _) => pinBox.Focus();

            string pin = null;

            // The result of ShowAsync is that of the window behind the dialog, not of the dialog.
            dialog.Closed += (_, closed) =>
            {
                if (closed.Result == FAContentDialogResult.Primary)
                {
                    pin = pinBox.Text ?? string.Empty;
                }
            };

            await ContentDialogHelper.ShowAsync(dialog);

            return pin;
        }
    }
}
