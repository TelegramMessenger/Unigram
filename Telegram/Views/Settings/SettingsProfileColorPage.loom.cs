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
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Messages;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Drawers;
using Telegram.Views.Popups;
using Telegram.Views.Stars.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsProfileColorPage : LoomHostedPage
    {
        public SettingsProfileColorPage()
        {
            Title = Strings.YourNameColor;
            ShowHeaderBackground = false;
            NavigationMode = HostedNavigationMode.Root;
            UseAction(Strings.UserColorApply);
            ShowAction(true);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsProfileColorView>();
    }

    [LoomPage("SettingsProfileColorPage.loom")]
    public sealed partial class SettingsProfileColorView : LoomPageBase
    {
        private const int ProfileTab = 0;

        private readonly GiftTab _profile = new(false);
        private readonly GiftTab _name = new(true);

        // What the gifts and the collections show, by the sticker's file.
        private readonly Dictionary<long, Sticker> _stickers = new();

        private User? _user;
        private GiftTab _current;
        private bool _saving;
        private bool _discarded;
        private bool _completed;
        private int _loadedPages;

        private int _nameColor;
        private long _nameEmoji;
        private int _profileColor = -1;
        private long _profileEmoji;

        // The gift worn now is shown until something is chosen, also when it isn't among the gifts loaded.
        private bool _showsNameGift;
        private bool _showsProfileGift;

        public SettingsProfileColorView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _current = _profile;
            NameStyle = LoomChatName.Of(clientService, 0, 0);
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _completed = false;
            Subscribe(Window);

            // UWP opens the page again on the same view when the app resumes, and what was chosen stays.
            if (_user != null || !ClientService.TryGetUser(ClientService.Options.MyId, out User user))
            {
                return;
            }

            _user = user;
            _nameColor = user.AccentColorId;
            _nameEmoji = user.BackgroundCustomEmojiId;
            _showsNameGift = user.UpgradedGiftColors != null;
            _profileColor = user.ProfileAccentColorId;
            _profileEmoji = user.ProfileBackgroundCustomEmojiId;
            _showsProfileGift = user.EmojiStatus?.Type is EmojiStatusTypeUpgradedGift;

            _name.Worn = _showsNameGift ? new Style(0, 0, user.UpgradedGiftColors!.Id) : new Style(_nameColor, _nameEmoji, 0);
            _profile.Worn = user.EmojiStatus?.Type is EmojiStatusTypeUpgradedGift worn ? new Style(0, 0, worn.UpgradedGiftId) : new Style(_profileColor, _profileEmoji, 0);

            RaiseColors();
            RaiseGifts();

            await LoadCollectionsAsync();
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _completed = !suspending;
            Subscribe(null);
        }

        private int Tab
        {
            get => _current == _profile ? ProfileTab : 1;
            set
            {
                _current = value == ProfileTab ? _profile : _name;
                RetryGifts();
                RaisePropertyChanged(nameof(Tab));
                RaiseGifts();
            }
        }

        #region Profile

        private PeerInfo? Peer { get; set; }

        private LoomProfileCover? Cover { get; set; }

        private void RaiseColors()
        {
            if (_user == null)
            {
                return;
            }

            var status = _profile.Selected?.Status ?? (_showsProfileGift ? _user.EmojiStatus?.Type as EmojiStatusTypeUpgradedGift : null);

            Cover = status != null
                ? LoomProfileCover.Of(status)
                : LoomProfileCover.Of(ClientService, _profileColor, _profileEmoji);

            // The badges are the user's, but for the emoji status of a gift chosen here.
            var peer = LoomPeer.Of(ClientService, new MessageSenderUser(_user.Id));
            var emojiStatus = peer.EmojiStatus;
            var emojiStatusColor = peer.EmojiStatusColor;

            if (_profile.Selected?.Status is EmojiStatusTypeUpgradedGift chosen && ClientService.IsPremiumAvailable)
            {
                emojiStatus = chosen.ModelCustomEmojiId;
                emojiStatusColor = 0xFF000000 | (chosen.BackdropColors.SymbolColor & 0xFFFFFF);
            }
            else if (!HidesProfileColor && _user.EmojiStatus?.Type is EmojiStatusTypeUpgradedGift)
            {
                // Applying a color takes the gift off.
                emojiStatus = 0;
                emojiStatusColor = 0;
            }

            Peer = new PeerInfo(_user.Id, peer.Name, peer.Fake, peer.Scam, peer.Verified, peer.Premium, emojiStatus, emojiStatusColor, peer.BotVerification);

            var colors = _name.Selected?.Colors ?? (_showsNameGift ? _user.UpgradedGiftColors : null);

            NameStyle = colors != null
                ? LoomChatName.Of(colors)
                : LoomChatName.Of(ClientService, _nameColor, _nameEmoji);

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
            RaisePropertyChanged(nameof(NameStyle));
            RaisePropertyChanged(nameof(Peer));
            RaisePropertyChanged(nameof(SelectedGift));

            (Host as LoomHostedPage)?.SetActionText(_current.Selected != null ? Strings.UserColorApplyCollectible : Strings.UserColorApply);
        }

        private bool HidesProfileColor => _showsProfileGift || _profile.Selected != null;

        private IReadOnlyList<LoomColorChoice>? _profileColors;
        private IReadOnlyList<LoomColorChoice> ProfileColors => _profileColors ??= LoomColorChoice.OfProfiles(ClientService);

        private int ProfileColor
        {
            get => HidesProfileColor ? -1 : _profileColor;
            set
            {
                _profileColor = value;
                DropProfileGift();
            }
        }

        private long ProfileEmoji => HidesProfileColor ? 0 : _profileEmoji;

        private string ProfileEmojiColor
        {
            get
            {
                var colors = LoomColors.OfProfile(ClientService, _profileColor);
                return colors.Count > 0 ? colors[0] : string.Empty;
            }
        }

        private bool CanResetProfileColor => HidesProfileColor || _profileColor != -1 || _profileEmoji != 0;

        private void ResetProfileColor()
        {
            _profileColor = -1;
            _profileEmoji = 0;
            DropProfileGift();
        }

        private void DropProfileGift()
        {
            _showsProfileGift = false;
            _profile.Selected = null;
            _profile.IsTouched = true;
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
                DropProfileGift();
            }
        }

        #endregion

        #region Name

        private bool HidesNameColor => _showsNameGift || _name.Selected != null;

        private IReadOnlyList<LoomColorChoice>? _nameColors;
        private IReadOnlyList<LoomColorChoice> NameColors => _nameColors ??= LoomColorChoice.OfNames(ClientService);

        private int NameColor
        {
            get => HidesNameColor ? -1 : _nameColor;
            set
            {
                _nameColor = value;
                DropNameGift();
            }
        }

        private long NameEmoji => HidesNameColor ? 0 : _nameEmoji;

        private string NameEmojiColor
        {
            get
            {
                var color = ClientService.GetAccentColor(_nameColor);
                return color?.LightThemeColors.Count > 0 ? LoomColors.ToHex(color.LightThemeColors[0]) : string.Empty;
            }
        }

        private void DropNameGift()
        {
            _showsNameGift = false;
            _name.Selected = null;
            _name.IsTouched = true;
            RaiseColors();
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
                DropNameGift();
            }
        }

        #endregion

        #region Preview

        private LoomChatLook Look { get; set; } = LoomChatLook.Of(null, null);

        private LoomChatName NameStyle { get; set; }

        private LoomChatMessage Message { get; } = LoomChatMessage.Of(Strings.UserColorPreview, DateTime.Now, false);

        private double BubbleRadius { get; } = AppSettings.Appearance.BubbleRadius;

        private double MessageSize { get; } = AppSettings.Appearance.MessageFontSize;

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

        #endregion

        #region Gifts

        private IReadOnlyList<CollectionInfo> Collections => _current.Collections;

        private int Collection => _current.Index;

        private string CollectionTitle => _current.Collections[_current.Index].Title;

        private RangeObservableCollection<GiftEntry> Gifts => _current.List.Items;

        private long SelectedGift => _current.Selected?.Id ?? 0;

        private bool IsEmpty => _current.Index == 0 && _current.List is { IsLoaded: true, Items.Count: 0 };

        private IReadOnlyList<LoomSpan> EmptyText => _current.EmptyText;

        private bool HasMore => _user != null && _current.List.HasMore;

        private bool Loading => _current.List.IsLoading;

        private int LoadedPages => _loadedPages;

        private void Write(GiftEntry gift, ref GiftRow row)
        {
            row.Id = gift.Id;
            row.Name = gift.Name;
            row.Sticker = gift.Sticker;
            row.Symbol = gift.Symbol;
            row.Center = gift.Center;
            row.Edge = gift.Edge;
            row.SymbolColor = gift.SymbolColor;
            row.Ribbon = gift.Ribbon;
            row.RibbonTop = gift.RibbonTop;
            row.RibbonBottom = gift.RibbonBottom;
            row.Price = gift.Price;
            row.PriceIcon = gift.PriceIcon;
            row.PriceColor = gift.PriceColor;
            row.GramOnly = gift.GramOnly;
        }

        protected override Sticker? GetSticker(long fileId)
        {
            return _stickers.TryGetValue(fileId, out var sticker) ? sticker : null;
        }

        private void RaiseGifts()
        {
            _loadedPages++;

            RaisePropertyChanged(nameof(Collections));
            RaisePropertyChanged(nameof(Collection));
            RaisePropertyChanged(nameof(CollectionTitle));
            RaisePropertyChanged(nameof(Gifts));
            RaisePropertyChanged(nameof(EmptyText));
            RaiseLoading();
            RaiseColors();
        }

        private void RaiseLoading()
        {
            RaisePropertyChanged(nameof(HasMore));
            RaisePropertyChanged(nameof(Loading));
            RaisePropertyChanged(nameof(LoadedPages));
            RaisePropertyChanged(nameof(IsEmpty));
        }

        private async Task LoadCollectionsAsync()
        {
            var response = await ClientService.SendAsync(new GetAvailableGifts());
            if (response is not AvailableGifts gifts || _completed)
            {
                return;
            }

            foreach (var gift in gifts.Gifts)
            {
                if (string.IsNullOrEmpty(gift.Title))
                {
                    continue;
                }

                _stickers[gift.Gift.Sticker.StickerValue.Id] = gift.Gift.Sticker;
                _profile.Add(gift);

                if (gift.Gift.HasColors)
                {
                    _name.Add(gift);
                }
            }

            _profile.ReadCollections();
            _name.ReadCollections();

            RaisePropertyChanged(nameof(Collections));
        }

        private void ChooseCollection(int index)
        {
            if (index >= 0 && index < _current.Lists.Count && index != _current.Index)
            {
                _current.Index = index;
                RetryGifts();
                RaiseGifts();
            }
        }

        private void RetryGifts()
        {
            var list = _current.List;
            if (list.HasFailed)
            {
                list.HasFailed = false;
                list.HasMore = true;
            }
        }

        private void Browse() => ChooseCollection(1);

        private void ChooseGift(long id)
        {
            foreach (var gift in _current.List.Items)
            {
                if (gift.Id == id)
                {
                    _current.Selected = gift;
                    _current.IsTouched = true;

                    // A color chosen after a gift starts anew, without the emoji there was before it.
                    if (_current.IsName)
                    {
                        _nameEmoji = 0;
                    }
                    else
                    {
                        _profileColor = -1;
                        _profileEmoji = 0;
                    }

                    RaiseColors();
                    break;
                }
            }
        }

        private async void LoadGifts()
        {
            var tab = _current;
            var list = tab.List;

            if (list.IsLoading || !list.HasMore)
            {
                return;
            }

            list.IsLoading = true;
            RaiseLoading();

            // After an error it is asked again only when the list is chosen again, or an account that is
            // offline would ask without end.
            var loaded = new List<GiftEntry>();
            var more = false;
            var failed = true;

            if (list.Collection != null)
            {
                var response = await ClientService.SendAsync(new SearchGiftsForResale(new[] { list.Collection.Gift.Id }, string.Empty, new GiftForResaleOrderPrice(), false, false, false, false, false, Array.Empty<UpgradedGiftAttributeId>(), list.NextOffset, 24));
                if (response is GiftsForResale gifts)
                {
                    failed = false;

                    foreach (var gift in gifts.Gifts)
                    {
                        // Not every gift of a collection that can set the name's colors has any, and one with no
                        // emoji for its model or symbol can't be worn as a status.
                        if (gift.Gift.ResaleParameters != null && (tab.IsName ? gift.Gift.Colors != null : StatusOf(gift.Gift) != null))
                        {
                            loaded.Add(EntryOf(gift));
                        }
                    }

                    list.NextOffset = gifts.NextOffset;
                    more = gifts.NextOffset.Length > 0;
                }
            }
            else if (tab.IsName)
            {
                var response = await ClientService.SendAsync(new GetReceivedGifts(ClientService.MyId, 0, false, false, false, false, false, false, true, false, false, list.NextOffset, 50));
                if (response is ReceivedGifts gifts)
                {
                    failed = false;

                    foreach (var gift in gifts.Gifts)
                    {
                        if (gift.Gift is SentGiftUpgraded upgraded)
                        {
                            loaded.Add(EntryOf(upgraded.Gift));
                        }
                    }

                    list.NextOffset = gifts.NextOffset;
                    more = gifts.NextOffset.Length > 0;
                }
            }
            else
            {
                var response = await ClientService.SendAsync(new GetUpgradedGiftEmojiStatuses());
                if (response is EmojiStatuses statuses)
                {
                    failed = false;

                    foreach (var status in statuses.EmojiStatusesValue)
                    {
                        if (status.Type is EmojiStatusTypeUpgradedGift gift)
                        {
                            loaded.Add(EntryOf(gift));
                        }
                    }
                }
            }

            list.IsLoading = false;
            list.IsLoaded = true;
            list.HasMore = more;
            list.HasFailed = failed;

            if (_completed)
            {
                return;
            }

            // The market moves between two pages, and a gift that comes twice would be two rows with one key.
            for (int i = loaded.Count - 1; i >= 0; i--)
            {
                if (!list.Ids.Add(loaded[i].Id))
                {
                    loaded.RemoveAt(i);
                }
            }

            list.Items.AddRange(loaded);
            SelectWorn(tab, list);

            if (tab == _current && list == tab.List)
            {
                _loadedPages++;
                RaiseLoading();
            }
        }

        // The gift worn now is the one selected, unless something was chosen before it came.
        private void SelectWorn(GiftTab tab, GiftList list)
        {
            if (tab.IsTouched || tab.Selected != null || list.Collection != null)
            {
                return;
            }

            var worn = tab.Worn.Gift;
            if (worn == 0)
            {
                return;
            }

            foreach (var gift in list.Items)
            {
                if ((tab.IsName ? gift.ColorsId : gift.Id) == worn)
                {
                    tab.Selected = gift;
                    RaiseColors();
                    break;
                }
            }
        }

        private GiftEntry EntryOf(UpgradedGift gift)
        {
            var entry = new GiftEntry(gift.Id, gift.ToName(), string.Format("sticker:{0}:1", gift.Model.Sticker.StickerValue.Id), SymbolOf(gift), gift.Backdrop.Colors)
            {
                Colors = gift.Colors
            };

            _stickers[gift.Model.Sticker.StickerValue.Id] = gift.Model.Sticker;
            return entry;
        }

        private GiftEntry EntryOf(GiftForResale resale)
        {
            var gift = resale.Gift;
            var colors = gift.Backdrop.Colors;
            var entry = EntryOf(gift);

            entry.Status = StatusOf(gift);
            entry.Ribbon = string.Format("#{0:N0}", gift.Number);
            entry.RibbonTop = LoomColors.ToHex(colors.CenterColor.ToColor().Darken());
            entry.RibbonBottom = LoomColors.ToHex(colors.EdgeColor.ToColor().Darken());

            entry.PriceColor = entry.RibbonBottom;

            // The user's own gift can be for sale too: it is worn without buying, which TDLib would refuse.
            if (!gift.OwnerId.IsUser(ClientService.Options.MyId))
            {
                entry.Resale = resale;
            }

            ReadPrice(entry);
            return entry;
        }

        private static void ReadPrice(GiftEntry entry)
        {
            if (entry.Resale?.Gift is UpgradedGift { ResaleParameters: GiftResaleParameters parameters } gift)
            {
                entry.Price = gift.UsesOnChainResale ? GiftHelper.FormatResaleGrams(gift, false) : parameters.StarCount.ToString("N0");
                entry.PriceIcon = gift.UsesOnChainResale ? "Gram14" : "Star14";
                entry.GramOnly = parameters.GramOnly;
                entry.Name = entry.Title + ", " + (GiftHelper.IsResaleInGrams(gift) ? GiftHelper.FormatResaleGrams(gift, false) + " " + Strings.GramCurrency : Locale.Declension(Strings.R.StarsCount, parameters.StarCount));
            }
            else
            {
                entry.Price = string.Empty;
                entry.GramOnly = false;
                entry.Name = entry.Title;
            }
        }

        private void PriceChanged(GiftEntry entry)
        {
            ReadPrice(entry);

            var index = Gifts.IndexOf(entry);
            if (index >= 0 && !_completed)
            {
                GiftsRowChanged(index);
            }
        }

        // Each tab has an entry of its own for the same gift.
        private void SetBought(long id)
        {
            foreach (var tab in new[] { _profile, _name })
            {
                foreach (var list in tab.Lists)
                {
                    foreach (var gift in list.Items)
                    {
                        if (gift.Id == id && gift.Resale != null)
                        {
                            gift.Resale = null;
                            PriceChanged(gift);
                        }
                    }
                }
            }
        }

        private static GiftEntry EntryOf(EmojiStatusTypeUpgradedGift gift)
        {
            // The title is the same for a whole collection; the number is only at the end of the unique name.
            var number = gift.GiftName.Substring(gift.GiftName.LastIndexOf('-') + 1);
            var name = int.TryParse(number, out int value) ? string.Format("{0} #{1:N0}", gift.GiftTitle, value) : gift.GiftTitle;

            return new GiftEntry(gift.UpgradedGiftId, name, string.Format("emoji:{0}:1", gift.ModelCustomEmojiId), gift.SymbolCustomEmojiId, gift.BackdropColors)
            {
                Status = gift
            };
        }

        private static long SymbolOf(UpgradedGift gift)
        {
            return gift.Symbol.Sticker.FullType is StickerFullTypeCustomEmoji symbol ? symbol.CustomEmojiId : 0;
        }

        private static EmojiStatusTypeUpgradedGift? StatusOf(UpgradedGift gift)
        {
            return gift.Model.Sticker.FullType is StickerFullTypeCustomEmoji model && gift.Symbol.Sticker.FullType is StickerFullTypeCustomEmoji symbol
                ? new EmojiStatusTypeUpgradedGift(gift.Id, gift.Title, gift.Name, model.CustomEmojiId, symbol.CustomEmojiId, gift.Backdrop.Colors)
                : null;
        }

        #endregion

        #region Apply

        // What is shown, which is what is worn until something else was chosen.
        private Style StyleOf(GiftTab tab)
        {
            if (!tab.IsTouched)
            {
                return tab.Worn;
            }
            else if (tab.Selected != null)
            {
                return new Style(0, 0, tab.IsName ? tab.Selected.ColorsId : tab.Selected.Id);
            }

            return tab.IsName ? new Style(_nameColor, _nameEmoji, 0) : new Style(_profileColor, _profileEmoji, 0);
        }

        private bool HasChanged(GiftTab tab) => StyleOf(tab) != tab.Worn;

        // Asks to apply or discard what was changed in either tab, and cancels the navigation meanwhile. Without
        // Premium nothing could be applied, so it isn't asked for.
        public override async void NavigatingFrom(NavigatingEventArgs args)
        {
            if (_completed || _saving || _discarded || _user == null || !IsPremium || (!HasChanged(_profile) && !HasChanged(_name)))
            {
                return;
            }

            args.Cancel = true;

            var confirm = await ShowPopupAsync(Strings.UserColorUnsavedMessage, Strings.UserColorUnsaved, Strings.ChatThemeSaveDialogDiscard, Strings.ChatThemeSaveDialogApply, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                _discarded = true;
                GoBack(args);
            }
            else if (confirm == ModalPopupResult.Secondary)
            {
                Continue(args, true);
            }
        }

        protected override void OnAction()
        {
            if (!IsPremium)
            {
                ToastPopup.ShowFeaturePromo(NavigationService, new PremiumFeatureAccentColor());
                return;
            }

            Continue(null, false);
        }

        // The button is the open tab's, and going back then asks about the other.
        private async void Continue(NavigatingEventArgs? args, bool both)
        {
            if (_saving || _user == null)
            {
                return;
            }

            _saving = true;
            Host?.ShowAction(true, false);

            var current = _current;
            var applied = await ApplyAsync(current);

            if (applied && both)
            {
                applied = await ApplyAsync(current == _profile ? _name : _profile);
            }

            _saving = false;
            Host?.ShowAction(true);

            if (applied)
            {
                GoBack(args);
                ShowToast(Strings.UserColorApplied, ToastPopupIcon.Success);
            }
        }

        private async Task<bool> ApplyAsync(GiftTab tab)
        {
            if (!HasChanged(tab))
            {
                return true;
            }

            // What was chosen when the button was pressed, whatever is chosen while it is bought.
            var style = StyleOf(tab);
            var selected = tab.Selected;

            var bought = await BuyAsync(selected);
            if (!bought)
            {
                return false;
            }

            if (tab.IsName)
            {
                var applied = await SendAsync(style.Gift != 0 ? new SetUpgradedGiftColors(style.Gift) : new SetAccentColor(style.Color, style.Emoji));
                if (!applied)
                {
                    return false;
                }
            }
            else if (selected?.Status != null)
            {
                var applied = await SendAsync(new SetEmojiStatus(new EmojiStatus(selected.Status, 0)));
                if (!applied)
                {
                    return false;
                }
            }
            else
            {
                var applied = await SendAsync(new SetProfileAccentColor(style.Color, style.Emoji));
                if (!applied)
                {
                    return false;
                }

                // The profile shows a gift worn as the status rather than the color.
                if (_user?.EmojiStatus?.Type is EmojiStatusTypeUpgradedGift)
                {
                    applied = await SendAsync(new SetEmojiStatus(null));
                    if (!applied)
                    {
                        return false;
                    }
                }
            }

            tab.Worn = style;
            return true;
        }

        private async Task<bool> SendAsync(Function function)
        {
            var response = await ClientService.SendAsync(function);
            if (response is Error error)
            {
                ShowToast(error);
                return false;
            }

            return true;
        }

        // True for what needs no buying.
        private async Task<bool> BuyAsync(GiftEntry? selected)
        {
            if (selected?.Resale is not GiftForResale resale)
            {
                return true;
            }

            var response = await TransferGiftPopup.BuyAsync(ClientService, NavigationService, resale.Gift, null, ClientService.MyId, string.Empty.AsFormattedText(), false);
            if (response is GiftResaleResultOk)
            {
                SetBought(selected.Id);
                return true;
            }

            // The seller may have raised the price while it was being bought.
            PriceChanged(selected);

            if (response is Error error)
            {
                ShowToast(error);
            }
            else if (response is ErrorStarsNeeded && resale.Gift.ResaleParameters is GiftResaleParameters parameters && !_completed)
            {
                NavigationService.ShowPopup(new BuyPopup(), BuyStarsArgs.ForChannel(parameters.StarCount, 0));
            }

            return false;
        }

        #endregion

        private sealed record PeerInfo(long Id, string Name, bool Fake, bool Scam, bool Verified, bool Premium, long EmojiStatus, long EmojiStatusColor, long BotVerification);

        // The gift takes the place of the color and the emoji, which are 0 with one.
        private sealed record Style(int Color, long Emoji, long Gift);

        private sealed record CollectionInfo(int Id, string Title, int Sticker);

        // One of the two parts of the page, with the user's own gifts first and then each collection's gifts for sale.
        private sealed class GiftTab
        {
            public GiftTab(bool isName)
            {
                IsName = isName;
                EmptyText = LoomMarkdown.Spans(isName ? Strings.Gift2PeerColorReplyEmptyTitle : Strings.Gift2PeerColorProfileEmptyTitle);
                Lists.Add(new GiftList(null));
                ReadCollections();
            }

            public bool IsName { get; }

            public IReadOnlyList<LoomSpan> EmptyText { get; }

            public List<GiftList> Lists { get; } = new();

            public IReadOnlyList<CollectionInfo> Collections { get; private set; } = Array.Empty<CollectionInfo>();

            public int Index { get; set; }

            public GiftList List => Lists[Index];

            public GiftEntry? Selected { get; set; }

            // What the account has, or was given here last.
            public Style Worn { get; set; } = new(0, 0, 0);

            // Once anything was chosen, the gift worn now is no longer selected when it is loaded.
            public bool IsTouched { get; set; }

            public void Add(AvailableGift gift) => Lists.Add(new GiftList(gift));

            public void ReadCollections()
            {
                var collections = new CollectionInfo[Lists.Count];

                for (int i = 0; i < collections.Length; i++)
                {
                    var gift = Lists[i].Collection;
                    collections[i] = new CollectionInfo(i, gift?.Title ?? Strings.Gift2TabMine, gift?.Gift.Sticker.StickerValue.Id ?? 0);
                }

                Collections = collections;
            }
        }

        private sealed class GiftList
        {
            public GiftList(AvailableGift? collection)
            {
                Collection = collection;
            }

            // Null for the user's own gifts.
            public AvailableGift? Collection { get; }

            public RangeObservableCollection<GiftEntry> Items { get; } = new();

            public HashSet<long> Ids { get; } = new();

            public string NextOffset { get; set; } = string.Empty;

            public bool HasMore { get; set; } = true;

            public bool IsLoading { get; set; }

            public bool IsLoaded { get; set; }

            public bool HasFailed { get; set; }
        }

        // What a row of the grid shows, written once: the engine reads a row many times.
        private sealed class GiftEntry
        {
            public GiftEntry(long id, string title, string sticker, long symbol, UpgradedGiftBackdropColors colors)
            {
                Id = id;
                Title = title;
                Name = title;
                Sticker = sticker;
                Symbol = symbol;
                Center = LoomColors.ToHex(colors.CenterColor.ToColor());
                Edge = LoomColors.ToHex(colors.EdgeColor.ToColor());
                SymbolColor = LoomColors.ToHex(colors.SymbolColor.ToColor());
            }

            public long Id { get; }

            public string Title { get; }

            // The title, and the price of a gift for sale.
            public string Name { get; set; }

            public string Sticker { get; }

            public long Symbol { get; }

            public string Center { get; }

            public string Edge { get; }

            public string SymbolColor { get; }

            public string Ribbon { get; set; } = string.Empty;

            public string RibbonTop { get; set; } = string.Empty;

            public string RibbonBottom { get; set; } = string.Empty;

            public string Price { get; set; } = string.Empty;

            public string PriceIcon { get; set; } = string.Empty;

            public string PriceColor { get; set; } = string.Empty;

            public bool GramOnly { get; set; }

            // The gift for sale, null for one the user has.
            public GiftForResale? Resale { get; set; }

            // What it is worn as in the profile, and in the name.
            public EmojiStatusTypeUpgradedGift? Status { get; set; }

            public UpgradedGiftColors? Colors { get; set; }

            public long ColorsId => Colors?.Id ?? Id;
        }
    }
}
