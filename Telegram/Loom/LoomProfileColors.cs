//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System;
using System.Collections.Generic;
using Telegram.Common;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI;
using Windows.UI.Xaml;

namespace Telegram.Views
{
    // A circle of ColorChoices, in the light theme's colors whatever the theme.
    public sealed record LoomColorChoice(int Id, IReadOnlyList<string> Colors)
    {
        public static IReadOnlyList<LoomColorChoice> OfNames(IClientService clientService)
        {
            var colors = clientService.GetAvailableAccentColors();
            var choices = new LoomColorChoice[colors.Count];

            for (int i = 0; i < choices.Length; i++)
            {
                choices[i] = new LoomColorChoice(colors[i].Id, LoomProfileCover.ToHex(colors[i].LightThemeColors));
            }

            return choices;
        }

        public static IReadOnlyList<LoomColorChoice> OfProfiles(IClientService clientService)
        {
            var colors = clientService.GetAvailableProfileColors();
            var choices = new LoomColorChoice[colors.Count];

            for (int i = 0; i < choices.Length; i++)
            {
                choices[i] = new LoomColorChoice(colors[i].Id, LoomProfileCover.ToHex(colors[i].LightThemeColors.PaletteColors));
            }

            return choices;
        }
    }

    // What ProfileCover draws: the background from top to bottom, the ring around the picture clockwise from
    // its top, and the emoji of the pattern, 0 for none.
    public sealed record LoomProfileCover(bool Colored, IReadOnlyList<string> Background, IReadOnlyList<string> Ring, long Emoji)
    {
        // As many as ProfileCover divides its ring in.
        private const int RingParts = 16;

        private static readonly Color _ringTop = Color.FromArgb(0xFF, 0x34, 0xC7, 0x6F);
        private static readonly Color _ringBottom = Color.FromArgb(0xFF, 0x3D, 0xA1, 0xFD);

        public static LoomProfileCover Of(IClientService clientService, int profileAccentColorId, long customEmojiId)
        {
            if (clientService.TryGetProfileColor(profileAccentColorId, out var color))
            {
                var light = color.ForTheme(ElementTheme.Light);
                var dark = color.ForTheme(ElementTheme.Dark);

                return new LoomProfileCover(true,
                    new[] { LoomColors.Pair(TopOf(light), TopOf(dark)), LoomColors.Pair(light.BackgroundColors[0], dark.BackgroundColors[0]) },
                    RingOf(light.StoryColors, dark.StoryColors),
                    customEmojiId);
            }

            return new LoomProfileCover(false, Array.Empty<string>(), RingOf(null, null), customEmojiId);
        }

        public static LoomProfileCover Of(EmojiStatusTypeUpgradedGift gift)
        {
            var top = gift.BackdropColors.CenterColor.ToColor();
            var bottom = gift.BackdropColors.EdgeColor.ToColor();

            return new LoomProfileCover(true, new[] { LoomColors.Pair(top, top), LoomColors.Pair(bottom, bottom) }, RingOf(null, null), gift.SymbolCustomEmojiId);
        }

        public static IReadOnlyList<string> ToHex(IReadOnlyList<Color> colors)
        {
            var values = new string[colors.Count];

            for (int i = 0; i < values.Length; i++)
            {
                values[i] = LoomColors.ToHex(colors[i]);
            }

            return values;
        }

        private static Color TopOf(ProfileColors colors) => colors.BackgroundColors[colors.BackgroundColors.Count > 1 ? 1 : 0];

        // A line can't be drawn in a gradient, so each part of the ring has the color at the height of its middle.
        private static IReadOnlyList<string> RingOf(IReadOnlyList<Color>? light, IReadOnlyList<Color>? dark)
        {
            var parts = new string[RingParts];

            for (int i = 0; i < parts.Length; i++)
            {
                var height = (1 - Math.Cos(2 * Math.PI * (i + 0.5) / parts.Length)) / 2;
                parts[i] = LoomColors.Pair(At(light, height), At(dark, height));
            }

            return parts;
        }

        private static Color At(IReadOnlyList<Color>? colors, double height)
        {
            var top = colors?.Count > 1 ? colors[0] : _ringTop;
            var bottom = colors?.Count > 1 ? colors[1] : _ringBottom;

            return Color.FromArgb(0xFF, Between(top.R, bottom.R, height), Between(top.G, bottom.G, height), Between(top.B, bottom.B, height));
        }

        private static byte Between(byte from, byte to, double position) => (byte)Math.Round(from + (to - from) * position);
    }
}
