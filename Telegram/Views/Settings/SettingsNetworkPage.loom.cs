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
using Telegram.Controls;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsNetworkPage : LoomHostedPage
    {
        public SettingsNetworkPage()
        {
            ShowHeader = false;
            Title = Strings.NetworkUsage;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsNetworkView>();
    }

    [LoomPage("SettingsNetworkPage.loom")]
    public sealed partial class SettingsNetworkView : LoomPageBase
    {
        // Where the title rests in the page: the ring's 16 above it and its 200, less the 20 the title moves up under it.
        private const double TitleRest = 196;

        private IList<StorageChartItem>? _items;
        private IReadOnlyList<NetworkUsage> _usages = Array.Empty<NetworkUsage>();
        private IReadOnlyList<LoomSpan> _info = Array.Empty<LoomSpan>();
        private long _sentBytes;
        private long _receivedBytes;

        // The page keeps its rows when it is left, but the ring starts from its spinner again, as its numbers are asked for again.
        private bool _isRingLoaded;

        private double _scrolled;
        private double _progress;

        public SettingsNetworkView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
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
            return ReadAsync();
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            if (!suspending)
            {
                _isRingLoaded = false;
            }
        }

        private async Task ReadAsync()
        {
            var response = await ClientService.SendAsync(new GetNetworkStatistics(false));
            if (response is NetworkStatistics statistics)
            {
                Read(statistics);
            }
        }

        private void Read(NetworkStatistics statistics)
        {
            var totalSent = 0L;
            var totalReceived = 0L;

            StorageChartItem? photo = null;
            StorageChartItem? video = null;
            StorageChartItem? document = null;
            StorageChartItem? audio = null;
            StorageChartItem? voice = null;
            StorageChartItem? local = null;

            foreach (var entry in statistics.Entries)
            {
                if (entry is NetworkStatisticsEntryFile file)
                {
                    switch (file.FileType)
                    {
                        case FileTypePhoto:
                            photo = new StorageChartItem(file);
                            break;
                        case FileTypeVideo:
                        case FileTypeAnimation:
                            video = video?.Add(file) ?? new StorageChartItem(file);
                            break;
                        case FileTypeDocument:
                            document = new StorageChartItem(file);
                            break;
                        case FileTypeAudio:
                            audio = new StorageChartItem(file);
                            break;
                        case FileTypeVideoNote:
                        case FileTypeVoiceNote:
                            voice = voice?.Add(file) ?? new StorageChartItem(file);
                            break;
                        default:
                            local = local?.Add(file) ?? new StorageChartItem(file);
                            break;
                    }

                    totalSent += file.SentBytes;
                    totalReceived += file.ReceivedBytes;
                }
            }

            var items = new[]
            {
                photo ?? new StorageChartItem(new FileTypePhoto()),
                video ?? new StorageChartItem(new FileTypeVideo()),
                document ?? new StorageChartItem(new FileTypeDocument()),
                audio ?? new StorageChartItem(new FileTypeAudio()),
                voice ?? new StorageChartItem(new FileTypeVoiceNote()),
                local ?? new StorageChartItem(new FileTypeUnknown())
            };

            _items = items.OrderByDescending(x => x.TotalBytes).ToList();
            _usages = _items.Select(x => UsageOf(Array.IndexOf(items, x), x)).ToList();
            _info = InfoOf(Converters.Formatter.ToLocalTime(statistics.SinceDate), totalSent + totalReceived);
            _sentBytes = totalSent;
            _receivedBytes = totalReceived;
            _isRingLoaded = true;

            RaisePropertyChanged(nameof(Usages));
            RaisePropertyChanged(nameof(Amount));
            RaisePropertyChanged(nameof(Unit));
            RaisePropertyChanged(nameof(IsUsed));
            RaisePropertyChanged(nameof(Received));
            RaisePropertyChanged(nameof(Sent));
            RaisePropertyChanged(nameof(Info));

            RefreshRing();
        }

        private static IReadOnlyList<LoomSpan> InfoOf(DateTime sinceDate, long totalBytes)
        {
            var format = totalBytes == 0
                ? Strings.NoNetworkUsageSince
                : Strings.YourNetworkUsageSince;

            return LoomMarkdown.Spans(string.Format(format, Converters.Formatter.DateAt(sinceDate)));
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

        #endregion

        #region Usage

        // Id is the row's place in the page's expanded, which stays its own when the order changes.
        private sealed record NetworkUsage(int Id, string Name, string Icon, string Tint, string Total, string Received, string Sent);

        private static NetworkUsage UsageOf(int id, StorageChartItem item)
        {
            return new NetworkUsage(
                id,
                item.Name,
                item.Glyph,
                LoomColors.ToHex(item.Stroke),
                FileSizeConverter.Convert(item.TotalBytes, true),
                FileSizeConverter.Convert(item.ReceivedBytes, true),
                FileSizeConverter.Convert(item.SentBytes, true));
        }

        private IReadOnlyList<NetworkUsage> Usages => _usages;

        private IReadOnlyList<LoomSpan> Info => _info;

        private long TotalBytes => _sentBytes + _receivedBytes;

        private bool IsUsed => _isRingLoaded && TotalBytes > 0;

        private string Amount => FileSizeConverter.Convert(TotalBytes, true).Split(' ')[0];

        private string Unit => FileSizeConverter.Convert(TotalBytes, true).Split(' ')[1];

        private string Received => FileSizeConverter.Convert(_receivedBytes, true);

        private string Sent => FileSizeConverter.Convert(_sentBytes, true);

        protected override IList<StorageChartItem>? GetRingItems() => _isRingLoaded ? _items : null;

        #endregion

        private async void Reset()
        {
            var confirm = await ShowPopupAsync(Strings.ResetStatisticsAlert, Strings.ResetStatisticsAlertTitle, Strings.Reset, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                await ClientService.SendAsync(new ResetNetworkStatistics());

                if (IsOpen)
                {
                    Collapse();
                }

                await ReadAsync();
            }
        }
    }
}
