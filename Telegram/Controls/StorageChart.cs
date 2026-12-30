//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Numerics;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Td.Api;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls
{
    // StorageRing for a XAML page, with the size in the middle.
    public partial class StorageChart : Grid
    {
        private readonly StorageRing _ring = new();

        private readonly TextBlock _topText;
        private readonly TextBlock _bottomText;

        public StorageChart()
        {
            var ringHost = new Border();
            ElementComposition.SetElementChildVisual(ringHost, _ring.Visual);

            _topText = new TextBlock
            {
                Style = BootStrapper.Current.Resources["PopupTextBlockStyle"] as Style,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, -4)
            };

            _bottomText = new TextBlock
            {
                Style = BootStrapper.Current.Resources["InfoBodyTextBlockStyle"] as Style,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var centerHost = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            centerHost.Children.Add(_topText);
            centerHost.Children.Add(_bottomText);

            // A panel with nothing painted in it is not hit-testable, and neither is a child visual.
            Background = new SolidColorBrush(Colors.Transparent);

            // Every category the ring draws is listed underneath it, with its name and its size, so
            // there is nothing here a screen reader can reach that it cannot reach better below.
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);

            Children.Add(ringHost);
            Children.Add(centerHost);

            // XAML writes the opacity of an element's visual only when UIElement.Opacity is
            // assigned, which nothing here does, so an expression can own it.
            var center = ElementComposition.GetElementVisual(centerHost);
            var opacity = center.Compositor.CreateExpressionAnimation("(1 - S.Loading) * (1 - S.Complete)");
            opacity.SetReferenceParameter("S", _ring.State);
            center.StartAnimation("Opacity", opacity);

            ActualThemeChanged += OnActualThemeChanged;
            UpdateBackground();

            PointerMoved += OnPointerMoved;
            PointerExited += OnPointerExited;
            PointerCanceled += OnPointerExited;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        /// <summary>
        /// What the ring shows. Null is the loading state, which is what the pages bind until their
        /// statistics come back.
        /// </summary>
        public IList<StorageChartItem> Items
        {
            get => _ring.Items;
            set => SetItems(value, true);
        }

        public void SetItems(IList<StorageChartItem> items, bool animated)
        {
            _ring.SetItems(items, animated);

            if (items != null)
            {
                var readable = FileSizeConverter.Convert(_ring.Total, true).Split(' ');

                _topText.Text = readable[0];
                _bottomText.Text = readable.Length > 1 ? readable[1] : string.Empty;
            }
        }

        public void Update(int index, bool visible)
        {
            var items = Items;
            if (items == null || index < 0 || index >= items.Count)
            {
                return;
            }

            items[index].IsVisible = visible;
            SetItems(items, true);
        }

        #region SeparatorBrush

        /// <summary>
        /// What the page lays over the window behind the chart.
        /// </summary>
        public SolidColorBrush SeparatorBrush
        {
            get => (SolidColorBrush)GetValue(SeparatorBrushProperty);
            set => SetValue(SeparatorBrushProperty, value);
        }

        public static readonly DependencyProperty SeparatorBrushProperty =
            DependencyProperty.Register(nameof(SeparatorBrush), typeof(SolidColorBrush), typeof(StorageChart), new PropertyMetadata(null, OnSeparatorBrushChanged));

        private static void OnSeparatorBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((StorageChart)d).UpdateBackground();
        }

        #endregion

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsInfinity(availableSize.Width) ? StorageRing.Diameter : availableSize.Width;
            var size = new Size((float)width, StorageRing.Height);

            foreach (var child in Children)
            {
                child.Measure(size);
            }

            return size;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var bounds = new Rect(0, 0, finalSize.Width, finalSize.Height);

            foreach (var child in Children)
            {
                child.Arrange(bounds);
            }

            _ring.Arrange(finalSize.ToVector2(), (float)(XamlRoot?.RasterizationScale ?? 1), FlowDirection == FlowDirection.RightToLeft);

            return finalSize;
        }

        // A ThemeResource may hand back the same brush with a new color, which raises no property
        // change, so the theme is followed as well.
        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            UpdateBackground();
        }

        private void UpdateBackground()
        {
            _ring.SetBackground(ActualTheme == ElementTheme.Dark, SeparatorBrush?.Color);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // ActualTheme is not settled until the chart is in a tree, and raises no change for the
            // value it had all along.
            UpdateBackground();

            _ring.Start();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _ring.Stop();
        }

        private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            var position = e.GetCurrentPoint(this).Position;
            _ring.Hover((float)position.X, (float)position.Y);
        }

        private void OnPointerExited(object sender, PointerRoutedEventArgs e)
        {
            _ring.ClearHover();
        }
    }

    public partial class StorageChartItem : BindableBase
    {
        public string Name { get; set; }

        public string Glyph { get; set; }

        public long TotalBytes { get; set; }

        public long SentBytes { get; set; }

        public long ReceivedBytes { get; set; }

        public Color Stroke { get; set; }

        private bool _isVisible = true;
        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (Set(ref _isVisible, value) && _children == null)
                {
                    CheckState = value;
                }
            }
        }

        // What the row's checkbox shows, which is IsVisible everywhere but on the fold: that one is
        // indeterminate while only some of what it stands for is checked, so the row says how much
        // of it is going without having to be opened.
        private bool? _checkState = true;
        public bool? CheckState
        {
            get => _checkState;
            private set => Set(ref _checkState, value);
        }

        // Called rather than computed: a child being checked is not something the fold can see.
        public void UpdateCheckState()
        {
            var visible = 0;

            foreach (var child in _children)
            {
                if (child.IsVisible)
                {
                    visible++;
                }
            }

            bool? state = null;

            if (visible == 0)
            {
                state = false;
            }
            else if (visible == _children.Count)
            {
                state = true;
            }

            IsVisible = visible > 0;
            CheckState = state;
        }

        // Set on the fold and on nothing else: the categories that were too small to earn a row,
        // which this entry stands in for until it is expanded.
        private readonly List<StorageChartItem> _children;
        public IList<StorageChartItem> Children => _children;

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set => Set(ref _isExpanded, value);
        }

        protected List<FileType> _types;
        public IList<FileType> Types => _types;

        public StorageChartItem(StorageStatisticsByFileType statistics)
        {
            _types = new List<FileType>(1)
            {
                statistics.FileType
            };

            TotalBytes = statistics.Size;

            Initialize(statistics.FileType, false);
        }

        public StorageChartItem(NetworkStatisticsEntryFile statistics)
        {
            _types = new List<FileType>(1)
            {
                statistics.FileType
            };

            SentBytes = statistics.SentBytes;
            ReceivedBytes = statistics.ReceivedBytes;
            TotalBytes = statistics.SentBytes + statistics.ReceivedBytes;

            Initialize(statistics.FileType, true);
        }

        public StorageChartItem(FileType fileType)
        {
            _types = new List<FileType>(1)
            {
                fileType
            };

            SentBytes = 0;
            ReceivedBytes = 0;
            TotalBytes = 0;

            Initialize(fileType, true);
        }

        private void Initialize(FileType fileType, bool network)
        {
            switch (fileType)
            {
                case FileTypePhoto:
                    Name = Strings.LocalPhotoCache;
                    Glyph = Icons.ImageFilled;
                    Stroke = Color.FromArgb(0xFF, 0x32, 0x7F, 0xE5);
                    break;
                case FileTypeVideo:
                    Name = Strings.LocalVideoCache;
                    Glyph = Icons.VideoFilled;
                    Stroke = Color.FromArgb(0xFF, 0xDE, 0xBA, 0x08);
                    break;
                case FileTypeDocument:
                    Name = Strings.LocalDocumentCache;
                    Glyph = Icons.DocumentFilled;
                    Stroke = Color.FromArgb(0xFF, 0x61, 0xC7, 0x52);
                    break;
                case FileTypeAudio:
                    Name = Strings.LocalMusicCache;
                    Glyph = Icons.PlayCircleFilled;
                    Stroke = Color.FromArgb(0xFF, 0x7F, 0x79, 0xF3);
                    break;
                case FileTypeVideoNote:
                case FileTypeVoiceNote:
                    Name = Strings.LocalAudioCache;
                    Glyph = Icons.MicOnFilled;
                    Stroke = Color.FromArgb(0xFF, 0xE0, 0x53, 0x56);
                    break;
                case FileTypeSticker:
                    Name = Strings.AccDescrStickers;
                    Glyph = Icons.StickerFilled;
                    Stroke = Color.FromArgb(0xFF, 0x8F, 0xCF, 0x39);
                    break;
                case FileTypePhotoStory:
                case FileTypeVideoStory:
                    Name = Strings.LocalStoriesCache;
                    Glyph = Icons.Stories; // Not the right icon but currently not used
                    Stroke = Color.FromArgb(0xFF, 0x7F, 0x79, 0xF3);
                    break;
                default:
                    Name = network ? Strings.MessagesOverview : Strings.LocalMiscellaneousCache;
                    Glyph = Icons.ChatEmptyFilled;
                    Stroke = Color.FromArgb(0xFF, 0x58, 0xA8, 0xED);
                    break;
            }
        }

        public StorageChartItem Add(StorageStatisticsByFileType statistics)
        {
            _types.Add(statistics.FileType);
            TotalBytes += statistics.Size;
            return this;
        }

        public StorageChartItem Add(NetworkStatisticsEntryFile statistics)
        {
            _types.Add(statistics.FileType);
            SentBytes += statistics.SentBytes;
            ReceivedBytes += statistics.ReceivedBytes;
            TotalBytes += statistics.SentBytes + statistics.ReceivedBytes;
            return this;
        }

        // The fold. It owns every file type its children do, so clearing it clears them.
        //
        // Cyan is the one color of the ring's palette that no category claims.
        public StorageChartItem(List<StorageChartItem> children)
        {
            _children = children;
            _types = new List<FileType>(children.Count);

            foreach (var child in children)
            {
                _types.AddRange(child.Types);

                TotalBytes += child.TotalBytes;
                SentBytes += child.SentBytes;
                ReceivedBytes += child.ReceivedBytes;
            }

            Name = Strings.LocalOther;
            Glyph = Icons.MoreHorizontalFilled;
            Stroke = Color.FromArgb(0xFF, 0x40, 0xD0, 0xCA);

            UpdateCheckState();
        }
    }
}
