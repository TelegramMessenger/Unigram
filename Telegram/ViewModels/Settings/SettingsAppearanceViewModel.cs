//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.Storage;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Settings
{
    // The strip of chat themes, for the appearance page and the landing page.
    public partial class SettingsAppearanceViewModel : ViewModelBase
    {
        private readonly IThemeService _themeService;

        public SettingsAppearanceViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IThemeService themeService)
            : base(clientService, settingsService, aggregator)
        {
            _themeService = themeService;

            ChatThemes = new RangeObservableCollection<ChatThemeViewModel>();
        }

        public RangeObservableCollection<ChatThemeViewModel> ChatThemes { get; }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            ChatThemes.SwitchTo(await GetAppThemes());

            _selectedChatTheme = GetSelectedTheme();
            RaisePropertyChanged(nameof(SelectedChatTheme));
        }

        private ChatThemeViewModel _defaultTheme;
        private ChatThemeViewModel _customTheme;

        // Each base keeps its own 🎨 pointer, so a light/dark flip can add the card or take it away.
        private void ApplyCustomTheme(IList<ChatThemeViewModel> themes)
        {
            var target = NightModeService.Current.IsLightTheme()
                ? _customTheme.LightSettings
                : _customTheme.DarkSettings;

            if (target != null)
            {
                if (themes.Contains(_customTheme))
                {
                    return;
                }

                themes.Add(_customTheme);
            }
            else
            {
                themes.Remove(_customTheme);
            }
        }

        public void UpdateActualTheme()
        {
            if (ChatThemes.Empty())
            {
                return;
            }

            ApplyCustomTheme(ChatThemes);

            _selectedChatTheme = GetSelectedTheme();
            RaisePropertyChanged(nameof(SelectedChatTheme));
        }

        private ChatThemeViewModel GetSelectedTheme()
        {
            var requested = NightModeService.Current.IsDarkTheme() ? TelegramTheme.Dark : TelegramTheme.Light;
            var worn = AppSettings.Appearance.GetWorn(requested);

            // A variant or a theme file is what the 🎨 card points at: wearing one moves it there.
            if (worn.Kind != ThemeKind.Preset)
            {
                return ChatThemes.Contains(_customTheme) ? _customTheme : _defaultTheme;
            }

            return ChatThemes.FirstOrDefault(x => x.AreTheSame(worn.Id)) ?? _defaultTheme;
        }

        private async Task<List<ChatThemeViewModel>> GetAppThemes()
        {
            var defaultLight = await LoadPresetAsync(TelegramTheme.Light, ThemeData.DefaultThemeId, AppearanceSettings.GetHouse(TelegramTheme.Light));
            var defaultDark = await LoadPresetAsync(TelegramTheme.Dark, ThemeData.DefaultThemeId, AppearanceSettings.GetHouse(TelegramTheme.Dark));

            _defaultTheme = new ChatThemeViewModel(ClientService, ThemeData.DefaultThemeId, defaultLight, defaultDark, false);

            var customLight = await LoadRecentAsync(TelegramTheme.Light);
            var customDark = await LoadRecentAsync(TelegramTheme.Dark);

            _customTheme = new ChatThemeViewModel(ClientService, ThemeData.CustomThemeId, customLight, customDark, false);

            var themes = new List<ChatThemeViewModel>
            {
                _defaultTheme
            };

            foreach (var theme in ClientService.ChatThemes)
            {
                var lightSettings = await LoadPresetAsync(TelegramTheme.Light, theme.Name, theme.LightSettings);
                var darkSettings = await LoadPresetAsync(TelegramTheme.Dark, theme.Name, theme.DarkSettings);

                themes.Add(new ChatThemeViewModel(ClientService, theme.Name, lightSettings, darkSettings, false));
            }

            ApplyCustomTheme(themes);

            return themes;
        }

        /// <summary>
        /// A preset as <see cref="AppearanceSettings.WearPreset"/> would wear it: these colours, with
        /// the background it remembers, or the one it comes with if it was never worn.
        /// </summary>
        private async Task<ThemeSettings> LoadPresetAsync(TelegramTheme requested, string emoji, ThemeSettings colors)
        {
            if (colors == null)
            {
                return null;
            }

            var source = AppSettings.Appearance.TryGetBackground(requested, ThemeIdentity.Preset(emoji), out Background background)
                ? ThemeSettingsStore.WithBackground(colors, background)
                : null;

            return await ThemeData.LoadThemeSettings(ClientService, colors.BaseTheme, emoji, source, colors);
        }

        /// <summary>
        /// What the 🎨 card shows for one base: the variant it points at, or a theme file through the
        /// settings of its header - the cell can only colorize.
        /// </summary>
        private async Task<ThemeSettings> LoadRecentAsync(TelegramTheme requested)
        {
            if (!AppSettings.Appearance.TryGetRecent(requested, out ThemeIdentity identity))
            {
                return null;
            }

            ThemeSettings settings;

            if (identity.Kind == ThemeKind.Variant)
            {
                settings = AppSettings.Appearance.Variants.Get(identity.Type, identity.Id);

                if (settings == null)
                {
                    return null;
                }
            }
            else
            {
                ThemeCustomInfo info;

                try
                {
                    var file = await FileItem.GetFileFromPathAsync(AppearanceSettings.GetThemeFilePath(identity.Id));
                    info = await ThemeCustomInfo.FromFileAsync(ClientService, file);
                }
                catch
                {
                    // Deleted behind our back: no card is the honest answer.
                    return null;
                }

                if (info == null)
                {
                    return null;
                }

                AppSettings.Appearance.TryGetBackground(requested, identity, out Background background);

                if (info.Settings != null)
                {
                    settings = ThemeSettingsStore.WithBackground(info.Settings, background);
                }
                else
                {
                    // A v1 file has no settings to colorize from, so its accent over the base's
                    // built-in is the closest the cell can draw.
                    var accent = info.AccentColor.ToValue();
                    settings = new ThemeSettings
                    {
                        BaseTheme = AppearanceSettings.GetHouse(requested).BaseTheme,
                        AccentColor = accent,
                        OutgoingMessageAccentColor = accent,
                        Background = background
                    };
                }
            }

            return await ThemeData.LoadThemeSettings(ClientService, settings.BaseTheme, ThemeData.CustomThemeId, settings, null);
        }

        private ChatThemeViewModel _selectedChatTheme;
        public ChatThemeViewModel SelectedChatTheme
        {
            get => _selectedChatTheme;
            set => SetChatTheme(value);
        }

        private void SetChatTheme(ChatThemeViewModel chatTheme)
        {
            if (chatTheme == null || chatTheme.AreTheSame(_selectedChatTheme?.Type))
            {
                return;
            }

            var dark = NightModeService.Current.IsDarkTheme();
            var requested = dark ? TelegramTheme.Dark : TelegramTheme.Light;

            if (chatTheme == _customTheme)
            {
                if (!AppSettings.Appearance.WearRecent(requested))
                {
                    return;
                }
            }
            else if (!AppSettings.Appearance.WearPreset(requested, (chatTheme.Type as ChatThemeEmoji)?.Name, dark ? chatTheme.DarkSettings : chatTheme.LightSettings))
            {
                return;
            }

            // After the theme is worn: a theme with no background yet adopts the update this
            // produces, and it must be adopted by this theme rather than the previous one.
            ThemeData.SendDefaultBackground(ClientService, dark ? chatTheme.DarkSettings?.Background : chatTheme.LightSettings?.Background, dark);

            NightModeService.Current.Update(updateBackground: false);

            _selectedChatTheme = chatTheme;
            RaisePropertyChanged(nameof(SelectedChatTheme));
        }

        public async void CreateTheme(ChatThemeViewModel theme)
        {
            var dark = NightModeService.Current.IsDarkTheme();
            var settings = dark ? theme.DarkSettings : theme.LightSettings;

            if (settings == null)
            {
                return;
            }

            // The light house is the bundled theme: it has nothing to colorize from, so it stays a
            // v1 file of the plain lookup.
            if (!dark && theme.AreTheSame(ThemeData.DefaultThemeId))
            {
                await _themeService.CreateThemeAsync(NavigationService, new ThemeBundledInfo { Name = Strings.ThemeClassic, Parent = TelegramTheme.Light });
                return;
            }

            var requested = dark ? TelegramTheme.Dark : TelegramTheme.Light;
            await _themeService.CreateThemeAsync(NavigationService, ThemeAccentInfo.FromSettings(requested, settings), settings);
        }
    }

    public partial class ChatThemeViewModel
    {
        public IClientService ClientService { get; }

        public ThemeSettings DarkSettings { get; set; }

        public ThemeSettings LightSettings { get; set; }

        public ChatTheme Type { get; }

        public bool IsChannel { get; }

        public ChatThemeViewModel(IClientService clientService, EmojiChatTheme chatTheme, bool isChannel)
        {
            ClientService = clientService;
            DarkSettings = Copy(chatTheme.DarkSettings);
            LightSettings = Copy(chatTheme.LightSettings);
            Type = chatTheme.Name != "\u274C" ? new ChatThemeEmoji(chatTheme.Name) : null;
            IsChannel = isChannel;
        }

        public ChatThemeViewModel(IClientService clientService, GiftChatTheme chatTheme)
        {
            ClientService = clientService;
            DarkSettings = Copy(chatTheme.DarkSettings);
            LightSettings = Copy(chatTheme.LightSettings);
            Type = new ChatThemeGift(chatTheme);
        }

        private ThemeSettings Copy(ThemeSettings x)
        {
            if (x == null)
            {
                return null;
            }

            return new ThemeSettings(x.BaseTheme, x.AccentColor, x.Background, x.OutgoingMessageFill, x.AnimateOutgoingMessageFill, x.HasOutgoingMessageAccentColor, x.OutgoingMessageAccentColor);
        }

        public ChatThemeViewModel(IClientService clientService, string name, ThemeSettings lightSettings, ThemeSettings darkSettings, bool isChannel)
        {
            ClientService = clientService;
            DarkSettings = darkSettings;
            LightSettings = lightSettings;
            Type = name != "\u274C" ? new ChatThemeEmoji(name) : null;
            IsChannel = isChannel;
        }

        public string ToName()
        {
            return Type switch
            {
                ChatThemeEmoji emoji => emoji.Name,
                ChatThemeGift gift => gift.GiftTheme.Gift.ToName(),
                _ => IsChannel ? Strings.ChannelNoWallpaper : Strings.ChatNoTheme
            };
        }

        public EmojiChatTheme ToEmoji()
        {
            if (Type is ChatThemeEmoji emoji)
            {
                return new EmojiChatTheme(emoji.Name, LightSettings, DarkSettings);
            }

            return null;
        }
    }
}
