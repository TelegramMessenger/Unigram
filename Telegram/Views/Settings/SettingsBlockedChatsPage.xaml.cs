//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using Telegram.Services;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsBlockedChatsPage : LoomHostedPage
    {
        public SettingsBlockedChatsPage()
        {
            InitializeComponent();
            Title = Strings.BlockedUsers;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsBlockedChatsView>();
    }
}
