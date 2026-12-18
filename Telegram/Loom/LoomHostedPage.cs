//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Linq;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Windows.UI.Composition;
using Windows.UI.Xaml;

namespace Telegram.Views
{
    // A page whose content is a Loom page: the presenter, the app's colors and fonts for it, and its
    // scroll position kept across navigation. A page only says which Loom page it shows.
    //
    // A page that derives from this one still needs XAML of its own, even if empty: pages are made
    // through XAML's type information, which has no activator for a class without it.
    public abstract partial class LoomHostedPage : HostedPage, IActivablePage
    {
        private static string _emojiFont;

        private readonly LoomPresenter _presenter = new();
        private readonly LoomPageRoot _root = new();
        private Theme _theme;
        private double _position;

        protected LoomHostedPage()
        {
            _root.Children.Add(_presenter.Element);
            Content = _root;

            ActualThemeChanged += OnActualThemeChanged;
        }

        protected abstract LoomView CreateView();

        private StickyHeader _header;

        // The back button and an action over a page that draws its own collapsing title, with
        // ShowHeader off. They follow the header's Progress, which the page sets through Collapse:
        // the header itself is never in the tree, since the title is the page's.
        protected void UseStickyChrome(object action = null)
        {
            _header = new StickyHeader();
            _root.Children.Add(new StickyHeaderChrome
            {
                Header = _header,
                Content = action
            });
        }

        // From 0 at rest to 1 collapsed, as StickyHeader's Progress.
        protected void Collapse(double progress)
        {
            _header?.Properties.InsertScalar("Progress", (float)progress);
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            LoomPages.Folder = AppPaths.InstalledPath;
            LoomView.Localize = Localize;
            LoomView.Icon = Icons.Named;
            UseFonts();

            if (_theme == null)
            {
                _theme = Theme.Current;
                _theme.Updated += OnThemeUpdated;
            }

            UpdateTheme();
            _presenter.Open(CreateView());

            if (_position > 0)
            {
                _presenter.ScrollTo(_position);
                _position = 0;
            }
        }

        public void Activate(INavigationService navigationService)
        {
        }

        // Not in OnNavigatedFrom, which comes before the exit animation: the page would play it empty.
        public void Deactivate(bool navigating)
        {
            if (IsLeaving && _theme != null)
            {
                _theme.Updated -= OnThemeUpdated;
                _theme = null;

                _presenter.Close();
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

        public override HostedPagePositionBase GetPosition()
        {
            var position = _presenter.ScrollPosition;
            return position > 0 ? new HostedPageScrollViewerPosition(position) : null;
        }

        // Comes before OnNavigatedTo, which opens the page.
        public override void SetPosition(HostedPagePositionBase position)
        {
            if (position is HostedPageScrollViewerPosition scrollViewerPosition)
            {
                _position = scrollViewerPosition.ScrollPosition;
            }
        }

        private static string Localize(string key, long? count)
        {
            return count is long number
                ? Locale.Declension(key, number)
                : LocaleService.Current.GetString(key);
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
                LoomPages.UseFonts(emojiFont, "Assets/Fonts/Telegram.ttf");
            }
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            UpdateTheme();
        }

        private void OnThemeUpdated(object sender, EventArgs e)
        {
            UpdateTheme();
        }

        private void UpdateTheme()
        {
            var family = GetTextFont();

            _presenter.Theme(ActualTheme == ElementTheme.Dark, _root.GetColors(),
            [
                new("body", family, 14),
                new("subtitle", family, 14, 600),
                new("caption", family, 12),
                new("title", family, 24, 600),
                new("icon", "Telegram", 25),
                new("iconSmall", "Telegram", 16)
            ]);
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
