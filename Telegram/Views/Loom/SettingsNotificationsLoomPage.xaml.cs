//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Windows.UI.Xaml;

namespace Telegram.Views
{
    public sealed partial class SettingsNotificationsLoomPage : HostedPage
    {
        private static readonly LoomTextStyle[] _fonts = [new("body", "Segoe UI", 14)];

        private LoomPresenter _presenter;

        public SettingsNotificationsLoomPage()
        {
            InitializeComponent();
            Title = Strings.NotificationsAndSounds;
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            if (_presenter == null)
            {
                LoomPages.Folder = AppPaths.InstalledPath;

                _presenter = new LoomPresenter();
                LayoutRoot.Children.Add(_presenter.Element);
            }

            UpdateTheme();
            _presenter.Open(new SettingsNotificationsLoom(new SettingsNotificationsCounter()));
        }

        protected override void OnNavigatedFrom(NavigatedEventArgs e)
        {
            _presenter?.Close();
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            if (_presenter != null)
            {
                UpdateTheme();
            }
        }

        private void UpdateTheme()
        {
            var dark = ActualTheme == ElementTheme.Dark;

            _presenter.Theme(dark,
            [
                ("text", dark ? 0xffffffff : 0xff111111),
                ("card", dark ? 0x0dffffffu : 0xb3ffffffu)
            ], _fonts);
        }
    }
}
