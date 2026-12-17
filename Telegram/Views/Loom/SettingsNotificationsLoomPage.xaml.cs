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
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.ViewModels.Settings;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views
{
    public sealed partial class SettingsNotificationsLoomPage : HostedPage, IActivablePage
    {
        private static string _emojiFont;

        private readonly LoomPresenter _presenter = new();
        private Theme _theme;
        private double _position;

        public SettingsNotificationsViewModel ViewModel => DataContext as SettingsNotificationsViewModel;

        public SettingsNotificationsLoomPage()
        {
            InitializeComponent();
            LayoutRoot.Children.Add(_presenter.Element);
            Transition = PageTransition.Entrance;
            Title = Strings.NotificationsAndSounds;
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            LoomPages.Folder = AppPaths.InstalledPath;
            LoomView.Localize = Localize;
            UseFonts();

            if (_theme == null)
            {
                _theme = Theme.Current;
                _theme.Updated += OnThemeUpdated;
            }

            UpdateTheme();
            _presenter.Open(new SettingsNotificationsLoom(ViewModel));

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
            var colors = new LoomThemeColor[ThemeBrushes.Children.Count];

            for (int i = 0; i < colors.Length; i++)
            {
                var element = (Border)ThemeBrushes.Children[i];
                colors[i] = LoomThemeColor.From((string)element.Tag, element.Background);
            }

            var family = GetTextFont();

            _presenter.Theme(ActualTheme == ElementTheme.Dark, colors,
            [
                new("body", family, 14),
                new("subtitle", family, 14, 600),
                new("caption", family, 12),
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
