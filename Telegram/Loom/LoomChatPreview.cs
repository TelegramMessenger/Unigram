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
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Windows.UI;
using Windows.UI.Xaml;

namespace Telegram.Views
{
    // The colors of the prelude's ChatPreview, light|dark, so that switching between the two needs nothing from the app.
    // A page makes it again on WindowContext.ChatThemeChanged, which a new accent or chat theme raises too. The page declares it as
    // type ChatLook { incoming: string, outgoing: string, outgoingFill: [string], incomingText: string, outgoingText: string, incomingTime: string, outgoingTime: string, incomingEdge: string, outgoingEdge: string, incomingHeader: string }
    public sealed record LoomChatLook(string Incoming, string Outgoing, IReadOnlyList<string> OutgoingFill, string IncomingText, string OutgoingText, string IncomingTime, string OutgoingTime, string IncomingEdge, string OutgoingEdge, string IncomingHeader)
    {
        // What the window's own chats look like now.
        public static LoomChatLook Of(WindowContext? window)
        {
            return Of(window?.LightSettings, window?.DarkSettings);
        }

        // What chats look like with a theme's settings. The app's own theme stands in for those that are null.
        public static LoomChatLook Of(ThemeSettings? light, ThemeSettings? dark)
        {
            var lightInfo = Theme.Resolve(TelegramTheme.Light, light);
            var darkInfo = Theme.Resolve(TelegramTheme.Dark, dark);

            string Pair(string key, bool outgoing)
            {
                return LoomColors.Pair(ColorOf(lightInfo, TelegramTheme.Light, key, outgoing), ColorOf(darkInfo, TelegramTheme.Dark, key, outgoing));
            }

            return new LoomChatLook(
                Pair("MessageBackground", false),
                Pair("MessageBackground", true),
                FillOf(light ?? AppSettings.Appearance.GetSettings(TelegramTheme.Light), dark ?? AppSettings.Appearance.GetSettings(TelegramTheme.Dark),
                    ColorOf(lightInfo, TelegramTheme.Light, "MessageBackground", true), ColorOf(darkInfo, TelegramTheme.Dark, "MessageBackground", true)),
                Pair("MessageForeground", false),
                Pair("MessageForeground", true),
                Pair("MessageSubtleLabel", false),
                Pair("MessageSubtleLabel", true),
                Pair("MessageElevation", false),
                Pair("MessageElevation", true),
                Pair("MessageHeaderForeground", false));
        }

        private static Color ColorOf(ThemeAccentInfo? info, TelegramTheme requested, string key, bool outgoing)
        {
            if (info?.Values != null && info.Values.TryGetValue(key + (outgoing ? "Outgoing" : "Incoming"), out Color color))
            {
                return color;
            }

            var dark = (info?.Parent ?? requested) == TelegramTheme.Dark;
            var defaults = outgoing
                ? dark ? ThemeOutgoing.DefaultDark : ThemeOutgoing.DefaultLight
                : dark ? ThemeIncoming.DefaultDark : ThemeIncoming.DefaultLight;

            return defaults[key + "Brush"];
        }

        // Empty when neither theme has a gradient. A page has one list for both themes, so when they differ in length
        // each is written with as many colors as leave its gradient as it is.
        private static IReadOnlyList<string> FillOf(ThemeSettings? light, ThemeSettings? dark, Color lightColor, Color darkColor)
        {
            var lightStops = StopsOf(light);
            var darkStops = StopsOf(dark);

            if (lightStops.Length == 0 && darkStops.Length == 0)
            {
                return Array.Empty<string>();
            }

            var lightSteps = Math.Max(lightStops.Length - 1, 1);
            var darkSteps = Math.Max(darkStops.Length - 1, 1);

            var steps = lightSteps;
            while (steps % darkSteps != 0)
            {
                steps += lightSteps;
            }

            var fill = new string[steps + 1];

            for (int i = 0; i <= steps; i++)
            {
                fill[i] = LoomColors.Pair(ColorAt(lightStops, i, steps, lightColor), ColorAt(darkStops, i, steps, darkColor));
            }

            return fill;
        }

        private static Color[] StopsOf(ThemeSettings? settings)
        {
            if (settings?.OutgoingMessageFill is BackgroundFillGradient gradient)
            {
                return [gradient.TopColor.ToColor(), gradient.BottomColor.ToColor()];
            }
            else if (settings?.OutgoingMessageFill is BackgroundFillFreeformGradient freeform)
            {
                Span<int> sorted = stackalloc int[4];
                var count = settings.AnimateOutgoingMessageFill
                    ? TdBackground.SortByLuminance(freeform.Colors, sorted)
                    : TdBackground.Reverse(freeform.Colors, sorted);

                var stops = new Color[count];

                for (int i = 0; i < count; i++)
                {
                    stops[i] = sorted[i].ToColor();
                }

                return stops;
            }

            return Array.Empty<Color>();
        }

        private static Color ColorAt(Color[] stops, int index, int steps, Color color)
        {
            if (stops.Length == 0)
            {
                return color;
            }

            var at = index * (stops.Length - 1) / (double)steps;
            var first = Math.Min((int)at, stops.Length - 1);
            var from = stops[first];
            var to = stops[Math.Min(first + 1, stops.Length - 1)];

            byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * (at - first));

            return Color.FromArgb(Mix(from.A, to.A), Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
        }
    }

    // The colors of a name, and of the replies to it and the links it sends. Emoji is the custom emoji over the reply, and Model a gift's, in its own colors. The page declares it as
    // type ChatName { color: string, line: string, stripe: string, secondStripe: string, emoji: int, model: int }
    public sealed record LoomChatName(string Color, string Line, string Stripe, string SecondStripe, long Emoji, long Model)
    {
        public static LoomChatName Of(IClientService clientService, User user)
        {
            return user.UpgradedGiftColors != null
                ? Of(user.UpgradedGiftColors)
                : Of(clientService, user.AccentColorId, user.BackgroundCustomEmojiId);
        }

        public static LoomChatName Of(IClientService clientService, Chat chat)
        {
            return chat.UpgradedGiftColors != null
                ? Of(chat.UpgradedGiftColors)
                : Of(clientService, chat.AccentColorId, chat.BackgroundCustomEmojiId);
        }

        public static LoomChatName Of(IClientService clientService, int accentColorId, long customEmojiId)
        {
            var colors = LoomColors.OfName(clientService, accentColorId);
            return new LoomChatName(colors[0], colors[0], At(colors, 1), At(colors, 2), customEmojiId, 0);
        }

        public static LoomChatName Of(UpgradedGiftColors gift)
        {
            var light = gift.ForTheme(ElementTheme.Light, out Color lightAccent);
            var dark = gift.ForTheme(ElementTheme.Dark, out Color darkAccent);
            var colors = LoomColors.Pairs(light, dark);

            return new LoomChatName(LoomColors.Pair(lightAccent, darkAccent), colors[0], At(colors, 1), At(colors, 2), gift.SymbolCustomEmojiId, gift.ModelCustomEmojiId);
        }

        private static string At(IReadOnlyList<string> colors, int index)
        {
            return index < colors.Count ? colors[index] : string.Empty;
        }
    }

    // A message, whose Space keeps its text and its time apart: 8 points, and 22 more for the ticks of an outgoing one. The page declares it as
    // type ChatMessage { text: string, time: string, space: string }
    public sealed record LoomChatMessage(string Text, string Time, string Space)
    {
        // The space may start a new line, and nothing after it may.
        private const string IncomingSpace = "\u200B\u00A0\u00A0\u00A0";
        private const string OutgoingSpace = "\u200B\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0";

        public static LoomChatMessage Of(string text, DateTime date, bool outgoing)
        {
            return new LoomChatMessage(text, Formatter.Time(date).Replace(' ', '\u00A0'), outgoing ? OutgoingSpace : IncomingSpace);
        }
    }
}
