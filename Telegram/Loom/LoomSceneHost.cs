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
using System.Text;
using Telegram.Controls;
using Telegram.Native.Graphics;
using Telegram.Navigation;
using Windows.UI.Xaml;

namespace Telegram.Views
{
    // The 3D figures of one open page, scene:<model> or scene:<model>:<palette>, by the names of
    // Scene3DModel and Scene3DPalette. The page tells of the pointer, and the window's frame clock draws them
    // while they are on screen.
    public sealed unsafe class LoomSceneHost : AnimatedImageLoader.IFrameTarget
    {
        // What still is a tap: a release this soon, in milliseconds, and this near, in points.
        private const ulong TapTimeout = 400;
        private const double TapSlop = 8;

        private readonly FrameworkElement _element;
        private readonly Action _failed;

        private readonly Dictionary<ulong, Scene> _scenes = new();
        private readonly List<Scene> _playing = new();

        // The clock of the window the figures play in, while one does.
        private AnimatedImageLoader.FrameFlusher? _flusher;

        private XamlRoot? _xamlRoot;
        private double _scale = 1;
        private bool _dark;
        private bool _closed;

        private Scene? _pressed;
        private ulong _pressedAt;
        private bool _moved;
        private double _turnedX;
        private double _turnedY;

        private sealed class Scene
        {
            public Scene(Scene3DVisual visual, string name, Scene3DModel model, Scene3DPalette palette)
            {
                Visual = visual;
                Name = name;
                Model = model;
                Palette = palette;
            }

            public Scene3DVisual Visual { get; }

            public string Name { get; }

            public Scene3DModel Model { get; }

            public Scene3DPalette Palette { get; }

            public double Width { get; set; }

            public double Height { get; set; }
        }

        // failed is called once a figure can't be drawn on this PC, for the page to show something else.
        public LoomSceneHost(FrameworkElement element, Action failed)
        {
            _element = element;
            _failed = failed;

            _dark = element.ActualTheme == ElementTheme.Dark;
            element.ActualThemeChanged += OnActualThemeChanged;
        }

        public bool IsClosed => _closed;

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
            if (_closed)
            {
                return 0;
            }

            if (_xamlRoot == null && _element.XamlRoot != null)
            {
                _xamlRoot = _element.XamlRoot;
                _xamlRoot.Changed += OnXamlRootChanged;
                _scale = _xamlRoot.RasterizationScale;
            }

            var visual = new Scene3DVisual(BootStrapper.Current.Compositor, model, palette)
            {
                IsDark = _dark
            };

            if (model == Scene3DModel.Diamond)
            {
                visual.IsSpinning = true;
            }

            var scene = new Scene(visual, Encoding.UTF8.GetString(item->Content->Name.Span.Slice(6)), model, palette);
            _scenes[item->Id] = scene;

            Arrange(scene, item);
            return LoomView.ToNative(visual.Visual);
        }

        public bool Change(LoomItem* item)
        {
            if (!_scenes.TryGetValue(item->Id, out var scene)
                || item->Content == null
                || !TryParse(item->Content->Name.Span, out var model, out var palette)
                || model != scene.Model
                || palette != scene.Palette)
            {
                return false;
            }

            Arrange(scene, item);
            return true;
        }

        private void Arrange(Scene scene, LoomItem* item)
        {
            var bounds = item->Content->Bounds;
            if (bounds.Width != scene.Width || bounds.Height != scene.Height)
            {
                scene.Width = bounds.Width;
                scene.Height = bounds.Height;
                scene.Visual.SetSize((float)scene.Width, (float)scene.Height, (float)_scale);
            }
        }

        public bool Drop(ulong item)
        {
            if (_scenes.Remove(item, out var scene))
            {
                Stop(scene);
                scene.Visual.Dispose();
                return true;
            }

            return false;
        }

        // A figure out of view gives its device back, and builds the scene again when it returns.
        public void Playable(ulong item, bool playable)
        {
            if (_closed || !_scenes.TryGetValue(item, out var scene))
            {
                return;
            }

            if (!playable)
            {
                Stop(scene);
            }
            else if (!_playing.Contains(scene))
            {
                _playing.Add(scene);

                if (_flusher == null)
                {
                    _flusher = AnimatedImageLoader.GetFlusher(_element.XamlRoot);
                    _flusher?.Subscribe(this);
                }
            }
        }

        private void Stop(Scene scene)
        {
            if (_pressed == scene)
            {
                _pressed = null;
            }

            _playing.Remove(scene);
            scene.Visual.Stop();

            if (_playing.Count == 0)
            {
                StopFrames();
            }
        }

        private void StopFrames()
        {
            _flusher?.Unsubscribe(this);
            _flusher = null;
        }

        bool AnimatedImageLoader.IFrameTarget.OnFrame(long time)
        {
            var drawn = false;
            var failed = false;

            for (int i = _playing.Count - 1; i >= 0; i--)
            {
                switch (_playing[i].Visual.Render())
                {
                    case Scene3DFrame.Drawn:
                        drawn = true;
                        break;
                    case Scene3DFrame.Failed:
                        failed = true;
                        _playing.RemoveAt(i);
                        break;
                }
            }

            if (_playing.Count == 0)
            {
                StopFrames();
            }

            if (failed)
            {
                _failed();
            }

            return drawn;
        }

        // x and y are from the figure's top left corner, also in a page read from the right.
        public void Press(string name, bool down, double x, double y)
        {
            if (down)
            {
                foreach (var scene in _scenes.Values)
                {
                    if (scene.Name == name)
                    {
                        _pressed = scene;
                        _pressedAt = Logger.TickCount;
                        _moved = false;
                        _turnedX = 0;
                        _turnedY = 0;

                        scene.Visual.BeginDrag();
                        break;
                    }
                }
            }
            else if (_pressed != null)
            {
                var radius = _pressed.Width / 2;
                if (!_moved && radius > 0 && Logger.TickCount - _pressedAt < TapTimeout)
                {
                    _pressed.Visual.Tap((float)((radius - x) / radius), (float)((radius - y) / radius));
                }

                _pressed.Visual.EndDrag();
                _pressed = null;
            }
        }

        // How far the pointer is from where it was pressed.
        public void Turn(double x, double y)
        {
            if (_pressed == null)
            {
                return;
            }

            _pressed.Visual.Drag((float)(_turnedX - x), (float)(_turnedY - y));
            _turnedX = x;
            _turnedY = y;

            if (x * x + y * y > TapSlop * TapSlop)
            {
                _moved = true;
            }
        }

        // The page is closing. It may open again, with a new host.
        public void Dispose()
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _pressed = null;
            _playing.Clear();
            StopFrames();

            _element.ActualThemeChanged -= OnActualThemeChanged;

            if (_xamlRoot != null)
            {
                _xamlRoot.Changed -= OnXamlRootChanged;
                _xamlRoot = null;
            }

            foreach (var scene in _scenes.Values)
            {
                scene.Visual.Dispose();
            }

            _scenes.Clear();
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            var dark = sender.ActualTheme == ElementTheme.Dark;
            if (dark != _dark)
            {
                _dark = dark;

                foreach (var scene in _scenes.Values)
                {
                    scene.Visual.IsDark = dark;
                }
            }
        }

        private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (sender.RasterizationScale != _scale)
            {
                _scale = sender.RasterizationScale;

                foreach (var scene in _scenes.Values)
                {
                    scene.Visual.SetSize((float)scene.Width, (float)scene.Height, (float)_scale);
                }
            }
        }
    }
}
