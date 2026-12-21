//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using WinRT;

namespace Telegram.ViewModels.Settings
{
    [GeneratedBindableCustomProperty]
    public partial class KeyedGroup
    {
        public string Title { get; set; }
        public string Footer { get; set; }

        public override string ToString()
        {
            if (Footer != null)
            {
                return Footer + ", " + Title;
            }

            return Title;
        }
    }
}
