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
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Settings
{
    public enum StickersType
    {
        Installed,
        Archived,
        Trending,
        Masks,
        MasksArchived,
        Emoji,
        EmojiArchived
    }
}

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsStickersPage : LoomHostedPage
    {
        public SettingsStickersPage()
        {
            NavigationMode = HostedNavigationMode.RootWhenParameterless;
        }

        // The view has its type by now: it is navigated to before its host.
        protected override void OnNavigatedTo(Telegram.Navigation.Services.NavigatedEventArgs e)
        {
            Title = (DataContext as SettingsStickersView)?.Title;
            base.OnNavigatedTo(e);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsStickersView>();
    }

    [LoomPage("SettingsStickersPage.loom")]
    public sealed partial class SettingsStickersView : LoomPageBase, IHandle
    {
        private const int PageSize = 20;

        private static readonly string[] _emojiStyleIcons = { "\U0001F603", "\U0001F604", "\U0001F601", "\U0001F607", "\U0001F60E", "\U0001F913", "\U0001F929", "\U0001F973", "\U0001F920" };

        private static readonly string[] _emojiStyles = { "apple", "microsoft" };

        private readonly DiffObservableCollection<StickerSetInfo> _sets = new(new DiffHandler<StickerSetInfo>((x, y) => x.Id == y.Id));
        private readonly string _emojiStyleIcon = _emojiStyleIcons[new Random().Next(_emojiStyleIcons.Length)];

        private StickersType _type;
        private int _featured;
        private int _archived;

        // What the next page starts after: how many trending sets came, or the last archived set's id.
        private long _offset;
        private bool _hasMore;
        private bool _loading;

        private int _version;

        public SettingsStickersView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateInstalledStickerSets>(this, Handle)
                .Subscribe<UpdateTrendingStickerSets>(Handle)
                .Subscribe<UpdateRecentStickers>(Handle);
        }

        protected override bool StaysLoaded => true;

        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            return Reorders ? OnNavigatedToAsync(parameter, mode, state) : Task.CompletedTask;
        }

        // The app's own links pass the type itself, and the page and the settings search its number.
        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _type = parameter switch
            {
                StickersType type => type,
                int number => (StickersType)number,
                _ => StickersType.Installed
            };

            if (Reorders)
            {
                ReadSets();
                ReadArchived();

                if (_type == StickersType.Installed)
                {
                    ReadFeatured();
                }
            }
            else
            {
                _hasMore = true;
            }

            return Task.CompletedTask;
        }

        public string Title => _type switch
        {
            StickersType.Archived => Strings.ArchivedStickers,
            StickersType.Trending => Strings.FeaturedStickers,
            StickersType.Masks => Strings.Masks,
            StickersType.MasksArchived => Strings.ArchivedMasks,
            StickersType.Emoji => Strings.Emoji,
            StickersType.EmojiArchived => Strings.ArchivedEmojiPacks,
            _ => Strings.StickersName
        };

        private StickerType StickerType => _type switch
        {
            StickersType.Masks or StickersType.MasksArchived => new StickerTypeMask(),
            StickersType.Emoji or StickersType.EmojiArchived => new StickerTypeCustomEmoji(),
            _ => new StickerTypeRegular()
        };

        private string Kind => _type switch
        {
            StickersType.Installed => "installed",
            StickersType.Masks => "masks",
            StickersType.Emoji => "emoji",
            _ => string.Empty
        };

        private string Info => _type switch
        {
            StickersType.Masks => Strings.MasksInfo,
            StickersType.Trending => Strings.FeaturedStickersInfo,
            StickersType.Archived => Strings.ArchivedStickersInfo,
            StickersType.MasksArchived => Strings.ArchivedMasksInfo,
            StickersType.EmojiArchived => Strings.ArchivedEmojiInfo,
            _ => string.Empty
        };

        private bool Reorders => _type is StickersType.Installed or StickersType.Masks or StickersType.Emoji;

        private DiffObservableCollection<StickerSetInfo> Sets => _sets;

        private void Write(StickerSetInfo stickerSet, ref StickerSetRow row)
        {
            row.Id = stickerSet.Id;
            row.Title = stickerSet.Title;
            row.Stickers = Locale.Declension(Strings.R.Stickers, stickerSet.Size);
        }

        protected override StickerSetInfo? GetStickerSet(long id) => Find(id);

        private bool HasMore => _hasMore;

        private bool Loading => _loading;

        private int Featured
        {
            get => _featured;
            set => Set(ref _featured, value);
        }

        private int Archived
        {
            get => _archived;
            set => Set(ref _archived, value);
        }

        private int SuggestStickers
        {
            get => (int)AppSettings.Stickers.SuggestionMode;
            set
            {
                if (value is >= (int)StickersSuggestionMode.All and <= (int)StickersSuggestionMode.None)
                {
                    AppSettings.Stickers.SuggestionMode = (StickersSuggestionMode)value;
                }
            }
        }

        private bool LargeEmoji
        {
            get => !ClientService.Options.DisableAnimatedEmoji;
            set => ClientService.Options.DisableAnimatedEmoji = !value;
        }

        private bool DynamicPackOrder
        {
            get => AppSettings.Stickers.DynamicPackOrder;
            set => AppSettings.Stickers.DynamicPackOrder = value;
        }

        private int EmojiStyle
        {
            get => Array.IndexOf(_emojiStyles, AppSettings.Appearance.EmojiSet);
            set
            {
                if (value >= 0 && value < _emojiStyles.Length && AppSettings.Appearance.EmojiSet != _emojiStyles[value])
                {
                    AppSettings.Appearance.EmojiSet = _emojiStyles[value];
                    NightModeService.Current.Update(true, updateEmojiSet: true);
                }
            }
        }

        private string EmojiStyleIcon => _emojiStyleIcon;

        private bool SuggestCustomEmoji
        {
            get => AppSettings.Stickers.SuggestCustomEmoji;
            set => AppSettings.Stickers.SuggestCustomEmoji = value;
        }

        public void Handle(UpdateInstalledStickerSets update)
        {
            if (Reorders && StickerType.GetType() == update.StickerType.GetType())
            {
                BeginOnUIThread(ReadSets);
            }
        }

        public void Handle(UpdateTrendingStickerSets update)
        {
            if (_type == StickersType.Installed && update.StickerType is StickerTypeRegular)
            {
                BeginOnUIThread(() => Featured = update.StickerSets.TotalCount);
            }
        }

        public void Handle(UpdateRecentStickers update)
        {
            if (_type is StickersType.Installed or StickersType.Masks && update.IsAttached == (_type == StickersType.Masks))
            {
                BeginOnUIThread(ReadSets);
            }
        }

        // Only the last read counts: one asked for before a row was dropped has the old order.
        private async void ReadSets()
        {
            var version = ++_version;
            var items = new List<StickerSetInfo>();

            if (_type is StickersType.Installed or StickersType.Masks)
            {
                var recent = await ClientService.SendAsync(new GetRecentStickers(_type == StickersType.Masks));
                if (recent is Stickers stickers && stickers.StickersValue.Count > 0)
                {
                    items.Add(new StickerSetInfo(0, Strings.RecentStickers, "tg/recentlyUsed", null, null, false, false, false, false, StickerType, false, false, false, stickers.StickersValue.Count, stickers.StickersValue));
                }
            }

            var response = await ClientService.SendAsync(new GetInstalledStickerSets(StickerType));
            if (response is Td.Api.StickerSets installed && version == _version)
            {
                items.AddRange(installed.Sets);
                _sets.ReplaceDiff(items);

                // The diff keeps the old object of a set that stays.
                for (int i = 0; i < items.Count && i < _sets.Count; i++)
                {
                    if (_sets[i].Id == items[i].Id && IsChanged(_sets[i], items[i]))
                    {
                        _sets[i] = items[i];
                        RefreshStickerSet(items[i].Id);
                    }
                }
            }
        }

        private static bool IsChanged(StickerSetInfo x, StickerSetInfo y)
        {
            return x.Title != y.Title || x.Size != y.Size || PictureOf(x) != PictureOf(y);
        }

        private static int PictureOf(StickerSetInfo stickerSet)
        {
            if (stickerSet.Thumbnail != null)
            {
                return stickerSet.Thumbnail.File.Id;
            }

            return stickerSet.Covers?.Count > 0 ? stickerSet.Covers[0].StickerValue.Id : 0;
        }

        private async void ReadArchived()
        {
            var response = await ClientService.SendAsync(new GetArchivedStickerSets(StickerType, 0, 1));
            if (response is Td.Api.StickerSets stickerSets)
            {
                Archived = stickerSets.TotalCount;
            }
        }

        private async void ReadFeatured()
        {
            var response = await ClientService.SendAsync(new GetTrendingStickerSets(StickerType, 0, 1));
            if (response is TrendingStickerSets stickerSets)
            {
                Featured = stickerSets.TotalCount;
            }
        }

        private async void LoadSets()
        {
            if (_loading || !_hasMore)
            {
                return;
            }

            _loading = true;
            Update(nameof(Loading));

            IReadOnlyList<StickerSetInfo>? items = null;

            if (_type == StickersType.Trending)
            {
                var response = await ClientService.SendAsync(new GetTrendingStickerSets(StickerType, (int)_offset, PageSize));
                if (response is TrendingStickerSets trending)
                {
                    items = trending.Sets;
                    _offset += items.Count;
                }
            }
            else
            {
                var response = await ClientService.SendAsync(new GetArchivedStickerSets(StickerType, _offset, PageSize));
                if (response is Td.Api.StickerSets archived && archived.Sets.Count > 0)
                {
                    items = archived.Sets;
                    _offset = items[items.Count - 1].Id;
                }
            }

            if (items != null)
            {
                foreach (var stickerSet in items)
                {
                    // The server's list can move between two pages, and a key can't repeat.
                    if (Find(stickerSet.Id) == null)
                    {
                        _sets.Add(stickerSet);
                    }
                }
            }

            _loading = false;
            _hasMore = items?.Count > 0;
            Update(nameof(Loading));
            Update(nameof(HasMore));
        }

        private StickerSetInfo? Find(long id)
        {
            foreach (var stickerSet in _sets)
            {
                if (stickerSet.Id == id)
                {
                    return stickerSet;
                }
            }

            return null;
        }

        // The page takes the drop from this one change, so it has to come before any other update.
        private void Move(long id, long? before)
        {
            var (from, to) = PlacesOf(_sets, x => x.Id == id, before == null ? null : x => x.Id == before);

            if (!Reorders || from < 0 || to < 0 || from >= _sets.Count || to >= _sets.Count)
            {
                return;
            }

            _sets.Move(from, to);

            DynamicPackOrder = false;
            RaisePropertyChanged(nameof(DynamicPackOrder));

            ClientService.Send(new ReorderInstalledStickerSets(StickerType, _sets.Where(x => x.Id != 0).Select(x => x.Id).ToVector()));
            ReadSets();
        }

        private async void Open(long id)
        {
            if (id != 0)
            {
                await StickersPopup.ShowAsync(NavigationService, id);
                return;
            }

            var confirm = await ShowPopupAsync(Strings.ClearRecentStickersAlertMessage, Strings.ClearRecentStickersAlertTitle, Strings.OK, Strings.Cancel);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var recent = Find(0);
            if (recent != null)
            {
                _sets.Remove(recent);
            }

            ClientService.Send(new ClearRecentStickers(_type == StickersType.Masks));
        }

        private void Menu(long id, double x, double y)
        {
            var stickerSet = Find(id);
            if (stickerSet == null || stickerSet.Id == 0 || !Reorders)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Archive, stickerSet, Strings.StickersHide, Icons.Archive);

            if (!stickerSet.IsOfficial)
            {
                flyout.CreateFlyoutItem(Remove, stickerSet, Strings.StickersRemove, Icons.Delete, destructive: true);
            }

            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private async void Archive(StickerSetInfo stickerSet)
        {
            await ClientService.SendAsync(new ChangeStickerSet(stickerSet.Id, false, true));
            ReadArchived();
        }

        private void Remove(StickerSetInfo stickerSet)
        {
            ClientService.Send(new ChangeStickerSet(stickerSet.Id, false, false));
        }

        private void OpenFeatured() => Navigate(StickersType.Trending);

        private void OpenEmoji() => Navigate(StickersType.Emoji);

        private void OpenArchived()
        {
            Navigate(_type switch
            {
                StickersType.Masks => StickersType.MasksArchived,
                StickersType.Emoji => StickersType.EmojiArchived,
                _ => StickersType.Archived
            });
        }

        private void Navigate(StickersType type)
        {
            NavigationService.Navigate(typeof(SettingsStickersPage), (int)type);
        }
    }
}
