//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views
{
    // What a Loom page is shown on, with the app's colors for it as XAML resolves them for the theme.
    public sealed partial class LoomPageRoot : Grid
    {
        public LoomPageRoot()
        {
            InitializeComponent();
        }

        public LoomThemeColor[] GetColors()
        {
            var colors = new LoomThemeColor[ThemeBrushes.Children.Count];

            for (int i = 0; i < colors.Length; i++)
            {
                var element = (Border)ThemeBrushes.Children[i];
                colors[i] = LoomThemeColor.From((string)element.Tag, element.Background);
            }

            return colors;
        }
    }
}
