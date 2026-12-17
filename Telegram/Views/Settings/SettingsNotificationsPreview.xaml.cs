//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Td.Api;
using Telegram.ViewModels.Settings;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsNotificationsPreview : UserControl
    {
        public SettingsNotificationsViewModel ViewModel { get; private set; }

        public SettingsNotificationsPreview()
        {
            InitializeComponent();
        }

        public void Update(SettingsNotificationsViewModel viewModel)
        {
            ViewModel = viewModel;
            Bindings.Update();

            BackgroundControl?.Update(viewModel.ClientService, viewModel.Aggregator);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (BackgroundControl == null && ViewModel != null)
            {
                FindName(nameof(BackgroundControl));
                BackgroundControl.Update(ViewModel.ClientService, ViewModel.Aggregator);
            }
        }

        #region Binding

        private string ConvertName(bool value, bool _)
        {
            if (value
                && ViewModel.IsAllAccountsAvailable
                && ViewModel.IsAllAccountsNotifications
                && ViewModel.ClientService.TryGetUser(ViewModel.ClientService.Options.MyId, out User user))
            {
                return string.Format("{0} \u2b62 {1}", Strings.NotificationPreviewLine1, user.FullName());
            }

            return value
                ? Strings.NotificationPreviewLine1
                : Strings.AppName;
        }

        private string ConvertText(bool value)
        {
            return value
                ? Strings.NotificationPreviewLine2
                : Strings.YouHaveNewMessage;
        }

        #endregion
    }
}
