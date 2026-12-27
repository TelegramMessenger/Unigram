//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System;
using System.Collections.Generic;
using Telegram.Services;
using Windows.UI;
using Windows.UI.Xaml;

namespace Telegram.Views
{
    // Accent colors as a page writes them, light|dark, so that a theme change needs nothing from the app.
    public static class LoomColors
    {
        // Of a user's or a chat's name.
        public static IReadOnlyList<string> OfName(IClientService clientService, int accentColorId)
        {
            var color = clientService.GetAccentColor(accentColorId);
            return Pairs(color.ForTheme(ElementTheme.Light), color.ForTheme(ElementTheme.Dark));
        }

        // Of a profile, or empty when none is chosen.
        public static IReadOnlyList<string> OfProfile(IClientService clientService, int profileAccentColorId)
        {
            return clientService.TryGetProfileColor(profileAccentColorId, out var color)
                ? Pairs(color.ForTheme(ElementTheme.Light).PaletteColors, color.ForTheme(ElementTheme.Dark).PaletteColors)
                : Array.Empty<string>();
        }

        // For either theme.
        public static string ToHex(Color color)
        {
            return string.Format("#{0:x2}{1:x2}{2:x2}{3:x2}", color.R, color.G, color.B, color.A);
        }

        public static string Pair(Color light, Color dark)
        {
            return ToHex(light) + "|" + ToHex(dark);
        }

        public static IReadOnlyList<string> Pairs(IReadOnlyList<Color> light, IReadOnlyList<Color> dark)
        {
            var pairs = new string[Math.Min(light.Count, dark.Count)];

            for (int i = 0; i < pairs.Length; i++)
            {
                pairs[i] = string.Format("#{0:x2}{1:x2}{2:x2}|#{3:x2}{4:x2}{5:x2}", light[i].R, light[i].G, light[i].B, dark[i].R, dark[i].G, dark[i].B);
            }

            return pairs;
        }
    }
}
