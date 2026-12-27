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
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Messages;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.ViewModels.Drawers;
using Telegram.ViewModels.Settings;
using Telegram.ViewModels.Supergroups;
using Telegram.Views.Chats.Popups;
using Telegram.Views.Supergroups.Popups;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public sealed partial class SupergroupProfileColorPage : LoomHostedPage
    {
        public SupergroupProfileColorPage()
        {
            Title = Strings.ChannelColorTitle2;
            UseAction(Strings.Save);
            ShowAction(true);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SupergroupProfileColorView>();
    }

    [LoomPage("SupergroupProfileColorPage.loom")]
    public sealed partial class SupergroupProfileColorView : LoomPageBase
    {
        private readonly List<ChatThemeViewModel> _themes = new();
        private readonly Dictionary<long, StickerSetInfo> _stickerSets = new();
        private readonly Dictionary<long, Sticker> _stickers = new();

        private Chat? _chat;
        private SupergroupFullInfo? _fullInfo;
        private ChatBoostStatus? _status;
        private ChatBoostFeatures? _features;

        private bool _loaded;
        private bool _saving;
        private bool _completed;

        // A gift's colors take the place of the chosen ones until something else is chosen.
        private bool _showsNameGift;
        private bool _showsProfileGift;

        private int _nameColor = -1;
        private long _nameEmoji;
        private int _profileColor = -1;
        private long _profileEmoji;
        private EmojiStatus? _emojiStatus;
        private long _emojiSetId;
        private long _stickerSetId;
        private int _selectedTheme;

        // As they were read, or last saved: only what was changed here is sent, whatever changed elsewhere meanwhile.
        private int _savedNameColor = -1;
        private long _savedNameEmoji;
        private bool _savedNameGift;
        private int _savedProfileColor = -1;
        private long _savedProfileEmoji;
        private EmojiStatus? _savedEmojiStatus;
        private long _savedEmojiSetId;
        private long _savedStickerSetId;
        private int _savedTheme;

        public SupergroupProfileColorView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            NameStyle = LoomChatName.Of(clientService, 0, 0);
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _completed = false;
            Subscribe(Window);

            // UWP opens the page again on the same view when the app resumes, and what was changed stays.
            if (_loaded || parameter is not long chatId || !ClientService.TryGetChat(chatId, out Chat chat))
            {
                return;
            }

            _chat = chat;
            _loaded = true;

            _nameColor = _savedNameColor = chat.AccentColorId;
            _nameEmoji = _savedNameEmoji = chat.BackgroundCustomEmojiId;
            _showsNameGift = _savedNameGift = chat.UpgradedGiftColors != null;
            _profileColor = _savedProfileColor = chat.ProfileAccentColorId;
            _profileEmoji = _savedProfileEmoji = chat.ProfileBackgroundCustomEmojiId;
            _emojiStatus = _savedEmojiStatus = chat.EmojiStatus;
            _showsProfileGift = chat.EmojiStatus?.Type is EmojiStatusTypeUpgradedGift;

            IsChannel = chat.Type is ChatTypeSupergroup { IsChannel: true };
            RaisePropertyChanged(nameof(IsChannel));

            ReadThemes(chat);
            ReadPreview(chat);
            ReadPeer();
            RaiseColors();

            await Task.WhenAll(LoadFullInfoAsync(chat), LoadLevelsAsync(chat));
        }

        private async Task LoadFullInfoAsync(Chat chat)
        {
            if (chat.Type is not ChatTypeSupergroup supergroup)
            {
                return;
            }

            _fullInfo = ClientService.GetSupergroupFull(supergroup.SupergroupId);

            if (_fullInfo == null)
            {
                var response = await ClientService.SendAsync(new GetSupergroupFullInfo(supergroup.SupergroupId));
                _fullInfo = response as SupergroupFullInfo;
            }

            if (_fullInfo == null || _completed)
            {
                return;
            }

            ReadPeer();

            if (IsChannel)
            {
                return;
            }

            // A set may have been chosen while this was loading.
            _emojiSetId = HasEmojiSetChanged ? _emojiSetId : _fullInfo.CustomEmojiStickerSetId;
            _savedEmojiSetId = _fullInfo.CustomEmojiStickerSetId;
            _stickerSetId = HasStickerSetChanged ? _stickerSetId : _fullInfo.StickerSetId;
            _savedStickerSetId = _fullInfo.StickerSetId;
            CanSetStickerSet = _fullInfo.CanSetStickerSet;

            RaisePropertyChanged(nameof(EmojiSetId));
            RaisePropertyChanged(nameof(StickerSetId));
            RaisePropertyChanged(nameof(CanSetStickerSet));

            LoadStickerSet(_emojiSetId);
            LoadStickerSet(_stickerSetId);
        }

        private async Task LoadLevelsAsync(Chat chat)
        {
            var response1 = await ClientService.SendAsync(new GetChatBoostFeatures(IsChannel));
            var response2 = await ClientService.SendAsync(new GetChatBoostStatus(chat.Id));

            if (response1 is ChatBoostFeatures features && response2 is ChatBoostStatus status && !_completed)
            {
                ReadLevels(features, status);
            }
        }

        private void ReadLevels(ChatBoostFeatures features, ChatBoostStatus status)
        {
            _features = features;
            _status = status;

            ProfileEmojiLevel = LevelOf(features.MinProfileBackgroundCustomEmojiBoostLevel);
            NameEmojiLevel = LevelOf(features.MinBackgroundCustomEmojiBoostLevel);
            StatusEmojiLevel = LevelOf(features.MinEmojiStatusBoostLevel);
            EmojiSetLevel = LevelOf(features.MinCustomEmojiStickerSetBoostLevel);

            RaisePropertyChanged(nameof(ProfileEmojiLevel));
            RaisePropertyChanged(nameof(NameEmojiLevel));
            RaisePropertyChanged(nameof(StatusEmojiLevel));
            RaisePropertyChanged(nameof(EmojiSetLevel));
        }

        // Empty for what the chat's level already allows.
        private string LevelOf(int level)
        {
            return _status != null && level > _status.Level ? string.Format(Strings.BoostLevel, level) : string.Empty;
        }

        private string ProfileEmojiLevel { get; set; } = string.Empty;

        private string NameEmojiLevel { get; set; } = string.Empty;

        private string StatusEmojiLevel { get; set; } = string.Empty;

        private string EmojiSetLevel { get; set; } = string.Empty;

        private bool IsChannel { get; set; }

        #region Profile

        private PeerInfo? Peer { get; set; }

        private LoomProfileCover? Cover { get; set; }

        private void ReadPeer()
        {
            if (_chat == null || !ClientService.TryGetSupergroup(_chat, out Supergroup supergroup))
            {
                return;
            }

            var count = _fullInfo?.MemberCount ?? supergroup.MemberCount;
            var subtitle = Locale.Declension(IsChannel ? Strings.R.Subscribers : Strings.R.Members, count);

            // The badges are the chat's, but for the emoji status, which is the one chosen here.
            var peer = LoomPeer.Of(ClientService, _chat);
            var available = ClientService.IsPremiumAvailable;
            var color = available && _emojiStatus?.Type is EmojiStatusTypeUpgradedGift gift ? 0xFF000000 | (gift.BackdropColors.SymbolColor & 0xFFFFFF) : 0;

            Peer = new PeerInfo(_chat.Id, peer.Name, subtitle, peer.Fake, peer.Scam, peer.Verified, peer.Premium, available ? StatusEmoji : 0, color, peer.BotVerification);
            RaisePropertyChanged(nameof(Peer));
        }

        private void RaiseColors()
        {
            Cover = _showsProfileGift && _emojiStatus?.Type is EmojiStatusTypeUpgradedGift gift
                ? LoomProfileCover.Of(gift)
                : LoomProfileCover.Of(ClientService, _profileColor, _profileEmoji);

            RaisePropertyChanged(nameof(Cover));
            RaisePropertyChanged(nameof(ProfileColors));
            RaisePropertyChanged(nameof(ProfileColor));
            RaisePropertyChanged(nameof(ProfileEmoji));
            RaisePropertyChanged(nameof(ProfileEmojiColor));
            RaisePropertyChanged(nameof(CanResetProfileColor));
            RaisePropertyChanged(nameof(NameColors));
            RaisePropertyChanged(nameof(NameColor));
            RaisePropertyChanged(nameof(NameEmoji));
            RaisePropertyChanged(nameof(NameEmojiColor));
            RaisePropertyChanged(nameof(StatusEmoji));

            if (_chat != null && IsChannel)
            {
                NameStyle = _showsNameGift && _chat.UpgradedGiftColors != null
                    ? LoomChatName.Of(_chat.UpgradedGiftColors)
                    : LoomChatName.Of(ClientService, _nameColor, _nameEmoji);
                RaisePropertyChanged(nameof(NameStyle));
            }
        }

        private IReadOnlyList<LoomColorChoice>? _profileColors;
        private IReadOnlyList<LoomColorChoice> ProfileColors => _profileColors ??= LoomColorChoice.OfProfiles(ClientService);

        private int ProfileColor
        {
            get => _showsProfileGift ? -1 : _profileColor;
            set
            {
                _profileColor = value;
                _showsProfileGift = false;
                RaiseColors();
            }
        }

        private long ProfileEmoji => _showsProfileGift ? 0 : _profileEmoji;

        private string ProfileEmojiColor
        {
            get
            {
                var colors = LoomColors.OfProfile(ClientService, _profileColor);
                return colors.Count > 0 ? colors[0] : string.Empty;
            }
        }

        private bool CanResetProfileColor => _showsProfileGift || _profileColor != -1 || _profileEmoji != 0;

        private void ResetProfileColor()
        {
            _profileColor = -1;
            _profileEmoji = 0;
            _showsProfileGift = false;
            RaiseColors();
        }

        private void ChooseProfileEmoji()
        {
            var flyout = ShowEmojiAt(EmojiDrawerMode.Background, "profileEmoji"u8, EmojiFlyoutAlignment.TopRight);
            if (flyout != null)
            {
                flyout.EmojiSelected += OnProfileEmojiSelected;
            }
        }

        private void OnProfileEmojiSelected(object? sender, EmojiSelectedEventArgs e)
        {
            if (e.Type is ReactionTypeCustomEmoji customEmoji)
            {
                _profileEmoji = customEmoji.CustomEmojiId;
                _showsProfileGift = false;
                RaiseColors();
            }
        }

        #endregion

        #region Name

        private IReadOnlyList<LoomColorChoice>? _nameColors;
        private IReadOnlyList<LoomColorChoice> NameColors => _nameColors ??= LoomColorChoice.OfNames(ClientService);

        private int NameColor
        {
            get => _showsNameGift ? -1 : _nameColor;
            set
            {
                _nameColor = value;
                _showsNameGift = false;
                RaiseColors();
            }
        }

        private long NameEmoji => _showsNameGift ? 0 : _nameEmoji;

        private string NameEmojiColor
        {
            get
            {
                var color = ClientService.GetAccentColor(_nameColor);
                return color?.LightThemeColors.Count > 0 ? LoomColors.ToHex(color.LightThemeColors[0]) : string.Empty;
            }
        }

        private void ChooseNameEmoji()
        {
            var flyout = ShowEmojiAt(EmojiDrawerMode.Background, "nameEmoji"u8, EmojiFlyoutAlignment.TopRight);
            if (flyout != null)
            {
                flyout.EmojiSelected += OnNameEmojiSelected;
            }
        }

        private void OnNameEmojiSelected(object? sender, EmojiSelectedEventArgs e)
        {
            if (e.Type is ReactionTypeCustomEmoji customEmoji)
            {
                _nameEmoji = customEmoji.CustomEmojiId;
                _showsNameGift = false;
                RaiseColors();
            }
        }

        #endregion

        #region Preview

        private LoomChatLook Look { get; set; } = LoomChatLook.Of(null, null);

        private LoomChatName NameStyle { get; set; }

        private LoomChatMessage Incoming { get; set; } = LoomChatMessage.Of(Strings.FontSizePreviewLine1, DateTime.Now.AddSeconds(-25), false);

        private LoomChatMessage Outgoing { get; } = LoomChatMessage.Of(Strings.FontSizePreviewLine2, DateTime.Now, true);

        private string SenderName { get; set; } = string.Empty;

        private double BubbleRadius { get; } = AppSettings.Appearance.BubbleRadius;

        private double MessageSize { get; } = AppSettings.Appearance.MessageFontSize;

        // A channel's own message, and in a group one of the user's.
        private void ReadPreview(Chat chat)
        {
            if (IsChannel)
            {
                SenderName = chat.Title;
                Incoming = LoomChatMessage.Of(Strings.ChannelColorPreview, DateTime.Now, false);
            }
            else if (ClientService.TryGetUser(ClientService.Options.MyId, out User user))
            {
                SenderName = user.FullName();
                NameStyle = LoomChatName.Of(ClientService, user);
            }

            RaisePropertyChanged(nameof(SenderName));
            RaisePropertyChanged(nameof(Incoming));
            RaisePropertyChanged(nameof(NameStyle));
        }

        private WindowContext? _window;

        private void Subscribe(WindowContext? window)
        {
            if (_window != null)
            {
                _window.ChatThemeChanged -= OnChatThemeChanged;
            }

            _window = window;

            if (_window != null)
            {
                _window.ChatThemeChanged += OnChatThemeChanged;
                ReadLook();
            }
        }

        private void OnChatThemeChanged(object? sender, EventArgs e) => ReadLook();

        private void ReadLook()
        {
            Look = LoomChatLook.Of(_window);
            RaisePropertyChanged(nameof(Look));
        }

        // The key of the wallpaper behind the preview: the first theme is none, and has no picture of its own.
        private const long PreviewWallpaper = 0;

        private string Wallpaper => _selectedTheme != 0 || GetChatWallpaper() != null ? "wallpaper:given:0" : "wallpaper:default";

        // The chat's own, while no theme has taken its place.
        private ChatBackground? GetChatWallpaper()
        {
            return _selectedTheme == _savedTheme && _chat?.Background is { Background.Type: not BackgroundTypeChatTheme } background ? background : null;
        }

        private void RaiseWallpaper()
        {
            RaisePropertyChanged(nameof(Wallpaper));
            RefreshGivenWallpaper(PreviewWallpaper);
        }

        #endregion

        #region Emoji status

        private long StatusEmoji => _emojiStatus?.Type switch
        {
            EmojiStatusTypeCustomEmoji custom => custom.CustomEmojiId,
            EmojiStatusTypeUpgradedGift gift => gift.ModelCustomEmojiId,
            _ => 0
        };

        private void ChooseEmojiStatus()
        {
            var flyout = ShowEmojiAt(EmojiDrawerMode.ChatEmojiStatus, "emojiStatus"u8, EmojiFlyoutAlignment.TopRight);
            if (flyout != null)
            {
                flyout.EmojiSelected += OnEmojiStatusSelected;
            }
        }

        private void OnEmojiStatusSelected(object? sender, EmojiSelectedEventArgs e)
        {
            _emojiStatus = e.Type is ReactionTypeCustomEmoji customEmoji
                ? new EmojiStatus(new EmojiStatusTypeCustomEmoji(customEmoji.CustomEmojiId), 0)
                : null;

            // The gift's cover goes with the gift.
            _showsProfileGift = false;

            RaiseColors();
            ReadPeer();
        }

        #endregion

        #region Sticker sets

        private long EmojiSetId => _emojiSetId;

        private long StickerSetId => _stickerSetId;

        private bool CanSetStickerSet { get; set; }

        protected override StickerSetInfo? GetStickerSet(long id)
        {
            return _stickerSets.TryGetValue(id, out var stickerSet) ? stickerSet : null;
        }

        private async void LoadStickerSet(long id)
        {
            if (id == 0 || _stickerSets.ContainsKey(id))
            {
                return;
            }

            var response = await ClientService.SendAsync(new GetStickerSet(id));
            if (response is StickerSet stickerSet && !_completed)
            {
                _stickerSets[id] = stickerSet.ToInfo();
                RefreshStickerSet(id);
            }
        }

        private async void ChooseEmojiSet()
        {
            var stickerSet = await ChooseStickerSetAsync(new StickerTypeCustomEmoji());
            if (stickerSet != null && !_completed)
            {
                _emojiSetId = stickerSet.Id;
                RaisePropertyChanged(nameof(EmojiSetId));
            }
        }

        private async void ChooseStickerSet()
        {
            var stickerSet = await ChooseStickerSetAsync(new StickerTypeRegular());
            if (stickerSet != null && !_completed)
            {
                _stickerSetId = stickerSet.Id;
                RaisePropertyChanged(nameof(StickerSetId));
            }
        }

        // Null when nothing was chosen, and a set with no id when none is to be used.
        private async Task<StickerSetInfo?> ChooseStickerSetAsync(StickerType stickerType)
        {
            if (_chat == null)
            {
                return null;
            }

            var completion = new TaskCompletionSource<object>();

            var confirm = await ShowPopupAsync(new SupergroupEditStickerSetPopup(completion), new SupergroupEditStickerSetArgs(_chat.Id, stickerType));
            if (confirm != ModalPopupResult.Primary)
            {
                return null;
            }

            var result = await completion.Task;
            if (result is not StickerSetInfo stickerSet)
            {
                return null;
            }

            if (stickerSet.Id != 0)
            {
                _stickerSets[stickerSet.Id] = stickerSet;
            }

            return stickerSet;
        }

        #endregion

        #region Chat theme

        private IReadOnlyList<ThemeCard> ChatThemes { get; set; } = Array.Empty<ThemeCard>();

        private int SelectedTheme => _selectedTheme;

        private void ReadThemes(Chat chat)
        {
            _themes.Clear();
            _themes.Add(new ChatThemeViewModel(ClientService, "\u274C", null, null, true));

            foreach (var theme in ClientService.ChatThemes)
            {
                _themes.Add(new ChatThemeViewModel(ClientService, theme, true));
            }

            var current = ThemeOf(chat);
            _selectedTheme = 0;

            for (int i = 1; i < _themes.Count; i++)
            {
                if (_themes[i].AreTheSame(current))
                {
                    _selectedTheme = i;
                    break;
                }
            }

            _savedTheme = _selectedTheme;

            RaiseThemes();
            RaisePropertyChanged(nameof(SelectedTheme));
            RaiseWallpaper();

            for (int i = 1; i < _themes.Count; i++)
            {
                LoadThemeSticker(_themes[i]);
            }
        }

        private void RaiseThemes()
        {
            var cards = new ThemeCard[_themes.Count];

            for (int i = 0; i < cards.Length; i++)
            {
                cards[i] = CardOf(i, _themes[i]);
            }

            ChatThemes = cards;
            RaisePropertyChanged(nameof(ChatThemes));
        }

        private ThemeCard CardOf(int id, ChatThemeViewModel theme)
        {
            if (theme.LightSettings == null || theme.DarkSettings == null)
            {
                return new ThemeCard(id, theme.ToName(), true, Array.Empty<string>(), string.Empty, string.Empty, 0);
            }

            var light = ThemeAccentInfo.FromSettings(TelegramTheme.Light, theme.LightSettings);
            var dark = ThemeAccentInfo.FromSettings(TelegramTheme.Dark, theme.DarkSettings);

            return new ThemeCard(id, theme.ToName(), false,
                OutgoingOf(theme.LightSettings, light, theme.DarkSettings, dark),
                LoomColors.Pair(light.MessageBackgroundColor, dark.MessageBackgroundColor),
                LoomColors.Pair(theme.LightSettings.AccentColor.ToColor(), theme.DarkSettings.AccentColor.ToColor()), 0);
        }

        // A gradient takes one list of colors for both themes, so the shorter list repeats its last.
        private static IReadOnlyList<string> OutgoingOf(ThemeSettings lightSettings, ThemeAccentInfo light, ThemeSettings darkSettings, ThemeAccentInfo dark)
        {
            var lightColors = OutgoingOf(lightSettings, light);
            var darkColors = OutgoingOf(darkSettings, dark);
            var colors = new string[Math.Max(2, Math.Max(lightColors.Count, darkColors.Count))];

            for (int i = 0; i < colors.Length; i++)
            {
                colors[i] = LoomColors.Pair(lightColors[Math.Min(i, lightColors.Count - 1)].ToColor(), darkColors[Math.Min(i, darkColors.Count - 1)].ToColor());
            }

            return colors;
        }

        private static IReadOnlyList<int> OutgoingOf(ThemeSettings settings, ThemeAccentInfo info)
        {
            return settings.OutgoingMessageFill is BackgroundFillGradient or BackgroundFillFreeformGradient
                ? settings.OutgoingMessageFill.GetColors()
                : new[] { info.MessageBackgroundOutColor.ToValue() };
        }

        protected override Sticker? GetSticker(long fileId)
        {
            return _stickers.TryGetValue(fileId, out var sticker) ? sticker : null;
        }

        private async void LoadThemeSticker(ChatThemeViewModel theme)
        {
            if (theme.Type is not ChatThemeEmoji emoji)
            {
                return;
            }

            var response = await ClientService.SendAsync(new GetAnimatedEmoji(emoji.Name));
            if (response is AnimatedEmoji { Sticker: Sticker sticker } && !_completed)
            {
                _stickers[sticker.StickerValue.Id] = sticker;
                ReadThemeSticker(theme, sticker.StickerValue.Id);
            }
        }

        // Only its card is made again: the colors of each are worked out from a whole theme.
        private void ReadThemeSticker(ChatThemeViewModel theme, int sticker)
        {
            var index = _themes.IndexOf(theme);
            if (index < 0 || index >= ChatThemes.Count)
            {
                return;
            }

            var cards = new ThemeCard[ChatThemes.Count];

            for (int i = 0; i < cards.Length; i++)
            {
                cards[i] = i == index ? ChatThemes[i] with { Sticker = sticker } : ChatThemes[i];
            }

            ChatThemes = cards;
            RaisePropertyChanged(nameof(ChatThemes));
        }

        protected override LoomWallpaper GetGivenWallpaper(long key, bool dark)
        {
            if (key < 0 || key >= _themes.Count)
            {
                return default;
            }

            if (key == PreviewWallpaper)
            {
                if (_selectedTheme != 0)
                {
                    var chosen = BackgroundOf(_selectedTheme, dark);
                    return chosen != null ? new LoomWallpaper(chosen, Theme: _themes[_selectedTheme].Type) : default;
                }

                var wallpaper = GetChatWallpaper();
                return wallpaper != null ? new LoomWallpaper(wallpaper.Background, Dimming: dark ? wallpaper.DarkThemeDimming : 0) : default;
            }

            var background = BackgroundOf(key, dark);
            return background != null ? new LoomWallpaper(background, IsThumbnail: true) : default;
        }

        // Null while it is only a link, which LoadBackground follows.
        private Background? BackgroundOf(long key, bool dark)
        {
            var theme = _themes[(int)key];
            var background = (dark ? theme.DarkSettings : theme.LightSettings)?.Background;

            if (background?.Type is BackgroundTypePattern or BackgroundTypeWallpaper && background.Document == null)
            {
                LoadBackground(key, background);
                return null;
            }

            return background;
        }

        private readonly HashSet<string> _searched = new();

        private async void LoadBackground(long key, Background background)
        {
            if (!_searched.Add(background.Name))
            {
                return;
            }

            var response = await ClientService.SendAsync(new SearchBackground(background.Name));
            if (response is Background { Document: Document document } && !_completed)
            {
                background.Document = document;
                RefreshGivenWallpaper(key);

                if (key == _selectedTheme)
                {
                    RefreshGivenWallpaper(PreviewWallpaper);
                }
            }
        }

        private void ChooseChatTheme(int id)
        {
            _selectedTheme = id;
            RaisePropertyChanged(nameof(SelectedTheme));
            RaiseWallpaper();
        }

        private static ChatTheme? ThemeOf(Chat chat)
        {
            return chat.Background?.Background.Type is BackgroundTypeChatTheme theme
                ? new ChatThemeEmoji(theme.ThemeName)
                : chat.Theme;
        }

        private ChatTheme? ChosenTheme => _themes.Count > 0 ? _themes[_selectedTheme].Type : null;

        #endregion

        #region Save

        private bool HasNameChanged => _nameColor != _savedNameColor || _nameEmoji != _savedNameEmoji || _showsNameGift != _savedNameGift;

        private bool HasProfileChanged => _profileColor != _savedProfileColor || _profileEmoji != _savedProfileEmoji;

        private bool HasEmojiStatusChanged => !_emojiStatus.AreTheSame(_savedEmojiStatus);

        private bool HasThemeChanged => _selectedTheme != _savedTheme;

        private bool HasEmojiSetChanged => _emojiSetId != _savedEmojiSetId;

        private bool HasStickerSetChanged => _stickerSetId != _savedStickerSetId;

        private bool HasChanged => HasNameChanged || HasProfileChanged || HasEmojiStatusChanged || HasThemeChanged || HasEmojiSetChanged || HasStickerSetChanged;

        // The highest level that what changed asks for, above the chat's own, and what asks for it.
        private int RequiredLevel(ChatBoostFeatures? features, ChatBoostStatus status, out ChatBoostFeature feature)
        {
            var level = status.Level;
            var required = ChatBoostFeature.None;

            void Require(bool changed, int minimum, ChatBoostFeature what)
            {
                if (changed && minimum > level)
                {
                    level = minimum;
                    required = what;
                }
            }

            var profileColor = ClientService.GetProfileColor(_profileColor);

            Require(_nameColor != _savedNameColor, ClientService.GetAccentColor(_nameColor)?.MinChannelChatBoostLevel ?? 0, ChatBoostFeature.AccentColor);
            Require(_nameEmoji != 0 && _nameEmoji != _savedNameEmoji, features?.MinBackgroundCustomEmojiBoostLevel ?? 0, ChatBoostFeature.BackgroundCustomEmoji);
            Require(_profileColor != _savedProfileColor, (IsChannel ? profileColor?.MinChannelChatBoostLevel : profileColor?.MinSupergroupChatBoostLevel) ?? 0, ChatBoostFeature.ProfileAccentColor);
            Require(_profileEmoji != 0 && _profileEmoji != _savedProfileEmoji, features?.MinProfileBackgroundCustomEmojiBoostLevel ?? 0, ChatBoostFeature.ProfileBackgroundCustomEmoji);
            Require(_emojiStatus != null && HasEmojiStatusChanged, features?.MinEmojiStatusBoostLevel ?? 0, ChatBoostFeature.EmojiStatus);
            Require(_emojiSetId != 0 && HasEmojiSetChanged, features?.MinCustomEmojiStickerSetBoostLevel ?? 0, ChatBoostFeature.CustomEmojiStickerSet);
            Require(ChosenTheme != null && HasThemeChanged, features?.MinChatThemeBackgroundBoostLevel ?? 0, ChatBoostFeature.ChatTheme);

            feature = required;
            return required == ChatBoostFeature.None ? 0 : level;
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _completed = !suspending;
            Subscribe(null);
        }

        // Asks to apply or discard unsaved changes, and cancels the navigation meanwhile. What the chat's
        // level doesn't allow couldn't be applied, so it isn't asked for.
        public override async void NavigatingFrom(NavigatingEventArgs args)
        {
            if (_completed || _saving || !HasChanged || (_status != null && RequiredLevel(_features, _status, out _) > 0))
            {
                return;
            }

            args.Cancel = true;

            var confirm = await ShowPopupAsync(Strings.ChannelColorUnsavedMessage, Strings.ChannelColorUnsaved, Strings.ChatThemeSaveDialogDiscard, Strings.ChatThemeSaveDialogApply, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                Close(args);
            }
            else if (confirm == ModalPopupResult.Secondary)
            {
                Continue(args);
            }
        }

        protected override void OnAction() => Continue(null);

        private async void Continue(NavigatingEventArgs? args)
        {
            // A second press while the first is being saved would go back twice.
            if (_saving || _chat == null)
            {
                return;
            }

            _saving = true;
            Host?.ShowAction(true, false);

            var saved = await SaveAsync(_chat);

            _saving = false;
            Host?.ShowAction(true);

            // It stays open for what was changed while the rest was being saved.
            if (saved && !HasChanged)
            {
                Close(args);
            }
        }

        // The page may have been left while its changes were being saved.
        private void Close(NavigatingEventArgs? args)
        {
            if (_completed || Host == null || NavigationService.Content != Host)
            {
                return;
            }

            _completed = true;
            NavigationService.GoBack(args);
        }

        private async Task<bool> SaveAsync(Chat chat)
        {
            if (!HasChanged)
            {
                return true;
            }

            var response = await ClientService.SendAsync(new GetChatBoostStatus(chat.Id));
            if (response is not ChatBoostStatus status)
            {
                if (response is Error error)
                {
                    ShowToast(error);
                }

                return false;
            }

            // Missing when the request made as the page opened failed or has not answered yet.
            var features = _features;
            if (features == null)
            {
                var response2 = await ClientService.SendAsync(new GetChatBoostFeatures(IsChannel));
                if (response2 is not ChatBoostFeatures loaded)
                {
                    if (response2 is Error error)
                    {
                        ShowToast(error);
                    }

                    return false;
                }

                features = loaded;
            }

            if (!_completed)
            {
                ReadLevels(features, status);
            }

            var required = RequiredLevel(features, status, out var feature);
            if (required > 0)
            {
                if (_completed)
                {
                    return false;
                }

                await ShowPopupAsync(new ChatBoostFeaturesPopup(ClientService, NavigationService, chat, status, null, features, feature, required));
                return false;
            }

            var supergroupId = chat.Type is ChatTypeSupergroup supergroup ? supergroup.SupergroupId : 0;
            Error? failed = null;

            // Each is sent even if another failed, and what failed is still there to be saved again. The page can
            // be changed while it waits, so what counts as saved is what was sent.
            if (HasStickerSetChanged)
            {
                var stickerSetId = _stickerSetId;
                var error = await SendAsync(new SetSupergroupStickerSet(supergroupId, stickerSetId));
                if (error == null)
                {
                    _savedStickerSetId = stickerSetId;
                }

                failed ??= error;
            }

            if (HasNameChanged)
            {
                var color = _nameColor;
                var emoji = _nameEmoji;
                var gift = _showsNameGift;

                // One request sets both, so the one that wasn't changed here goes as the chat has it now.
                var error = await SendAsync(new SetChatAccentColor(chat.Id,
                    color != _savedNameColor ? color : chat.AccentColorId,
                    emoji != _savedNameEmoji ? emoji : chat.BackgroundCustomEmojiId));
                if (error == null)
                {
                    _savedNameColor = color;
                    _savedNameEmoji = emoji;
                    _savedNameGift = gift;
                }

                failed ??= error;
            }

            if (HasProfileChanged)
            {
                var color = _profileColor;
                var emoji = _profileEmoji;

                var error = await SendAsync(new SetChatProfileAccentColor(chat.Id,
                    color != _savedProfileColor ? color : chat.ProfileAccentColorId,
                    emoji != _savedProfileEmoji ? emoji : chat.ProfileBackgroundCustomEmojiId));
                if (error == null)
                {
                    _savedProfileColor = color;
                    _savedProfileEmoji = emoji;
                }

                failed ??= error;
            }

            if (HasEmojiStatusChanged)
            {
                var emojiStatus = _emojiStatus;
                var error = await SendAsync(new SetChatEmojiStatus(chat.Id, emojiStatus));
                if (error == null)
                {
                    _savedEmojiStatus = emojiStatus;
                }

                failed ??= error;
            }

            if (HasEmojiSetChanged)
            {
                var emojiSetId = _emojiSetId;
                var error = await SendAsync(new SetSupergroupCustomEmojiStickerSet(supergroupId, emojiSetId));
                if (error == null)
                {
                    _savedEmojiSetId = emojiSetId;
                }

                failed ??= error;
            }

            // SetChatTheme is for private chats only: here a theme is the chat's wallpaper.
            if (HasThemeChanged)
            {
                var selectedTheme = _selectedTheme;
                Function function = ChosenTheme is ChatThemeEmoji theme
                    ? new SetChatBackground(chat.Id, null, new BackgroundTypeChatTheme(theme.Name), 0, false)
                    : new DeleteChatBackground(chat.Id, false);

                var error = await SendAsync(function);
                if (error == null)
                {
                    _savedTheme = selectedTheme;
                }

                failed ??= error;
            }

            if (failed != null)
            {
                ShowToast(failed);
                return false;
            }

            ShowToast(Strings.ChannelAppearanceUpdated, ToastPopupIcon.Success);
            return true;
        }

        private async Task<Error?> SendAsync(Function function)
        {
            var response = await ClientService.SendAsync(function);
            return response as Error;
        }

        #endregion

        private sealed record PeerInfo(long Id, string Name, string Subtitle, bool Fake, bool Scam, bool Verified, bool Premium, long EmojiStatus, long EmojiStatusColor, long BotVerification);

        private sealed record ThemeCard(int Id, string Name, bool Plain, IReadOnlyList<string> Outgoing, string Incoming, string Accent, int Sticker);
    }
}

namespace Telegram.ViewModels.Supergroups
{
    public enum ChatBoostFeature
    {
        None,
        AccentColor,
        BackgroundCustomEmoji,
        ProfileAccentColor,
        ProfileBackgroundCustomEmoji,
        EmojiStatus,
        CustomEmojiStickerSet,
        ChatTheme,
        CustomBackground,
        DisableSponsoredMessages,
        AutoTranslate,
        Stories
    }
}
