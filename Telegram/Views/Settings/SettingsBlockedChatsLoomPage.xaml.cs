//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using Telegram.ViewModels.Settings;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsBlockedChatsLoomPage : LoomHostedPage
    {
        public SettingsBlockedChatsViewModel ViewModel => DataContext as SettingsBlockedChatsViewModel;

        public SettingsBlockedChatsLoomPage()
        {
            InitializeComponent();
            Title = Strings.BlockedUsers;
            UseStickyChrome();
        }

        protected override LoomView CreateView() => new SettingsBlockedChatsLoom(ViewModel, Collapse);
    }
}
