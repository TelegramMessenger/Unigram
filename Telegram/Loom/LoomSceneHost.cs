//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System;
using System.Collections.Generic;
using Telegram.Controls.Media;
using Telegram.Native.Graphics;
using Telegram.Navigation;
using Windows.UI;
using Windows.UI.Xaml.Media;

namespace Telegram.Views
{
    // The 3D figures of one open page, scene:<model> or scene:<model>:<palette>, by the names of
    // Scene3DModel and Scene3DPalette. Each is an element, since it takes a drag and a tap itself.
    public sealed unsafe class LoomSceneHost
    {
        private readonly Dictionary<ulong, Scene> _scenes = new();

        private sealed class Scene
        {
            public Scene(Scene3DPanel panel, Scene3DModel model, Scene3DPalette palette, uint tint)
            {
                Panel = panel;
                Model = model;
                Palette = palette;
                Tint = tint;
            }

            public Scene3DPanel Panel { get; }

            public Scene3DModel Model { get; }

            public Scene3DPalette Palette { get; }

            public uint Tint { get; set; }
        }

        public static bool TryParse(ReadOnlySpan<byte> name, out Scene3DModel model, out Scene3DPalette palette)
        {
            model = default;
            palette = default;

            if (!name.StartsWith("scene:"u8))
            {
                return false;
            }

            var figure = name.Slice(6);
            var options = figure.IndexOf((byte)':');
            if (options >= 0)
            {
                var look = figure.Slice(options + 1);
                figure = figure.Slice(0, options);

                if (look.SequenceEqual("Golden"u8))
                {
                    palette = Scene3DPalette.Golden;
                }
                else if (look.SequenceEqual("Ice"u8))
                {
                    palette = Scene3DPalette.Ice;
                }
                else if (look.SequenceEqual("Cool"u8))
                {
                    palette = Scene3DPalette.Cool;
                }
                else
                {
                    return false;
                }
            }

            if (figure.SequenceEqual("Deal"u8))
            {
                model = Scene3DModel.Deal;
            }
            else if (figure.SequenceEqual("Coin"u8))
            {
                model = Scene3DModel.Coin;
            }
            else if (figure.SequenceEqual("Star"u8))
            {
                model = Scene3DModel.Star;
            }
            else if (figure.SequenceEqual("Diamond"u8))
            {
                model = Scene3DModel.Diamond;
            }
            else
            {
                return false;
            }

            return true;
        }

        public bool Has(ulong item) => _scenes.ContainsKey(item);

        public nint Make(LoomItem* item, Scene3DModel model, Scene3DPalette palette)
        {
            var tint = item->Content->Tint;
            var panel = new Scene3DPanel
            {
                Model = model,
                Palette = palette,
                // The page scrolls on the compositor, which the panel can't see, so Playable runs it instead.
                IsPaused = true,
                FallbackText = GlyphOf(model, palette),
                FallbackFontSize = model == Scene3DModel.Diamond ? 120 : 96,
                FallbackFontFamily = BootStrapper.Current.Resources["SymbolThemeFontFamily"] as FontFamily,
                FallbackForeground = new SolidColorBrush(ColorOf(model, palette, tint))
            };

            if (model == Scene3DModel.Diamond)
            {
                panel.IsSpinning = true;
            }

            _scenes[item->Id] = new Scene(panel, model, palette, tint);

            return LoomView.ToNative(panel);
        }

        public bool Change(LoomItem* item)
        {
            if (!_scenes.TryGetValue(item->Id, out var scene)
                || !TryParse(item->Content->Name.Span, out var model, out var palette)
                || model != scene.Model
                || palette != scene.Palette)
            {
                return false;
            }

            var tint = item->Content->Tint;
            if (tint != scene.Tint)
            {
                scene.Tint = tint;
                scene.Panel.FallbackForeground = new SolidColorBrush(ColorOf(model, palette, tint));
            }

            return true;
        }

        public bool Drop(ulong item)
        {
            if (_scenes.TryGetValue(item, out var scene))
            {
                _scenes.Remove(item);
                scene.Panel.IsPaused = true;
                return true;
            }

            return false;
        }

        // A paused panel gives its device back, and builds the scene again when it returns.
        public void Playable(ulong item, bool playable)
        {
            if (_scenes.TryGetValue(item, out var scene))
            {
                scene.Panel.IsPaused = !playable;
            }
        }

        // The page is closing. It may open again, and make its figures anew.
        public void Dispose()
        {
            foreach (var scene in _scenes.Values)
            {
                scene.Panel.IsPaused = true;
            }

            _scenes.Clear();
        }

        private static string GlyphOf(Scene3DModel model, Scene3DPalette palette) => model switch
        {
            Scene3DModel.Deal => Icons.Premium16,
            Scene3DModel.Diamond => Icons.Ton,
            Scene3DModel.Star when palette == Scene3DPalette.Golden => Icons.StarFilled,
            _ => Icons.Premium
        };

        // The diamond's is the page's .foreground, which follows the theme.
        private static Color ColorOf(Scene3DModel model, Scene3DPalette palette, uint tint) => model switch
        {
            Scene3DModel.Diamond => Color.FromArgb((byte)(tint >> 24), (byte)(tint >> 16), (byte)(tint >> 8), (byte)tint),
            Scene3DModel.Star when palette == Scene3DPalette.Golden => Color.FromArgb(0xFF, 0xFE, 0xC8, 0x46),
            _ => Color.FromArgb(0xFF, 0xA7, 0x67, 0xFF)
        };
    }
}
