using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Linq;
using Ryujinx.Ava.UI.Controls;
using Ryujinx.Ava.UI.ViewModels;
using Ryujinx.Ava.UI.Views.User;
using Ryujinx.HLE.HOS.Services.Account.Acc;
using Profile = Ryujinx.HLE.HOS.Services.Account.Acc.UserProfile;

namespace Ryujinx.Ava.UI.Models
{
    public partial class UserProfile : BaseModel
    {
        private readonly Profile _profile;
        private readonly NavigationDialogHost _owner;
        [ObservableProperty]
        public partial byte[] Image { get; set; }

        [ObservableProperty]
        public partial string Name { get; set; }

        [ObservableProperty]
        public partial UserId UserId { get; set; }

        [ObservableProperty]
        public partial bool IsPointerOver { get; set; }

        [ObservableProperty]
        public partial IBrush BackgroundColor { get; set; }

        public string NetworkBadgeText
        {
            get
            {
                string uid = UserId.ToString();
                if (Ryujinx.Common.Configuration.OnlineAccount.All.Any(a =>
                    string.Equals(a.ProfileUserId, uid, System.StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(Ryujinx.Common.Configuration.OnlineAccount.ProfileUserId, uid, System.StringComparison.OrdinalIgnoreCase))
                {
                    return "OpenPak";
                }

                Ryujinx.Common.Network.ExternalAccountRecord ext = Ryujinx.Common.Network.ExternalNetworkClient.FindAccountByLinkedUid(uid);
                if (ext != null)
                {
                    return Ryujinx.Common.Network.OnlineNetworkManager.DisplayName(ext.Network);
                }

                return string.Empty;
            }
        }

        public bool HasNetworkBadge => !string.IsNullOrEmpty(NetworkBadgeText);

        public IBrush NetworkBadgeBackground => NetworkBadgeText switch
        {
            "Rustendo" => new SolidColorBrush(Color.Parse("#F59E0B")),
            "Pando" => new SolidColorBrush(Color.Parse("#A855F7")),
            "LinkSol" => new SolidColorBrush(Color.Parse("#EC4899")),
            "OpenPak" => new SolidColorBrush(Color.Parse("#2EA043")),
            _ => Brushes.Transparent,
        };

        public string NetworkBadgeTooltip => HasNetworkBadge
            ? $"Profile linked to {NetworkBadgeText}"
            : string.Empty;

        public bool IsOpenPakLinked => HasNetworkBadge;

        public UserProfile(Profile profile, NavigationDialogHost owner)
        {
            _profile = profile;
            _owner = owner;

            UpdateBackground();

            Image = profile.Image;
            Name = profile.Name;
            UserId = profile.UserId;
        }

        public void UpdateState()
        {
            UpdateBackground();
            OnPropertyChanged(nameof(Name));
        }

        private void UpdateBackground()
        {
            Application currentApplication = Application.Current;
            currentApplication.Styles.TryGetResource("ControlFillColorSecondary", currentApplication.ActualThemeVariant, out object color);

            if (color is not null)
            {
                BackgroundColor = _profile.AccountState == AccountState.Open ? new SolidColorBrush((Color)color) : Brushes.Transparent;
            }
        }

        public void Recover(UserProfile userProfile)
        {
            _owner.Navigate(typeof(UserEditorView), (_owner, userProfile, true));
        }
    }
}
