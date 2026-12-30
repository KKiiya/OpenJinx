using Avalonia.Interactivity;
using Avalonia.Media;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.UI.Controls;
using Ryujinx.Ava.UI.ViewModels;
using Ryujinx.Common.Configuration;
using System;
using System.Net;

namespace Ryujinx.Ava.UI.Views.Settings
{
    public partial class SettingsNetworkView : RyujinxControl<SettingsViewModel>
    {
        private readonly Random _random;

        public SettingsNetworkView()
        {
            _random = new Random();
            InitializeComponent();

            ServerOverrideToggle.IsChecked = OnlineServerOverride.Enabled;
            ServerIpBox.Text = OnlineServerOverride.ServerIpText;
            NatIpBox.Text = OnlineServerOverride.NatIpText;
            OverrideFields.IsEnabled = OnlineServerOverride.Enabled;
            ServerOverrideToggle.IsCheckedChanged += (_, _) =>
                OverrideFields.IsEnabled = ServerOverrideToggle.IsChecked == true;
            SaveOverrideButton.Click += (_, _) => SaveOverride();
        }

        private void GenLdnPassButton_OnClick(object sender, RoutedEventArgs e)
        {
            byte[] code = new byte[4];
            _random.NextBytes(code);
            ViewModel.LdnPassphrase = $"Ryujinx-{BitConverter.ToUInt32(code):x8}";
        }

        private void ClearLdnPassButton_OnClick(object sender, RoutedEventArgs e)
        {
            ViewModel.LdnPassphrase = string.Empty;
        }

        private void TestLanPlayButton_OnClick(object sender, RoutedEventArgs e)
        {
            _ = ViewModel.TestLanPlayConnection();
        }

        /// <summary>
        /// </summary>
        private void SaveOverride()
        {
            bool actif = ServerOverrideToggle.IsChecked == true;
            string serveur = (ServerIpBox.Text ?? "").Trim();
            string nat = (NatIpBox.Text ?? "").Trim();

            if (actif && !IPAddress.TryParse(serveur, out _))
            {
                ShowOverrideStatus(LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OverrideBadIp], false);

                return;
            }

            if (actif && !IPAddress.TryParse(nat, out _))
            {
                ShowOverrideStatus(LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OverrideNatRequired], false);

                return;
            }

            if (actif && nat == serveur)
            {
                ShowOverrideStatus(LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OverrideSameIp], false);

                return;
            }

            OnlineServerOverride.Save(actif, serveur, nat);
            ShowOverrideStatus(LocaleManager.Instance[LocaleKeys.Dialog_OpenJinx_OverrideSaved], true);
        }

        private void ShowOverrideStatus(string texte, bool ok)
        {
            OverrideStatusText.Text = texte;
            OverrideStatusText.Foreground = Brush.Parse(ok ? "#3EE8C8" : "#E8333E");
            OverrideStatusText.IsVisible = !string.IsNullOrEmpty(texte);
        }
    }
}
