using Avalonia.Threading;
using Ryujinx.Ava.Common;
using Ryujinx.Ava.UI.ViewModels;
using System;
using System.Threading.Tasks;

namespace Ryujinx.Ava.UI.Models
{
    public class OpenPakHistoryModel : BaseModel
    {
        public string Name { get; set; }

        public byte[] Icon
        {
            get;
            private set
            {
                field = value;
                OnPropertyChanged();
            }
        }

        public string PlayedText { get; set; }
        public string LastText { get; set; }

        /// <summary>One played game; its picture appears later when it has to be looked up.</summary>
        internal static OpenPakHistoryModel Create(OpenPakApi.HistoryItem item, string playedText, string lastText)
        {
            OpenPakHistoryModel model = new() { Name = item.Name, PlayedText = playedText, LastText = lastText };

            if (!string.IsNullOrEmpty(item.IconBase64))
            {
                try
                {
                    model.Icon = Convert.FromBase64String(item.IconBase64);
                }
                catch (FormatException)
                {
                    // Looked up below, as if it had none.
                }
            }

            if (model.Icon is not { Length: > 0 })
            {
                _ = model.LoadIconAsync(item.TitleId);
            }

            return model;
        }

        private async Task LoadIconAsync(string titleId)
        {
            byte[] icon = await OpenPakGameIcons.GetAsync(titleId);

            if (icon is not null)
            {
                Dispatcher.UIThread.Post(() => Icon = icon);
            }
        }
    }
}
