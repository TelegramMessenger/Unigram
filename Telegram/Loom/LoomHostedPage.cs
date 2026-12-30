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
using System.Linq;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace Telegram.Views
{
    // A page whose content is a Loom page: the presenter, the app's colors and fonts for it, and its
    // scroll position kept across navigation. A page only says which Loom page it shows.
    //
    // A page that derives from this one has no XAML, so App.CreatePage has to make it: without that
    // the navigation frame cannot activate it in a release build.
    public abstract partial class LoomHostedPage : HostedPage, IActivablePage
    {
        private static string? _emojiFont;
        private static int _localeVersion;

        // From MakePresenter, before the page is in the tree.
        private LoomPresenter _presenter = null!;
        private readonly Grid _root = new();
        private Theme? _theme;
        private double _position;

        protected LoomHostedPage()
        {
            Content = _root;

            ActualThemeChanged += OnActualThemeChanged;
        }

        // The page's class, made once for this page from the session's services. Navigation keeps
        // it as the DataContext, as it keeps a view model.
        protected abstract LoomView CreateView(ISession session);

        private StickyHeader? _header;
        private StickyHeaderChrome? _chrome;

        // The back button and an action over a page that draws its own collapsing title, with
        // ShowHeader off. They follow the header's Progress, which the page sets through Collapse:
        // the header itself is never in the tree, since the title is the page's.
        protected void UseStickyChrome(object? action = null)
        {
            _header = new StickyHeader();
            _chrome = new StickyHeaderChrome
            {
                Header = _header,
                Content = action
            };

            _root.Children.Add(_chrome);
            ExtendsUnderBanner = true;
        }

        // The page insets what it scrolls by as much, with its state banner.
        protected override void OnBannerHeightChanged()
        {
            if (_chrome != null)
            {
                _chrome.Margin = new Thickness(0, BannerHeight, 0, 0);
            }

            // Once scrolled, what is on screen would stay where it is, and the offset, with the title that follows
            // it, would move by the banner's height instead.
            var position = _presenter.ScrollPosition;
            (DataContext as ILoomHosted)?.OnBannerHeightChanged();

            if (position > 0)
            {
                _presenter.ScrollTo(position);
            }
        }

        private Button? _action;

        // The accent button in the page's header, Done or Save, hidden until ShowAction. Call it from
        // the constructor: the header takes Action when the page is navigated to, and never again.
        protected void UseAction(string text)
        {
            _action = new Button
            {
                Content = text,
                Style = BootStrapper.Current.Resources["AccentButtonStyle"] as Style,
                Visibility = Visibility.Collapsed
            };

            _action.Click += OnActionClick;
            Action = _action;
        }

        internal void ShowAction(bool visible, bool enabled = true)
        {
            if (_action != null)
            {
                _action.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                _action.IsEnabled = enabled;
            }
        }

        // For a page whose action isn't always the same.
        internal void SetActionText(string text)
        {
            if (_action != null)
            {
                _action.Content = text;
            }
        }

        private void OnActionClick(object sender, RoutedEventArgs e)
        {
            (DataContext as ILoomHosted)?.OnAction();
        }

        private Border? _anchor;

        // A MenuFlyout shown at a position ignores its Placement and always opens to the right of it, so one that
        // ends at the right of its view has to open under an element.
        internal bool ShowMenuAlignedRight(MenuFlyout flyout, LoomRect bounds)
        {
            if (_anchor == null)
            {
                _anchor = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false
                };

                _root.Children.Add(_anchor);
            }

            _anchor.Margin = new Thickness(bounds.X, bounds.Y, 0, 0);
            _anchor.Width = bounds.Width;
            _anchor.Height = bounds.Height;
            _anchor.UpdateLayout();

            return flyout.ShowAt(_anchor, FlyoutPlacementMode.BottomEdgeAlignedRight, FlyoutShowMode.Auto, MenuFlyoutAnimation.Standard);
        }

        // From 0 at rest to 1 collapsed, as StickyHeader's Progress.
        internal void Collapse(double progress)
        {
            _header?.Properties.InsertScalar("Progress", (float)progress);
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            LoomPages.Folder = AppPaths.InstalledPath;
            LoomView.Localize = Localize;
            LoomView.Glyph = Glyph;
            UseFonts();

            if (_theme == null)
            {
                _theme = Theme.Current;
                _theme.Updated += OnThemeUpdated;
            }

            UpdateTheme();

            if (DataContext is LoomView view)
            {
                _presenter.Open(view);

                // The pages of all windows share the strings they asked for, and the page before this one is still
                // open. Only an open page can have them asked for again.
                var version = LocaleService.Current.Version;
                if (_localeVersion != version)
                {
                    _localeVersion = version;
                    view.LocaleChanged();
                }
            }

            if (_position > 0)
            {
                _presenter.ScrollTo(_position);
                _position = 0;
            }
        }

        // Before the navigation service reads the DataContext, which it then drives as a view model.
        public void Activate(INavigationService navigationService)
        {
            MakePresenter(navigationService.Window);

            if (DataContext is not LoomView)
            {
                var view = CreateView(navigationService.Session);
                if (view is ILoomHosted hosted)
                {
                    hosted.Host = this;
                }

                DataContext = view;
            }
        }

        // In place of Activate, for a page in a frame with no navigation service, whose owner makes the view and
        // drives it. The frame's Released has to call Deactivate.
        internal void Show(LoomView view, WindowContext window)
        {
            MakePresenter(window);

            if (view is ILoomHosted hosted)
            {
                hosted.Host = this;
            }

            DataContext = view;
        }

        // Not in the constructor, which doesn't know the window.
        private void MakePresenter(WindowContext window)
        {
            if (_presenter == null)
            {
                _presenter = new LoomPresenter(LoomWindows.Of(window));
                _root.Children.Insert(0, _presenter.Element);
            }
        }

        // Not in OnNavigatedFrom, which comes before the exit animation: the page would play it empty.
        public void Deactivate(bool navigating)
        {
            if (IsLeaving && _theme != null)
            {
                _theme.Updated -= OnThemeUpdated;
                _theme = null;

                _presenter.Close();

                // The history may keep the view, which is not to keep this page with it.
                if (DataContext is ILoomHosted hosted)
                {
                    hosted.Host = null;
                }
            }
        }

        public void PopupOpened()
        {
        }

        public void PopupClosed()
        {
        }

        public override CompositionPropertySet GetScrollingProperties()
        {
            return _presenter.Scroll;
        }

        public override HostedPagePositionBase? GetPosition()
        {
            var position = _presenter.ScrollPosition;
            if (position <= 0)
            {
                return null;
            }

            return DataContext is ILoomHosted { StaysLoaded: true }
                ? new HostedPageListViewPosition(DataContext, position, string.Empty)
                : new HostedPageScrollViewerPosition(position);
        }

        // Comes before OnNavigatedTo, which opens the page.
        public override void SetPosition(HostedPagePositionBase position)
        {
            if (position is HostedPageScrollViewerPosition scrollViewerPosition)
            {
                _position = scrollViewerPosition.ScrollPosition;
            }
            else if (position is HostedPageListViewPosition { DataContext: ILoomHosted hosted } listViewPosition)
            {
                hosted.Host = this;
                hosted.Return();

                DataContext = listViewPosition.DataContext;
                _position = listViewPosition.ScrollPosition;
            }
        }

        private static string Localize(string key, long? count)
        {
            if (count is long number)
            {
                return Locale.Declension(key, number);
            }

            // The first four are the engine's own, for screen readers on rows that can be moved. It asks for them in English.
            return key switch
            {
                "Move up" => Strings.LinkAbove,
                "Move down" => Strings.LinkBelow,
                "Move earlier" => Strings.AccDescrMoveEarlier,
                "Move later" => Strings.AccDescrMoveLater,
                _ => LocaleService.Current.GetString(key)
            };
        }

        // A name ending in a size is drawn at it, as ChevronRight16, and any other at 24. A character
        // of the icon font is its own glyph, for view models shared with XAML pages that hold glyphs.
        private static LoomGlyph? Glyph(string name)
        {
            var text = Icons.Named(name);
            if (text == null)
            {
                if (name.Length != 1 || name[0] < '\uE000' || name[0] > '\uF8FF')
                {
                    return null;
                }

                text = name;
            }

            return new LoomGlyph(text, "Telegram", SizeOf(name));
        }

        // Only the font's sizes count, as two digits: MusicNote2 and TextHeader1 end in digits that are part of the
        // name, and Rewind524 is Rewind5 at 24.
        private static int SizeOf(string name)
        {
            if (name.Length > 2)
            {
                var tens = name[name.Length - 2] - '0';
                var ones = name[name.Length - 1] - '0';

                if (tens is >= 0 and <= 9 && ones is >= 0 and <= 9)
                {
                    var size = tens * 10 + ones;
                    if (size is 12 or 14 or 16 or 20 or 24 or 28 or 32 or 48)
                    {
                        return size;
                    }
                }
            }

            return 24;
        }

        // Both emoji sets are fonts of the same name, and the page finds fonts by name, so only the
        // one in use is given.
        private static void UseFonts()
        {
            var emojiFont = AppSettings.Appearance.EmojiSet == "microsoft"
                ? "Assets/Emoji/microsoft.ttf"
                : "Assets/Emoji/apple.ttf";

            if (_emojiFont != emojiFont)
            {
                _emojiFont = emojiFont;
                LoomPages.UseFonts(emojiFont, "Assets/Fonts/Telegram.ttf", "Assets/Fonts/Nunito.ttf");

                // Open pages draw their texts again, and a new one beside them would get the fonts from before.
                LoomView.AssetsChanged();
            }
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            UpdateTheme();
        }

        // Another emoji set or text font comes as an update of the theme too.
        private void OnThemeUpdated(object? sender, EventArgs e)
        {
            UseFonts();
            UpdateTheme();

            (DataContext as LoomViewBase)?.RefreshPictureFont();
        }

        // The page's colors by name, and the app's brushes they are.
        private static readonly (string Name, string Key)[] _colors =
        {
            ("text", "TextFillColorPrimaryBrush"),
            ("secondary", "SystemControlDisabledChromeDisabledLowBrush"),
            ("disabled", "SystemControlForegroundBaseLowBrush"),
            ("danger", "DangerButtonForeground"),
            ("critical", "SystemFillColorCriticalBrush"),
            ("success", "SystemFillColorSuccessBrush"),
            ("call", "MessageCallForegroundBrush"),
            ("callMissed", "MessageCallMissedForegroundBrush"),
            ("messageHeader", "MessageHeaderForegroundBrush"),
            ("subtleOver", "NavigationViewItemBackgroundPointerOver"),
            ("subtlePressed", "NavigationViewItemBackgroundPressed"),
            ("stroke", "ControlStrokeColorDefaultBrush"),
            ("service", "MessageServiceBackgroundBrush"),
            ("card", "SettingsItemBackground"),
            ("cardOver", "SettingsItemBackgroundPointerOver"),
            ("cardPressed", "SettingsItemBackgroundPressed"),
            ("cardLine", "SettingsItemBorderBrush"),
            ("cardLineOver", "SettingsItemBorderBrushPointerOver"),
            ("cardLinePressed", "ControlStrokeColorDefaultBrush"),
            ("accent", "CheckBoxCheckBackgroundFillChecked"),
            ("accentOver", "AccentButtonBackgroundPointerOver"),
            ("accentPressed", "AccentButtonBackgroundPressed"),
            ("accentLine", "AccentButtonBorderBrush"),
            ("accentLineOver", "AccentButtonBorderBrushPointerOver"),
            ("accentLinePressed", "AccentButtonBorderBrushPressed"),
            ("shimmer", "MenuFlyoutItemBackgroundPointerOver"),
            ("header", "PageSubHeaderBackgroundBrush2"),
            ("headerLine", "NavigationViewContentGridBorderBrush"),
            ("textSecondary", "TextFillColorSecondaryBrush"),
            ("unread", "ChatUnreadBadgeBrush"),
            ("unreadText", "ChatUnreadLabelBrush"),
            ("toast", "AcrylicToastFillColorBaseBrush"),
            ("toastLine", "SurfaceStrokeColorDefaultBrush"),
            ("tooltip", "ToolTipBackgroundBrush"),
            ("tooltipLine", "SurfaceStrokeColorFlyoutBrush"),
            ("dialog", "ContentDialogBackground"),
            ("solid", "SolidBackgroundFillColorBaseBrush"),
            // What the engine puts under a row while it is dragged. In dark, "solid" is too close to the page's own color.
            ("background", "SolidBackgroundFillColorTertiaryBrush"),
            ("placeholder", "TextControlPlaceholderForeground"),
            ("badge", "ControlAltFillColorTertiaryBrush"),
            ("fieldLine", "TextControlBorderBrush"),
            ("fieldLineFocused", "TextControlBorderBrushFocused"),
            ("buttonDisabled", "ButtonBackgroundDisabled"),
            ("buttonTextDisabled", "ButtonForegroundDisabled"),
            ("lineOver", "SystemControlHighlightBaseMediumLowBrush"),
            // The engine's defaults: a titled Button's text, links, Divider and border, a text field's background.
            ("accentText", "AccentButtonForeground"),
            ("accentDisabled", "AccentButtonBackgroundDisabled"),
            ("accentTextDisabled", "AccentButtonForegroundDisabled"),
            ("link", "SystemControlHyperlinkTextBrush"),
            ("separator", "DividerStrokeColorDefaultBrush"),
            ("surface", "TextControlBackground"),
            ("surfaceOver", "TextControlBackgroundPointerOver"),
            ("surfaceFocused", "TextControlBackgroundFocused")
        };

        private void UpdateTheme()
        {
            var theme = _theme ?? Theme.Current;
            var family = GetTextFont();

            _root.Background = theme.TryGetBrush("SettingsPageBackground", ActualTheme, out Brush background) ? background : null;

            _presenter.Theme(ActualTheme == ElementTheme.Dark, GetColors(theme),
            [
                new("body", family, 14),
                new("subtitle", family, 14, 600),
                new("caption", family, 12),
                new("title", family, 24, 600),
                new("balance", $"Nunito, {family}", 28, 600),
                new("toast", "Segoe UI Variable, Segoe UI", 14),
                new("toastCaption", "Segoe UI Variable, Segoe UI", 12),
                new("icon", "Telegram", 25),
                new("iconSmall", "Telegram", 16)
            ], LocaleService.Current.FlowDirection == FlowDirection.RightToLeft);
        }

        private LoomThemeColor[] GetColors(Theme theme)
        {
            var colors = new List<LoomThemeColor>(_colors.Length);

            foreach (var (name, key) in _colors)
            {
                if (!theme.TryGetBrush(key, ActualTheme, out Brush brush))
                {
                    continue;
                }

                // LoomThemeColor.From only knows the system's acrylic, which on UWP is not the one the app uses.
                if (brush is Microsoft.UI.Xaml.Media.AcrylicBrush acrylic)
                {
                    var material = PowerSavingPolicy.AreMaterialsEnabled && !acrylic.AlwaysUseFallback
                        ? new LoomMaterial(ToArgb(acrylic.TintColor), acrylic.TintOpacity, acrylic.TintLuminosityOpacity)
                        : null;

                    colors.Add(new LoomThemeColor(name, ToArgb(acrylic.FallbackColor), material: material));
                }
                else if (brush is SolidGaussianBrush gaussian)
                {
                    var material = PowerSavingPolicy.AreMaterialsEnabled
                        ? LoomMaterial.Blur(ToArgb(gaussian.TintColor), SolidGaussianBrush.Saturation)
                        : null;

                    colors.Add(new LoomThemeColor(name, ToArgb(gaussian.FallbackColor), material: material));
                }
                else if (brush is XamlCompositionBrushBase composition)
                {
                    colors.Add((name, ToArgb(composition.FallbackColor)));
                }
                else
                {
                    colors.Add(LoomThemeColor.From(name, brush));
                }
            }

            return colors.ToArray();
        }

        private static uint ToArgb(Color color)
        {
            return ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        }

        // XAML names a font in a file by its path, and the page by its name alone. Without a font of
        // the user's own XAML leaves the letters to the system, and the page has to say which.
        private static string GetTextFont()
        {
            var families = Theme.XamlAutoFontFamily
                .Split(", ", StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Substring(x.IndexOf('#') + 1));

            return string.Join(", ", families.Append("Segoe UI"));
        }
    }
}
