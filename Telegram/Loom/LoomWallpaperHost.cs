//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Telegram.Controls;
using Telegram.Controls.Chats;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.System;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Xaml;

namespace Telegram.Views
{
    // A page's answer for wallpaper:given:<key>. Dimming is the chat's dark theme dimming, in percent.
    public readonly record struct LoomWallpaper(Background Background, bool IsThumbnail = false, int Dimming = 0, ChatTheme Theme = null);

    // The chat wallpapers of one open page. Each is a ChatBackgroundVisual, the drawing the chat
    // itself shows, in a visual of the item's own, so that the page draws over it and clips it.
    public sealed unsafe class LoomWallpaperHost
    {
        private readonly IClientService _clientService;
        private readonly IEventAggregator _aggregator;
        private readonly Func<long, bool, LoomWallpaper> _given;
        private readonly FrameworkElement _element;
        private readonly DispatcherQueue _dispatcherQueue;
        private readonly DispatcherQueueHandler _defaultChanged;

        private readonly Dictionary<ulong, Wallpaper> _wallpapers = new();

        private XamlRoot _xamlRoot;
        private double _scale = 1;
        private bool _dark;
        private bool _watching;
        private bool _listening;
        private bool _closed;

        // Set on TDLib's thread.
        private int _defaultPosted;

        public LoomWallpaperHost(IClientService clientService, FrameworkElement element, Func<long, bool, LoomWallpaper> given)
        {
            _clientService = clientService;
            _aggregator = clientService?.Session.Aggregator;
            _given = given;
            _element = element;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
            _defaultChanged = OnDefaultChanged;
        }

        public bool IsClosed => _closed;

        public static bool TryParse(ReadOnlySpan<byte> name, out bool given, out long key)
        {
            given = false;
            key = 0;

            if (!name.StartsWith("wallpaper:"u8))
            {
                return false;
            }

            name = name.Slice(10);

            if (name.SequenceEqual("default"u8))
            {
                return true;
            }

            if (name.StartsWith("given:"u8) && Utf8Parser.TryParse(name.Slice(6), out key, out int consumed) && consumed == name.Length - 6)
            {
                given = true;
                return true;
            }

            key = 0;
            return false;
        }

        public bool Has(ulong item) => _wallpapers.ContainsKey(item);

        public nint Make(LoomItem* item, bool given, long key)
        {
            if (_closed || item->Content == null)
            {
                return 0;
            }

            Watch();

            var wallpaper = new Wallpaper(this, given, key);
            _wallpapers[item->Id] = wallpaper;

            if (!given)
            {
                Listen();
            }

            // The size first: a pattern is drawn once there is a height to cover.
            var bounds = item->Content->Bounds;
            wallpaper.Arrange((float)bounds.Width, (float)bounds.Height);

            Apply(wallpaper, true);
            return LoomView.ToNative(wallpaper.Visual);
        }

        // False when the item is not a wallpaper any more, and Loom then drops it and asks again.
        public bool Change(LoomItem* item)
        {
            if (!_wallpapers.TryGetValue(item->Id, out var wallpaper))
            {
                return false;
            }

            var content = item->Content;
            if (content == null || !TryParse(content->Name.Span, out bool given, out long key))
            {
                return false;
            }

            wallpaper.Arrange((float)content->Bounds.Width, (float)content->Bounds.Height);

            if (given != wallpaper.IsGiven || key != wallpaper.Key)
            {
                wallpaper.IsGiven = given;
                wallpaper.Key = key;

                if (!given)
                {
                    Listen();
                }

                Apply(wallpaper, true);
            }

            return true;
        }

        public bool Drop(ulong item)
        {
            if (!_wallpapers.Remove(item, out var wallpaper))
            {
                return false;
            }

            wallpaper.Close();
            return true;
        }

        // A given wallpaper is shown again when the page's answer for it has changed.
        public void Refresh(long key)
        {
            if (_closed)
            {
                return;
            }

            foreach (var wallpaper in _wallpapers.Values)
            {
                if (wallpaper.IsGiven && wallpaper.Key == key)
                {
                    Apply(wallpaper, false);
                }
            }
        }

        public void Dispose()
        {
            _closed = true;

            if (_listening)
            {
                _aggregator.Unsubscribe(this);
                _listening = false;
            }

            if (_watching)
            {
                _element.ActualThemeChanged -= OnActualThemeChanged;
                _watching = false;
            }

            if (_xamlRoot != null)
            {
                _xamlRoot.Changed -= OnXamlRootChanged;
                _xamlRoot = null;
            }

            foreach (var wallpaper in _wallpapers.Values)
            {
                wallpaper.Close();
            }

            _wallpapers.Clear();
        }

        // The page has a window by the time it builds its first item, but the theme is watched
        // whether or not it does.
        private void Watch()
        {
            if (!_watching)
            {
                _watching = true;
                _dark = _element.ActualTheme == ElementTheme.Dark;
                _element.ActualThemeChanged += OnActualThemeChanged;
            }

            if (_xamlRoot == null && _element.XamlRoot != null)
            {
                _xamlRoot = _element.XamlRoot;
                _xamlRoot.Changed += OnXamlRootChanged;
                _scale = _xamlRoot.RasterizationScale;
            }
        }

        private void Listen()
        {
            if (_listening || _aggregator == null)
            {
                return;
            }

            _listening = true;
            _aggregator.Subscribe<UpdateDefaultBackground>(this, Handle);
        }

        // TDLib's thread, after the client service has stored the background.
        private void Handle(UpdateDefaultBackground update)
        {
            if (Interlocked.Exchange(ref _defaultPosted, 1) == 0)
            {
                _dispatcherQueue.TryEnqueue(_defaultChanged);
            }
        }

        private void OnDefaultChanged()
        {
            Volatile.Write(ref _defaultPosted, 0);

            if (_closed)
            {
                return;
            }

            foreach (var wallpaper in _wallpapers.Values)
            {
                if (!wallpaper.IsGiven)
                {
                    Apply(wallpaper, false);
                }
            }
        }

        // A runtime theme switch and the default background that comes with it arrive in no fixed
        // order, so each shows what the account has for the theme in force.
        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            var dark = sender.ActualTheme == ElementTheme.Dark;
            if (_closed || dark == _dark)
            {
                return;
            }

            _dark = dark;

            foreach (var wallpaper in _wallpapers.Values)
            {
                Apply(wallpaper, false);
            }
        }

        private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (_closed || sender.RasterizationScale == _scale)
            {
                return;
            }

            _scale = sender.RasterizationScale;

            foreach (var wallpaper in _wallpapers.Values)
            {
                wallpaper.Rescale();
            }
        }

        private LoomWallpaper Resolve(Wallpaper wallpaper)
        {
            if (wallpaper.IsGiven)
            {
                return _given != null ? _given(wallpaper.Key, _dark) : default;
            }

            var background = _clientService?.GetDefaultBackground(_dark) ?? ChatBackgroundControl.GetFallbackBackground(_dark);
            return new LoomWallpaper(background);
        }

        // Only a real difference is drawn, as ChatBackgroundControl decides it: a background that
        // is the same as the one shown is left on screen, and never fades.
        private void Apply(Wallpaper wallpaper, bool force)
        {
            var next = Resolve(wallpaper);
            if (next.Background == null)
            {
                return;
            }

            var previous = wallpaper.Applied;
            if (!force && previous.Background != null && wallpaper.AppliedDark == _dark && previous.IsThumbnail == next.IsThumbnail && previous.Dimming == next.Dimming && previous.Theme == next.Theme && previous.Background.AreTheSame(next.Background))
            {
                return;
            }

            wallpaper.Applied = next;
            wallpaper.AppliedDark = _dark;
            wallpaper.Show(_clientService, next);
        }

        private sealed class Wallpaper : IChatBackgroundHost
        {
            private readonly LoomWallpaperHost _host;
            private readonly ChatBackgroundVisual _background;
            private readonly DispatcherQueueHandler _posted;

            // Sized by the page: what the background draws is relative to it.
            public readonly ContainerVisual Visual;

            private ContainerVisual _root;
            private SpriteVisual _underlay;
            private bool _negative;
            private int _dimming;
            private bool _closed;

            private float _width;
            private float _height;

            public bool IsGiven;
            public long Key;

            public LoomWallpaper Applied;
            public bool AppliedDark;

            public Wallpaper(LoomWallpaperHost host, bool given, long key)
            {
                _host = host;
                _background = new ChatBackgroundVisual(this);
                _posted = OnPosted;

                Visual = BootStrapper.Current.Compositor.CreateContainerVisual();

                IsGiven = given;
                Key = key;
            }

            public void Arrange(float width, float height)
            {
                if (width == _width && height == _height)
                {
                    return;
                }

                _width = width;
                _height = height;
                _background.Arrange(width, height);
            }

            public void Rescale()
            {
                _background.Arrange(_width, _height);
            }

            public void Show(IClientService clientService, LoomWallpaper wallpaper)
            {
                _background.UpdateSource(clientService, wallpaper.Background, wallpaper.IsThumbnail, wallpaper.Theme);

                if (_dimming != wallpaper.Dimming)
                {
                    _dimming = wallpaper.Dimming;

                    if (_root != null)
                    {
                        _root.Opacity = Opacity;
                    }

                    UpdateUnderlay();
                }
            }

            public void Close()
            {
                _closed = true;
                _background.Unload();
            }

            private float Opacity => 1 - _dimming / 100f;

            // Dimming is the background's opacity over black, which an inverted pattern is drawn over too.
            private void UpdateUnderlay()
            {
                var show = _negative || _dimming != 0;
                if (show && _underlay == null)
                {
                    var compositor = BootStrapper.Current.Compositor;

                    _underlay = compositor.CreateSpriteVisual();
                    _underlay.Brush = compositor.CreateColorBrush(Colors.Black);
                    _underlay.RelativeSizeAdjustment = Vector2.One;

                    Visual.Children.InsertAtBottom(_underlay);
                }

                if (_underlay != null)
                {
                    _underlay.IsVisible = show;
                }
            }

            private void OnPosted()
            {
                if (!_closed)
                {
                    _background.UpdatePosted();
                }
            }

            void IChatBackgroundHost.Attach(ContainerVisual root)
            {
                _root = root;
                _root.Opacity = Opacity;

                Visual.Children.InsertAtTop(root);
            }

            bool IChatBackgroundHost.IsReady => !_closed;

            bool IChatBackgroundHost.IsConnected => !_closed;

            bool IChatBackgroundHost.IsDisconnected => _closed;

            // Not an element, so UpdateManager calls it on TDLib's thread.
            bool IChatBackgroundHost.HasThreadAccess => false;

            void IChatBackgroundHost.Post()
            {
                _host._dispatcherQueue.TryEnqueue(_posted);
            }

            double IChatBackgroundHost.RasterizationScale => _host._scale;

            ElementTheme IChatBackgroundHost.ActualTheme => _host._dark ? ElementTheme.Dark : ElementTheme.Light;

            // The page rounds it, with .clip().
            float IChatBackgroundHost.CornerRadius => 0;

            float IChatBackgroundHost.Opacity => Opacity;

            AnimatedImage IChatBackgroundHost.Symbol => null;

            AnimatedImage IChatBackgroundHost.Model => null;

            void IChatBackgroundHost.ShowUnderlay(bool black)
            {
                if (_negative != black)
                {
                    _negative = black;
                    UpdateUnderlay();
                }
            }

            void IChatBackgroundHost.OnScrimVisualChanged()
            {
            }
        }
    }
}
