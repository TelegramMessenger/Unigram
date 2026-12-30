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
using Telegram.Common;
using Telegram.Common.Widgets;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsStoragePage : LoomHostedPage
    {
        public SettingsStoragePage()
        {
            ShowHeader = false;
            Title = Strings.StorageUsage;

            var more = new MoreButton
            {
                CornerRadius = new CornerRadius(20)
            };

            more.Click += OnMoreClick;
            UseStickyChrome(more);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsStorageView>();

        private void OnMoreClick(object sender, RoutedEventArgs e)
        {
            if (DataContext is SettingsStorageView view && sender is FrameworkElement element)
            {
                view.ShowMore(element);
            }
        }
    }

    [LoomPage("SettingsStoragePage.loom")]
    public sealed partial class SettingsStorageView : LoomPageBase
    {
        // Where the title rests in the page: the ring's 16 above it and its 200, less the 20 the title moves up under it.
        private const double TitleRest = 196;

        // The four biggest categories keep a row of their own and the rest are folded into one
        // "Other" - but only from six up, because at five the fold would trade one row for one row.
        private const int MaxNotCollapsed = 4;

        // The fold's id. The categories' are their places in ReadCategories, from 0.
        private const int OtherId = -1;

        private static readonly int[] _keepMediaDays = { 3, 7, 30, 0 };

        private readonly IStorageService _storageService;

        private readonly IReadOnlyList<LoomSpan> _keepMediaInfo = LoomMarkdown.Spans(Strings.KeepMediaInfoPart);
        private readonly string[] _keepMediaTitles =
        {
            Locale.Declension(Strings.R.Days, 3),
            Locale.Declension(Strings.R.Weeks, 1),
            Locale.Declension(Strings.R.Months, 1),
            Strings.KeepMediaForever
        };

        // Every category by its id, null where there is nothing of it.
        private StorageChartItem?[] _byId = Array.Empty<StorageChartItem?>();

        // Every category, in the order the ring uses them, with nothing folded. This is what a clear
        // operates on and what the totals are counted from. Null until the first statistics are in.
        private List<StorageChartItem>? _sections;

        // The rows: at most the four biggest and then the fold.
        private List<StorageChartItem> _rows = new();

        // The fold, or null when there was nothing to fold.
        private StorageChartItem? _other;

        private IReadOnlyList<StorageStatisticsByChat> _byChat = Array.Empty<StorageStatisticsByChat>();
        private IReadOnlyList<StorageChat> _chats = Array.Empty<StorageChat>();

        private StorageStatisticsFast? _statisticsFast;
        private DiskSpace _diskSpace;
        private long _totalBytes;

        // False while the numbers are asked for, or something is being cleared. The rows stay meanwhile.
        private bool _isLoaded;

        // Only the last request's answer is shown.
        private int _request;

        private int _shaken;
        private int _shakes;

        private double _scrolled;
        private double _progress;

        public SettingsStorageView(IClientService clientService, ISettingsService settingsService, IStorageService storageService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _storageService = storageService;
        }

        protected override bool StaysLoaded => true;

        protected override void OnOpened()
        {
            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            ReadDatabase();
            Read();

            return Task.CompletedTask;
        }

        private async void ReadDatabase()
        {
            var response = await ClientService.SendAsync(new GetStorageStatisticsFast());
            if (response is StorageStatisticsFast statistics)
            {
                _statisticsFast = statistics;
            }
        }

        private async void Read()
        {
            var request = BeginLoading();

            var response = await ClientService.SendAsync(new GetStorageStatistics(25));
            await EndLoadingAsync(request, response as StorageStatistics);
        }

        private int BeginLoading()
        {
            _isLoaded = false;
            RaiseLoaded();

            return ++_request;
        }

        // Without statistics the request has failed, and the numbers are the ones of before.
        private async Task EndLoadingAsync(int request, StorageStatistics? statistics)
        {
            var diskSpace = await GetDiskSpaceAsync();
            if (request != _request)
            {
                return;
            }

            if (statistics != null)
            {
                _diskSpace = diskSpace;

                ReadCategories(statistics);
                ReadChats();

                _totalBytes = SelectedBytes;
            }

            _isLoaded = _sections != null;

            RaiseCategories();
            RaisePropertyChanged(nameof(HasCategories));
            RaisePropertyChanged(nameof(OtherExpanded));
            RaisePropertyChanged(nameof(HasChats));
            RaisePropertyChanged(nameof(Chats));
            RaiseLoaded();
        }

        private void RaiseLoaded()
        {
            RaisePropertyChanged(nameof(Info));
            RaisePropertyChanged(nameof(IsUsed));
            RaisePropertyChanged(nameof(CanClear));

            RefreshRing();
        }

        private void RaiseCategories()
        {
            RaisePropertyChanged(nameof(Categories));
            RaisePropertyChanged(nameof(Other));
            RaisePropertyChanged(nameof(OtherCategories));
            RaisePropertyChanged(nameof(SelectedSize));
            RaisePropertyChanged(nameof(Amount));
            RaisePropertyChanged(nameof(Unit));
        }

        private async Task<DiskSpace> GetDiskSpaceAsync()
        {
            try
            {
                return await _storageService.GetDiskSpaceAsync();
            }
            catch
            {
                return default;
            }
        }

        private void ReadCategories(StorageStatistics statistics)
        {
            StorageChartItem? photo = null;
            StorageChartItem? video = null;
            StorageChartItem? document = null;
            StorageChartItem? audio = null;
            StorageChartItem? voice = null;
            StorageChartItem? stickers = null;
            StorageChartItem? stories = null;
            StorageChartItem? local = null;

            var byChat = new List<StorageStatisticsByChat>(statistics.ByChat.Count);

            foreach (var chat in statistics.ByChat)
            {
                var byFileType = new MutableVector<StorageStatisticsByFileType>(chat.ByFileType.Count);

                foreach (var fileType in chat.ByFileType)
                {
                    switch (fileType.FileType)
                    {
                        // Neither shown nor cleared.
                        case FileTypeProfilePhoto:
                        case FileTypeWallpaper:
                            chat.Count -= fileType.Count;
                            chat.Size -= fileType.Size;
                            continue;
                        case FileTypePhoto:
                            photo = photo?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                        case FileTypeVideo:
                        case FileTypeAnimation:
                            video = video?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                        case FileTypeDocument:
                            document = document?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                        case FileTypeAudio:
                            audio = audio?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                        case FileTypeVideoNote:
                        case FileTypeVoiceNote:
                            voice = voice?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                        case FileTypeSticker:
                            stickers = stickers?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                        case FileTypePhotoStory:
                        case FileTypeVideoStory:
                            stories = stories?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                        default:
                            local = local?.Add(fileType) ?? new StorageChartItem(fileType);
                            break;
                    }

                    byFileType.Add(fileType);
                }

                chat.ByFileType = byFileType;

                // The one without an id is every other chat together, which can't be cleared by itself.
                if (chat.ChatId != 0 && byFileType.Count > 0)
                {
                    byChat.Add(chat);
                }
            }

            _byChat = byChat;
            _byId = new[] { photo, video, document, audio, voice, stickers, stories, local };
            _sections = _byId.OfType<StorageChartItem>().OrderByDescending(x => x.TotalBytes).ToList();

            if (_sections.Count > MaxNotCollapsed + 1)
            {
                _other = new StorageChartItem(_sections.GetRange(MaxNotCollapsed, _sections.Count - MaxNotCollapsed));
                _rows = _sections.GetRange(0, MaxNotCollapsed);
                _rows.Add(_other);
            }
            else
            {
                _other = null;
                _rows = _sections;
            }
        }

        private void ReadChats()
        {
            var chats = new List<StorageChat>(_byChat.Count);

            foreach (var chat in _byChat)
            {
                var peer = LoomPeer.Of(ClientService, new MessageSenderChat(chat.ChatId));

                chats.Add(new StorageChat(
                    chat.ChatId,
                    peer.Chat == null ? "Other Chats" : peer.Name,
                    FileSizeConverter.Convert(chat.Size, true),
                    peer.Fake,
                    peer.Scam,
                    peer.Verified,
                    peer.Premium,
                    peer.EmojiStatus,
                    peer.EmojiStatusColor,
                    peer.BotVerification));
            }

            _chats = chats;
        }

        #region Title

        private double Rest => TitleRest;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame the list moves, so the back button follows the same value as the title.
        private double Scrolled
        {
            get => _scrolled;
            set
            {
                _scrolled = value;

                var progress = Math.Clamp((value - TitleRest) / StickyHeader.CollapseRange, 0, 1);
                if (progress != _progress)
                {
                    _progress = progress;
                    Host?.Collapse(progress);
                }
            }
        }

        private IReadOnlyList<LoomSpan> Info
        {
            get
            {
                if (!_isLoaded)
                {
                    return LoomMarkdown.Spans(Strings.StorageUsageCalculating);
                }

                var percent = _diskSpace.Capacity == 0 ? 0 : (float)_totalBytes / _diskSpace.Capacity;
                var format = percent < 0.01f
                    ? Strings.StorageUsageTelegramLess
                    : Strings.StorageUsageTelegram;

                return LoomMarkdown.Spans(string.Format(format, Converters.Formatter.Percent(percent)));
            }
        }

        #endregion

        #region Categories

        private sealed record StorageCategory(int Id, string Name, string Size, string Tint, bool Selected, bool Mixed);

        private StorageCategory CategoryOf(StorageChartItem item)
        {
            return new StorageCategory(
                item == _other ? OtherId : Array.IndexOf(_byId, item),
                item.Name,
                FileSizeConverter.Convert(item.TotalBytes, true),
                LoomColors.ToHex(item.Stroke),
                item.CheckState is true,
                item.CheckState is null);
        }

        private bool HasCategories => _sections != null;

        private IReadOnlyList<StorageCategory> Categories => _rows.Where(x => x != _other).Select(CategoryOf).ToList();

        private StorageCategory? Other => _other != null ? CategoryOf(_other) : null;

        private IReadOnlyList<StorageCategory> OtherCategories => _other != null ? _other.Children.Select(CategoryOf).ToList() : Array.Empty<StorageCategory>();

        // Opening the fold splits its part of the ring into the categories it stands for.
        private bool OtherExpanded
        {
            get => _other is { IsExpanded: true };
            set
            {
                if (_other != null && _other.IsExpanded != value)
                {
                    _other.IsExpanded = value;
                    RefreshRing();
                }
            }
        }

        private int Shaken => _shaken;

        private int Shakes => _shakes;

        private void Toggle(long id)
        {
            var item = id == OtherId ? _other : _byId[id];
            if (item == null)
            {
                return;
            }

            if (ToggleVisibility(item))
            {
                RaiseCategories();
                RefreshRing();
            }
            else
            {
                _shaken = (int)id;
                _shakes++;

                RaisePropertyChanged(nameof(Shaken));
                RaisePropertyChanged(nameof(Shakes));
            }
        }

        // The ring has to keep something in it, so the last checked category cannot be unchecked.
        // False says that is what was asked for, which is the caller's cue to shake instead.
        private bool ToggleVisibility(StorageChartItem item)
        {
            var visible = !item.IsVisible;
            var folded = item.Children;

            if (!visible && _sections?.Any(x => x.IsVisible && x != item && folded?.Contains(x) is not true) is not true)
            {
                return false;
            }

            item.IsVisible = visible;

            if (folded != null)
            {
                foreach (var child in folded)
                {
                    child.IsVisible = visible;
                }

                item.UpdateCheckState();
            }
            else if (_other != null && _other.Children.Contains(item))
            {
                _other.UpdateCheckState();
            }

            return true;
        }

        private long SelectedBytes => _sections?.Where(x => x.IsVisible).Sum(x => x.TotalBytes) ?? 0;

        private string SelectedSize => FileSizeConverter.Convert(SelectedBytes, true);

        private bool IsUsed => _isLoaded && SelectedBytes > 0;

        private string Amount => SelectedSize.Split(' ')[0];

        private string Unit => SelectedSize.Split(' ')[1];

        private bool CanClear => _isLoaded;

        // The ring is a partition, so it carries either the fold or its contents, never both.
        // The order survives that - the fold sits where its largest child does - so every frame of
        // the blend is still a partition.
        protected override IList<StorageChartItem>? GetRingItems() => !_isLoaded ? null : OtherExpanded ? _sections : _rows;

        #endregion

        #region Keep media

        private IReadOnlyList<string> KeepMediaTitles => _keepMediaTitles;

        private IReadOnlyList<LoomSpan> KeepMediaInfo => _keepMediaInfo;

        private double KeepMedia
        {
            get
            {
                var days = ClientService.Options.UseStorageOptimizer
                    ? (int)ClientService.Options.StorageMaxTimeFromLastAccess / 60 / 60 / 24
                    : 0;

                var index = Array.IndexOf(_keepMediaDays, Math.Clamp(days, 0, 30));
                return index < 0 ? _keepMediaDays.Length - 1 : index;
            }
            set
            {
                var days = _keepMediaDays[(int)Math.Round(value)];

                ClientService.Options.StorageMaxTimeFromLastAccess =
                    AppSettings.Diagnostics.StorageMaxTimeFromLastAccess = days * 60 * 60 * 24;
                ClientService.Options.UseStorageOptimizer =
                    AppSettings.Diagnostics.UseStorageOptimizer = days > 0;
            }
        }

        #endregion

        #region Chats

        private sealed record StorageChat(long Id, string Name, string Size, bool Fake, bool Scam, bool Verified, bool Premium, long EmojiStatus, long EmojiStatusColor, long BotVerification);

        private bool HasChats => _sections != null;

        private IReadOnlyList<StorageChat> Chats => _chats;

        #endregion

        private async void ClearCache()
        {
            var confirm = await ShowPopupAsync(Strings.StorageUsageInfo, Strings.ClearCache, Strings.ClearCache, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary || _sections == null)
            {
                return;
            }

            var types = _sections.Where(x => x.IsVisible).SelectMany(x => x.Types).ToVector();
            if (types.Empty())
            {
                return;
            }

            var request = BeginLoading();
            var response = await ClientService.SendAsync(new OptimizeStorage(long.MaxValue, 0, int.MaxValue, 0, types, Array.Empty<long>(), Array.Empty<long>(), false, 25));

            // Widgets' Web Storage goes too (widget-sandbox docs/sdk-v1.md §5.4).
            var store = WidgetStore.For(ClientService.SessionId);
            await Task.Run(store.Clear);

            await EndLoadingAsync(request, response as StorageStatistics);
        }

        private async void ClearChat(long id)
        {
            var chat = _byChat.FirstOrDefault(x => x.ChatId == id);
            if (chat == null)
            {
                return;
            }

            var popup = new SettingsStorageOptimizationPage(ClientService, chat);

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var types = popup.SelectedItems;
            if (types == null || types.Empty())
            {
                return;
            }

            var request = BeginLoading();
            var response = await ClientService.SendAsync(new OptimizeStorage(long.MaxValue, 0, int.MaxValue, 0, types, new[] { id }, Array.Empty<long>(), false, 25));

            await EndLoadingAsync(request, response as StorageStatistics);
        }

        public void ShowMore(FrameworkElement element)
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ClearDatabase, _statisticsFast == null ? Strings.Loading : Strings.ClearLocalDatabase, Icons.Delete, destructive: true);
            flyout.ShowAt(element, FlyoutPlacementMode.BottomEdgeAlignedRight);
        }

        private async void ClearDatabase()
        {
            if (_statisticsFast == null)
            {
                return;
            }

            var size = string.Format(Strings.LocalDatabaseClearText2, FileSizeConverter.Convert(_statisticsFast.DatabaseSize, true));

            var confirm = await ShowPopupAsync(Strings.LocalDatabaseClearText + "\n\n" + size + "\n\n" + Strings.LocalDatabaseClearText3, Strings.LocalDatabaseClearTextTitle, Strings.CacheClear, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            ClientService.Delete(true);
        }
    }
}
