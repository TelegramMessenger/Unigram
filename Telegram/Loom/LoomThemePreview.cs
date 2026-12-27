//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System.Collections.Generic;
using System.Linq;
using Telegram.Common;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI;
using Windows.UI.Xaml.Media;

namespace Telegram.Views
{
    // A theme as ThemePreview in the prelude draws it, over its own wallpaper. The page answers for the
    // wallpaper in GetGivenWallpaper, by the number given here.
    public sealed class LoomThemePreview
    {
        public LoomThemePreview(string id, string name, bool selected, long wallpaper, ThemeInfoBase info, ThemeSettings? settings)
        {
            Id = id;
            Name = name;
            Selected = selected;
            Wallpaper = wallpaper;
            Accent = LoomColors.ToHex(info.AccentColor);
            Incoming = LoomColors.ToHex(info.MessageBackgroundColor);

            var brush = settings?.OutgoingMessageFill switch
            {
                BackgroundFillGradient gradient => TdBackground.GetGradient(gradient.TopColor, gradient.BottomColor, gradient.RotationAngle),
                BackgroundFillFreeformGradient freeform => TdBackground.GetGradient(freeform.Colors, settings.AnimateOutgoingMessageFill),
                _ => TdBackground.GetGradient(info.MessageBackgroundOutColor, info.MessageBackgroundOutColor, 0)
            };

            Outgoing = brush.GradientStops.Select(ToHex).ToList();
            Start = new double[] { brush.StartPoint.X, brush.StartPoint.Y };
            End = new double[] { brush.EndPoint.X, brush.EndPoint.Y };
        }

        public string Id { get; }

        public string Name { get; }

        public bool Selected { get; }

        public long Wallpaper { get; }

        public string Accent { get; }

        public string Incoming { get; }

        // The gradient of the outgoing bubble, and where it runs from and to, in its own size.
        public IReadOnlyList<string> Outgoing { get; }

        public IReadOnlyList<double> Start { get; }

        public IReadOnlyList<double> End { get; }

        private static string ToHex(GradientStop stop)
        {
            return LoomColors.ToHex(stop.Color);
        }
    }
}
