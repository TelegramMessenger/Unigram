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
using System.Numerics;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Services;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace Telegram.Views
{
    // The StorageRing of one open page, named ring. The page has the size in the middle, and tells of the pointer.
    public sealed unsafe class LoomRingHost
    {
        private readonly FrameworkElement _element;
        private readonly Func<IList<StorageChartItem>?> _items;

        private StorageRing? _ring;
        private ulong _item;
        private Vector2 _size;

        private XamlRoot? _xamlRoot;
        private double _scale = 1;
        private bool _closed;

        // items answers null while the page is loading.
        public LoomRingHost(FrameworkElement element, Func<IList<StorageChartItem>?> items)
        {
            _element = element;
            _items = items;

            element.ActualThemeChanged += OnActualThemeChanged;
        }

        public bool IsClosed => _closed;

        public static bool Is(ReadOnlySpan<byte> name) => name.SequenceEqual("ring"u8);

        public bool Has(ulong item) => _ring != null && _item == item;

        public nint Make(LoomItem* item)
        {
            if (_closed || _ring != null)
            {
                return 0;
            }

            if (_xamlRoot == null && _element.XamlRoot != null)
            {
                _xamlRoot = _element.XamlRoot;
                _xamlRoot.Changed += OnXamlRootChanged;
                _scale = _xamlRoot.RasterizationScale;
            }

            _ring = new StorageRing();
            _item = item->Id;

            UpdateBackground();
            Arrange(item);
            Refresh();

            return LoomView.ToNative(_ring.Visual);
        }

        public bool Change(LoomItem* item)
        {
            if (item->Content == null || !Is(item->Content->Name.Span))
            {
                return false;
            }

            Arrange(item);
            return true;
        }

        public bool Drop(ulong item)
        {
            if (!Has(item))
            {
                return false;
            }

            _ring?.Stop();
            _ring = null;
            return true;
        }

        // Out of view the spinner and the icons stop.
        public void Playable(ulong item, bool playable)
        {
            if (_closed || !Has(item))
            {
                return;
            }

            if (playable)
            {
                _ring?.Start();
            }
            else
            {
                _ring?.Stop();
            }
        }

        public void Refresh()
        {
            _ring?.SetItems(_items(), true);
        }

        // x is from the start of the line, which is also where the ring counts from.
        public void Hover(bool inside, double x, double y)
        {
            if (inside)
            {
                _ring?.Hover((float)x, (float)y);
            }
            else
            {
                _ring?.ClearHover();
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
            _element.ActualThemeChanged -= OnActualThemeChanged;

            if (_xamlRoot != null)
            {
                _xamlRoot.Changed -= OnXamlRootChanged;
                _xamlRoot = null;
            }

            _ring?.Stop();
            _ring = null;
        }

        private void Arrange(LoomItem* item)
        {
            var bounds = item->Content->Bounds;
            _size = new Vector2((float)bounds.Width, (float)bounds.Height);

            Arrange();
        }

        // Loom doesn't mirror what an app draws, as XAML does with a StorageChart.
        private void Arrange()
        {
            if (_ring != null)
            {
                var mirrored = LocaleService.Current.FlowDirection == FlowDirection.RightToLeft;

                _ring.Visual.CenterPoint = new Vector3(_size / 2, 0);
                _ring.Visual.Scale = new Vector3(mirrored ? -1 : 1, 1, 1);
                _ring.Arrange(_size, (float)_scale, mirrored);
            }
        }

        private void UpdateBackground()
        {
            Color? layer = Theme.Current.TryGetBrush("LayerFillColorDefaultBrush", _element.ActualTheme, out Brush brush) && brush is SolidColorBrush solid
                ? solid.Color
                : null;

            _ring?.SetBackground(_element.ActualTheme == ElementTheme.Dark, layer);
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            UpdateBackground();
        }

        private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (sender.RasterizationScale != _scale)
            {
                _scale = sender.RasterizationScale;
                Arrange();
            }
        }
    }
}
