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
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Chats;
using Telegram.Controls.Media;
using Telegram.Controls.Messages;
using Telegram.Native;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Services.Updates;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Drawers;
using Telegram.ViewModels.Settings;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsAppearancePage : LoomHostedPage
    {
        public SettingsAppearancePage()
        {
            Title = Strings.Appearance;
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsAppearanceView>();
    }

    [LoomPage("SettingsAppearancePage.loom")]
    public sealed partial class SettingsAppearanceView : LoomPageBase, IHandle
    {
        // The wallpaper of the preview, among those of the themes.
        private const long PreviewWallpaper = -1;

        private const int ReactionSize = 32;
        private const int CustomReactionSize = 20;

        private static readonly int[] _scalings = { 0, 100, 125, 150, 175, 200, 225, 250 };
        private static readonly DistanceUnits[] _distanceUnits = { DistanceUnits.Automatic, DistanceUnits.Kilometers, DistanceUnits.Miles };

        private readonly SettingsAppearanceViewModel _themes;
        private readonly List<string> _fontFamilies;

        private readonly Dictionary<long, Sticker> _stickers = new();
        private readonly Dictionary<string, int> _themeStickers = new();
        private readonly HashSet<string> _requested = new();
        private readonly HashSet<Background> _searched = new();

        // Kept because neither is there to unsubscribe from once the window has closed or the host has left.
        private WindowContext? _window;
        private LoomHostedPage? _host;

        // Shown in the preview at once, before the account has its wallpaper.
        private ChatThemeViewModel? _chosen;

        private ReactionType? _defaultReaction;
        private int _scaling;

        public SettingsAppearanceView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IThemeService themeService)
            : base(clientService, settingsService, aggregator)
        {
            _themes = new SettingsAppearanceViewModel(clientService, settingsService, aggregator, themeService);

            _fontFamilies = Direct2D.Current.GetSystemFontFamilies(new[] { LocaleService.Current.Id, NativeUtils.GetCurrentCulture() })
                .OrderBy(x => x)
                .Prepend(string.Empty)
                .ToList();

            FontFamilyTitles = _fontFamilies.Select(x => x.Length > 0 ? x : Strings.Default).ToList();
            ScalingTitles = _scalings.Select(x => x > 0 ? x + "%" : Strings.Default).ToList();

            _scaling = AppSettings.Appearance.UseDefaultScaling ? 0 : AppSettings.Appearance.Scaling;

            var user = clientService.TryGetUser(clientService.Options.MyId, out User self) ? self : null;

            Look = LoomChatLook.Of(null, null);
            Sender = user != null ? LoomChatName.Of(clientService, user) : LoomChatName.Of(clientService, 0, 0);
            Incoming = LoomChatMessage.Of(Strings.FontSizePreviewLine1, DateTime.Now.AddSeconds(-25), false);
            Outgoing = LoomChatMessage.Of(Strings.FontSizePreviewLine2, DateTime.Now, true);
            ReplyTitle = user?.FullName() ?? string.Empty;

            NameColors = user != null ? LoomColors.OfName(clientService, user.AccentColorId) : Array.Empty<string>();
            ProfileColors = user != null ? LoomColors.OfProfile(clientService, user.ProfileAccentColorId) : Array.Empty<string>();
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateDefaultReactionType>(this, Handle)
                .Subscribe<UpdateDefaultBackground>(Handle);
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _themes.NavigationService = NavigationService;

            _window = Window;
            _host = Host as LoomHostedPage;

            // The page shows what the app wears, so the theme of the chat opened last goes away.
            if (_window != null && _host != null && _window.UpdateChatTheme(_host.ActualTheme, null, null, null, null))
            {
                Aggregator.Publish(new UpdateDefaultBackground(false, ClientService.GetDefaultBackground(false)));
                Aggregator.Publish(new UpdateDefaultBackground(true, ClientService.GetDefaultBackground(true)));
            }

            if (_window != null)
            {
                _window.ChatThemeChanged += OnChatThemeChanged;
            }

            if (_host != null)
            {
                _host.ActualThemeChanged += OnActualThemeChanged;
            }

            ReadLook();
            LoadReaction();

            await _themes.NavigatedToAsync(null, NavigationMode.New, new NavigationState());

            if (_host != null)
            {
                ShowThemes();
            }
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            if (_window != null)
            {
                _window.ChatThemeChanged -= OnChatThemeChanged;
                _window = null;
            }

            if (_host != null)
            {
                _host.ActualThemeChanged -= OnActualThemeChanged;
                _host = null;
            }
        }

        // A layout cycle set off by one of these settings leaves nothing else to tell which.
        private void Changed([CallerMemberName] string? propertyName = null)
        {
            Logger.Info(propertyName);
            RaisePropertyChanged(propertyName);
        }

        #region Preview

        private LoomChatLook Look { get; set; }

        private LoomChatName Sender { get; }

        private LoomChatMessage Incoming { get; }

        private LoomChatMessage Outgoing { get; }

        private string ReplyTitle { get; }

        private bool IsDark => _host != null ? _host.ActualTheme == ElementTheme.Dark : NightModeService.Current.IsDarkTheme();

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            _chosen = null;
            _themes.UpdateActualTheme();

            ShowThemes();
            RefreshGivenWallpaper(PreviewWallpaper);

            RaisePropertyChanged(nameof(ForceNightMode));
            RaisePropertyChanged(nameof(AutoNight));
        }

        // Comes with a new accent too, and after a switch between day and night.
        private void OnChatThemeChanged(object? sender, EventArgs e)
        {
            ReadLook();
        }

        private void ReadLook()
        {
            Look = LoomChatLook.Of(_window);
            RaisePropertyChanged(nameof(Look));

            if (Reaction != null)
            {
                Reaction = CreateReaction(Reaction.Media, Reaction.Size, Reaction.Name);
                RaisePropertyChanged(nameof(Reaction));
            }
        }

        private void Handle(UpdateDefaultBackground update)
        {
            BeginOnUIThread(OnDefaultBackgroundChanged);
        }

        private void OnDefaultBackgroundChanged()
        {
            _chosen = null;
            RefreshGivenWallpaper(PreviewWallpaper);
        }

        #endregion

        #region Themes

        private sealed record ChatThemeLook(int Id, string Name, bool Plain, string Accent, string Incoming, IReadOnlyList<string> Outgoing, IReadOnlyList<double> Start, IReadOnlyList<double> End, int Sticker, int Plays);

        private IReadOnlyList<ChatThemeLook> ChatThemes { get; set; } = Array.Empty<ChatThemeLook>();

        private int SelectedTheme { get; set; } = -1;

        private void ShowThemes()
        {
            var cards = new ChatThemeLook[_themes.ChatThemes.Count];

            for (int i = 0; i < cards.Length; i++)
            {
                cards[i] = CreateCard(i, _themes.ChatThemes[i]);
            }

            ChatThemes = cards;
            RaisePropertyChanged(nameof(ChatThemes));

            for (int i = 0; i < cards.Length; i++)
            {
                RefreshGivenWallpaper(i);
                LoadSticker(_themes.ChatThemes[i]);
            }

            ShowSelected();
        }

        private void ShowSelected()
        {
            SelectedTheme = _themes.SelectedChatTheme != null ? _themes.ChatThemes.IndexOf(_themes.SelectedChatTheme) : -1;
            RaisePropertyChanged(nameof(SelectedTheme));

            ScrollToSelected();
        }

        // The themes are often there before the page opens, and nothing sent until then reaches it.
        protected override void OnOpened()
        {
            ScrollToSelected();
        }

        private unsafe void ScrollToSelected()
        {
            if (SelectedTheme >= 0)
            {
                Send("showTheme"u8, null, 0);
            }
        }

        // In the colors of the theme in force: one of a card's two can be missing.
        private ChatThemeLook CreateCard(int id, ChatThemeViewModel theme)
        {
            var dark = IsDark;
            var settings = dark ? theme.DarkSettings : theme.LightSettings;
            var name = theme.ToName();

            var sticker = _themeStickers.TryGetValue(name, out int file) ? file : 0;
            var plays = id < ChatThemes.Count ? ChatThemes[id].Plays : 0;

            if (settings == null)
            {
                var accent = dark ? Theme.AccentDark.Default : Theme.AccentLight.Default;
                return new ChatThemeLook(id, name, true, LoomColors.ToHex(accent), string.Empty, Array.Empty<string>(), Array.Empty<double>(), Array.Empty<double>(), sticker, plays);
            }

            var info = ThemeAccentInfo.FromSettings(dark ? TelegramTheme.Dark : TelegramTheme.Light, settings);
            var preview = new LoomThemePreview(name, name, false, id, info, settings);

            return new ChatThemeLook(id, name, false, LoomColors.ToHex(settings.AccentColor.ToColor()), preview.Incoming, preview.Outgoing, preview.Start, preview.End, sticker, plays);
        }

        private async void LoadSticker(ChatThemeViewModel theme)
        {
            if (theme.Type is not ChatThemeEmoji emoji || !_requested.Add(emoji.Name))
            {
                return;
            }

            var response = await ClientService.SendAsync(new GetAnimatedEmoji(emoji.Name));
            if (response is AnimatedEmoji { Sticker: Sticker sticker })
            {
                _stickers[sticker.StickerValue.Id] = sticker;
                _themeStickers[emoji.Name] = sticker.StickerValue.Id;

                // Kept for when the page is back, and not shown on one that was left.
                if (_host != null)
                {
                    Replace(emoji.Name, card => card with { Sticker = sticker.StickerValue.Id });
                }
            }
        }

        private void Replace(string name, Func<ChatThemeLook, ChatThemeLook> change)
        {
            ChatThemes = ChatThemes.Select(x => x.Name == name ? change(x) : x).ToArray();
            RaisePropertyChanged(nameof(ChatThemes));
        }

        protected override Sticker? GetSticker(long fileId)
        {
            return _stickers.TryGetValue(fileId, out var sticker) ? sticker : null;
        }

        protected override LoomWallpaper GetGivenWallpaper(long key, bool dark)
        {
            if (key == PreviewWallpaper)
            {
                var chosen = dark ? _chosen?.DarkSettings?.Background : _chosen?.LightSettings?.Background;
                return new LoomWallpaper(chosen ?? ClientService.GetDefaultBackground(dark) ?? ChatBackgroundControl.GetFallbackBackground(dark));
            }

            if (key < 0 || key >= _themes.ChatThemes.Count)
            {
                return default;
            }

            var theme = _themes.ChatThemes[(int)key];
            var background = (dark ? theme.DarkSettings : theme.LightSettings)?.Background;

            if (background?.Type is BackgroundTypePattern or BackgroundTypeWallpaper && background.Document == null)
            {
                LoadBackground(theme, background);
                return default;
            }

            return background != null ? new LoomWallpaper(background, IsThumbnail: true) : default;
        }

        // A stored wallpaper or pattern is only a link, and resolving it while the themes load can fail.
        private async void LoadBackground(ChatThemeViewModel theme, Background background)
        {
            if (!_searched.Add(background))
            {
                return;
            }

            var response = await ClientService.SendAsync(new SearchBackground(background.Name));
            if (response is Background { Document: Document document })
            {
                background.Document = document;
                RefreshGivenWallpaper(_themes.ChatThemes.IndexOf(theme));
            }
        }

        private void ShowSelection()
        {
            if (_host != null)
            {
                ShowSelected();
            }
        }

        private void SetTheme(int id)
        {
            if (id < 0 || id >= _themes.ChatThemes.Count)
            {
                return;
            }

            var theme = _themes.ChatThemes[id];
            var previous = _themes.SelectedChatTheme;

            _themes.SelectedChatTheme = theme;

            if (_themes.SelectedChatTheme == previous)
            {
                return;
            }

            _chosen = theme;
            RefreshGivenWallpaper(PreviewWallpaper);

            Replace(theme.ToName(), card => card with { Plays = card.Plays + 1 });
            AfterNextFrame(ShowSelection);
        }

        private void Menu(int id, double x, double y)
        {
            if (id < 0 || id >= _themes.ChatThemes.Count)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(_themes.CreateTheme, _themes.ChatThemes[id], Strings.CreateNewThemeMenu, Icons.Color);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private void OpenThemes()
        {
            NavigationService.Navigate(typeof(SettingsThemesPage));
        }

        private void OpenWallpaper()
        {
            NavigationService.Navigate(typeof(SettingsBackgroundsPage));
        }

        private IReadOnlyList<string> NameColors { get; }

        private IReadOnlyList<string> ProfileColors { get; }

        private void ChangeProfileColor()
        {
            NavigationService.Navigate(typeof(SettingsProfileColorPage));
        }

        #endregion

        #region Night mode

        private string AutoNight => AppSettings.Appearance.NightMode switch
        {
            NightMode.Scheduled => Strings.AutoNightScheduled,
            NightMode.Automatic => Strings.AutoNightAutomatic,
            NightMode.System => Strings.AutoNightSystemDefault,
            _ => Strings.AutoNightDisabled
        };

        private bool ForceNightMode
        {
            get => AppSettings.Appearance.ForceNightMode || NightModeService.Current.IsDarkTheme();
            set
            {
                // TODO: this should be probably unified with the code in RootWindow and might need some changes.
                if (AppSettings.Appearance.NightMode != NightMode.Disabled)
                {
                    AppSettings.Appearance.NightMode = NightMode.Disabled;
                    NightModeService.Current.UpdateTimer();

                    ShowToast(Strings.AutoNightModeOff, ToastPopupIcon.AutoNightOff);
                }

                AppSettings.Appearance.ForceNightMode = value;
                AppSettings.Appearance.RequestedTheme = value
                    ? TelegramTheme.Dark
                    : TelegramTheme.Light;

                AfterNextFrame(() => NightModeService.Current.Update());

                Changed();
                RaisePropertyChanged(nameof(AutoNight));
            }
        }

        private void OpenNightMode()
        {
            NavigationService.Navigate(typeof(SettingsNightModePage));
        }

        #endregion

        #region Scale, bubbles and text

        private IReadOnlyList<string> ScalingTitles { get; }

        private int Scaling
        {
            get => Array.IndexOf(_scalings, _scaling);
            set
            {
                if (value >= 0 && value < _scalings.Length && _scaling != _scalings[value])
                {
                    _scaling = _scalings[value];

                    if (_scaling == 0)
                    {
                        NativeUtils.ResetScaleForCurrentView();
                        AppSettings.Appearance.UseDefaultScaling = true;
                    }
                    else
                    {
                        NativeUtils.OverrideScaleForCurrentView(AppSettings.Appearance.Scaling = _scaling);
                        AppSettings.Appearance.UseDefaultScaling = false;
                    }

                    Changed();
                }
            }
        }

        private double BubbleRadius
        {
            get => AppSettings.Appearance.BubbleRadius;
            set
            {
                var radius = (int)Math.Round(value);
                if (radius != AppSettings.Appearance.BubbleRadius)
                {
                    AppSettings.Appearance.BubbleRadius = radius;
                    Changed();
                }
            }
        }

        // From 12 to 18, as steps from 0, and 14 for any other size.
        private double FontSize
        {
            get => AppSettings.Appearance.MessageFontSize is >= 12 and <= 18 and var size ? size - 12 : 2;
            set
            {
                var size = 12 + (int)Math.Round(value);
                if (size is >= 12 and <= 18 && size != AppSettings.Appearance.MessageFontSize)
                {
                    AppSettings.Appearance.MessageFontSize = size;
                    Changed();
                }
            }
        }

        private IReadOnlyList<string> FontFamilyTitles { get; }

        private int FontFamily
        {
            get => _fontFamilies.IndexOf(AppSettings.Appearance.FontFamily);
            set
            {
                if (value >= 0 && value < _fontFamilies.Count && AppSettings.Appearance.FontFamily != _fontFamilies[value])
                {
                    AppSettings.Appearance.FontFamily = _fontFamilies[value];
                    NightModeService.Current.Update(true, updateEmojiSet: true);

                    Changed();
                }
            }
        }

        #endregion

        private void OpenStickers()
        {
            NavigationService.Navigate(typeof(SettingsStickersPage));
        }

        #region Quick actions

        private bool SwipeToShare
        {
            get => AppSettings.SwipeToShare;
            set
            {
                AppSettings.SwipeToShare = value;
                Changed();
            }
        }

        private bool SwipeToReply
        {
            get => AppSettings.SwipeToReply;
            set
            {
                AppSettings.SwipeToReply = value;
                Changed();
            }
        }

        private bool SwipeToGoBack
        {
            get => AppSettings.SwipeToGoBack;
            set
            {
                AppSettings.SwipeToGoBack = value;
                Changed();
            }
        }

        private bool DoubleClickToReply => AppSettings.Appearance.IsQuickReplySelected;

        private void SetDoubleClick(bool reply)
        {
            if (AppSettings.Appearance.IsQuickReplySelected != reply)
            {
                AppSettings.Appearance.IsQuickReplySelected = reply;
                Changed(nameof(DoubleClickToReply));
            }
        }

        private sealed record ReactionLook(string Media, double Size, string Name, string Background, string Foreground);

        private ReactionLook? Reaction { get; set; }

        private void Handle(UpdateDefaultReactionType update)
        {
            BeginOnUIThread(LoadReaction);
        }

        private async void LoadReaction()
        {
            // Posted by an update, which can come after the page was left.
            if (_host == null)
            {
                return;
            }

            var reaction = ClientService.DefaultReaction;
            _defaultReaction = reaction;

            if (reaction is ReactionTypeCustomEmoji customEmoji)
            {
                SetReaction($"emoji:{customEmoji.CustomEmojiId}:3", CustomReactionSize, Strings.AccDescrCustomEmoji2);
            }
            else if (reaction is ReactionTypeEmoji emoji)
            {
                var response = await ClientService.SendAsync(new GetEmojiReaction(emoji.Emoji));
                if (_host == null || _defaultReaction != reaction)
                {
                    return;
                }

                // Without its animation the button is still there to choose another with.
                var sticker = (response as EmojiReaction)?.CenterAnimation;
                if (sticker != null)
                {
                    _stickers[sticker.StickerValue.Id] = sticker;
                }

                SetReaction($"sticker:{sticker?.StickerValue.Id ?? 0}:1", ReactionSize, emoji.Emoji);
            }
        }

        private void SetReaction(string media, double size, string name)
        {
            Reaction = CreateReaction(media, size, Locale.Declension(Strings.R.AccDescrNumberOfPeopleReactions, 1, name));
            RaisePropertyChanged(nameof(Reaction));
        }

        private static ReactionLook CreateReaction(string media, double size, string name)
        {
            return new ReactionLook(media, size, name, BrushOf("MessageReactionBackgroundBrush"), BrushOf("MessageReactionForegroundBrush"));
        }

        private static string BrushOf(string key)
        {
            var brushes = Theme.Current.Incoming;
            return LoomColors.Pair(brushes.Light[key].Color, brushes.Dark[key].Color);
        }

        private void ChooseReaction()
        {
            var empty = Array.Empty<AvailableReaction>();
            var reactions = ClientService.ActiveReactions
                .Select(x => new AvailableReaction(new ReactionTypeEmoji(x), false))
                .ToVector();

            var viewModel = EmojiDrawerViewModel.Create(Session, EmojiDrawerMode.Reactions);
            _ = viewModel.UpdateReactions(new AvailableReactions(reactions, empty, empty, true, false, null));

            var flyout = ShowEmojiAt(EmojiDrawerMode.Reactions, "reaction"u8, EmojiFlyoutAlignment.TopRight, viewModel);
            if (flyout != null)
            {
                flyout.EmojiSelected += OnReactionSelected;
            }
        }

        private void OnReactionSelected(object? sender, EmojiSelectedEventArgs e)
        {
            SetDoubleClick(false);
        }

        #endregion

        #region Other settings

        private bool UseNavigationBar
        {
            get => !AppSettings.Appearance.DisableNavigationBar;
            set
            {
                if (AppSettings.Appearance.DisableNavigationBar == value)
                {
                    AppSettings.Appearance.DisableNavigationBar = !value;
                    Changed();

                    Aggregator.Publish(new UpdateNavigationBar());
                }
            }
        }

        private bool FullScreenGallery
        {
            get => AppSettings.FullScreenGallery;
            set
            {
                AppSettings.FullScreenGallery = value;
                Changed();
            }
        }

        private bool UseSystemSpellChecker
        {
            get => AppSettings.UseSystemSpellChecker;
            set
            {
                AppSettings.UseSystemSpellChecker = value;
                Changed();
            }
        }

        private bool IsReplaceEmojiEnabled
        {
            get => AppSettings.IsReplaceEmojiEnabled;
            set
            {
                AppSettings.IsReplaceEmojiEnabled = value;
                Changed();
            }
        }

        private bool IsAdaptiveWideEnabled
        {
            get => AppSettings.IsAdaptiveWideEnabled;
            set
            {
                AppSettings.IsAdaptiveWideEnabled = value;
                Changed();
            }
        }

        private bool IsDockedLayoutEnabled
        {
            get => AppSettings.IsDockedLayoutEnabled;
            set
            {
                AppSettings.IsDockedLayoutEnabled = value;
                Changed();
            }
        }

        private bool ShowWindowTitleDetails
        {
            get => AppSettings.ShowWindowTitleDetails;
            set
            {
                if (AppSettings.ShowWindowTitleDetails != value)
                {
                    AppSettings.ShowWindowTitleDetails = value;
                    Changed();

                    // Every account's windows show it, and each listens on its own session.
                    foreach (var session in LifetimeService.Current.Items)
                    {
                        session.Aggregator.Publish(new UpdateWindowTitleDetails());
                    }
                }
            }
        }

        private int SendBy
        {
            get => AppSettings.IsSendByEnterEnabled ? 0 : 1;
            set
            {
                if (value is 0 or 1 && value != SendBy)
                {
                    AppSettings.IsSendByEnterEnabled = value == 0;
                    Changed();
                }
            }
        }

        private int DistanceUnit
        {
            get => Array.IndexOf(_distanceUnits, AppSettings.DistanceUnits);
            set
            {
                if (value >= 0 && value < _distanceUnits.Length && value != DistanceUnit)
                {
                    AppSettings.DistanceUnits = _distanceUnits[value];
                    Changed();
                }
            }
        }

        #endregion
    }
}
