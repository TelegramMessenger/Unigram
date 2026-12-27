//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Telegram.Services;
using Telegram.Services.Settings;

namespace Telegram.Views
{
    // A theme as ThemeCard in the prelude draws it. The colors are the theme's own and not light|dark
    // pairs, since a card looks the same whatever theme the page is in.
    public sealed class LoomThemeCard
    {
        public LoomThemeCard(ThemeInfoBase theme, bool selected)
        {
            var dark = theme.Parent == TelegramTheme.Dark;

            Id = GetId(theme);
            Name = theme.Name ?? string.Empty;
            Selected = selected;
            Background = LoomColors.ToHex(theme.ChatBackgroundColor);
            Incoming = LoomColors.ToHex(theme.MessageBackgroundColor);
            Outgoing = LoomColors.ToHex(theme.MessageBackgroundOutColor);
            Selection = LoomColors.ToHex(theme.SelectionColor);

            // PlaceholderBackgroundBrush and PlaceholderForegroundLowBrush of the card's theme: Theme has
            // neither, and the page's own colors are of the theme it is shown in.
            Line = dark ? "#262a2d" : "#f6f6f6";
            LineOver = dark ? "#545a68" : "#c2c2c2";
        }

        public string Id { get; }

        public string Name { get; }

        public bool Selected { get; }

        public string Background { get; }

        public string Incoming { get; }

        public string Outgoing { get; }

        public string Selection { get; }

        public string Line { get; }

        public string LineOver { get; }

        // The same for a theme read again: a file's path, or the built-in it is.
        public static string GetId(ThemeInfoBase theme)
        {
            return theme switch
            {
                ThemeCustomInfo custom => custom.Path,
                ThemeAccentInfo accent => accent.Type.ToString(),
                _ => theme.Parent.ToString()
            };
        }
    }
}
