//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.ViewModels.Settings;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsNotificationsExceptionsLoomPage : LoomHostedPage
    {
        public SettingsNotificationsExceptionsViewModel ViewModel => DataContext as SettingsNotificationsExceptionsViewModel;

        public SettingsNotificationsExceptionsLoomPage()
        {
            InitializeComponent();
        }

        // The view model has its scope by now: it is navigated to before the page.
        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            Title = ViewModel.Scope?.Title;
            base.OnNavigatedTo(e);
        }

        protected override LoomView CreateView() => new SettingsNotificationsExceptionsLoom(ViewModel);
    }
}
