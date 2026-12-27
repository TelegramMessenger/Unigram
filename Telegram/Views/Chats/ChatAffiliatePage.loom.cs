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
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Stars.Popups;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Chats
{
    public sealed partial class ChatAffiliatePage : LoomHostedPage
    {
        public ChatAffiliatePage()
        {
            ShowHeader = false;
            NavigationMode = HostedNavigationMode.Root;
            Title = Strings.ChannelAffiliateProgramTitle;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<ChatAffiliateView>();
    }

    [LoomPage("ChatAffiliatePage.loom")]
    public sealed partial class ChatAffiliateView : LoomPageBase, IHandle, IDiffHandler<ConnectedAffiliateProgram>, IDiffHandler<FoundAffiliateProgram>
    {
        // Where the title rests in the page: the height the figure takes above it.
        private const double TitleRest = 136;

        private const int PageSize = 20;

        private readonly DiffObservableCollection<ConnectedAffiliateProgram> _programs;
        private readonly DiffObservableCollection<FoundAffiliateProgram> _foundPrograms;
        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.ChannelAffiliateProgramText);

        private LoomPeers? _programPeers;
        private LoomPeers? _foundProgramPeers;

        private AffiliateType? _affiliateType;
        private AffiliateProgramSortOrder _sortOrder = new AffiliateProgramSortOrderProfitability();

        // Null once a list has no more. The connected programs load first, as they are first on the page.
        private string? _nextOffset;
        private string? _nextFoundOffset;
        private bool _loading;
        private int _loadedPages;

        // Raised by a reload, so an answer asked for before it is dropped.
        private int _version;

        private double _scrolled;
        private double _progress;

        public ChatAffiliateView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _programs = new DiffObservableCollection<ConnectedAffiliateProgram>(this);
            _foundPrograms = new DiffObservableCollection<FoundAffiliateProgram>(this);
        }

        private IReadOnlyList<LoomSpan> Info => _info;

        private DiffObservableCollection<ConnectedAffiliateProgram> Programs => _programs;

        private DiffObservableCollection<FoundAffiliateProgram> FoundPrograms => _foundPrograms;

        private string SortTitle => _sortOrder switch
        {
            AffiliateProgramSortOrderCreationDate => Strings.ChannelAffiliateProgramProgramsSortDate,
            AffiliateProgramSortOrderRevenue => Strings.ChannelAffiliateProgramProgramsSortRevenue,
            _ => Strings.ChannelAffiliateProgramProgramsSortProfitability
        };

        private bool HasMore => _nextOffset != null || _nextFoundOffset != null;

        private bool Loading => _loading;

        // A page may add no row, so the rows can't tell the engine that it has loaded.
        private int LoadedPages => _loadedPages;

        private double Rest => TitleRest;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame it moves, so the back button follows the same value as the title.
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

        #region Rows

        private void Write(ConnectedAffiliateProgram program, ref ProgramRow row)
        {
            var peer = LoomPeer.Of(ClientService, program);
            row.Url = program.Url;
            row.UserId = peer.UserId;
            row.Name = peer.Name;
            row.Subtitle = GetSubtitle(program.Parameters);
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        private void Write(FoundAffiliateProgram program, ref FoundProgramRow row)
        {
            var peer = LoomPeer.Of(ClientService, program);
            row.UserId = peer.UserId;
            row.Name = peer.Name;
            row.Subtitle = GetSubtitle(program.Info.Parameters);
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        private static string GetSubtitle(AffiliateProgramParameters parameters)
        {
            return string.Format("{0} {1}{2}", parameters.CommissionPercent(), Icons.BulletSpace, parameters.Duration());
        }

        private sealed class ProgramRows : ILoomRows
        {
            private readonly ChatAffiliateView _view;

            public ProgramRows(ChatAffiliateView view)
            {
                _view = view;
            }

            public bool Held(int from, out int first, out int count) => _view.ProgramsHeld(from, out first, out count);

            public void Changed(int index) => _view.ProgramsRowChanged(index);
        }

        private sealed class FoundProgramRows : ILoomRows
        {
            private readonly ChatAffiliateView _view;

            public FoundProgramRows(ChatAffiliateView view)
            {
                _view = view;
            }

            public bool Held(int from, out int first, out int count) => _view.FoundProgramsHeld(from, out first, out count);

            public void Changed(int index) => _view.FoundProgramsRowChanged(index);
        }

        public bool CompareItems(ConnectedAffiliateProgram oldItem, ConnectedAffiliateProgram newItem)
        {
            return oldItem.Url == newItem.Url;
        }

        public void UpdateItem(ConnectedAffiliateProgram oldItem, ConnectedAffiliateProgram newItem)
        {
            oldItem.Parameters = newItem.Parameters;
            oldItem.IsDisconnected = newItem.IsDisconnected;
            oldItem.UserCount = newItem.UserCount;
            oldItem.RevenueStarCount = newItem.RevenueStarCount;

            var index = _programs.IndexOf(oldItem);
            if (index >= 0)
            {
                ProgramsRowChanged(index);
            }
        }

        public bool CompareItems(FoundAffiliateProgram oldItem, FoundAffiliateProgram newItem)
        {
            return oldItem.BotUserId == newItem.BotUserId;
        }

        public void UpdateItem(FoundAffiliateProgram oldItem, FoundAffiliateProgram newItem)
        {
            oldItem.Info = newItem.Info;

            var index = _foundPrograms.IndexOf(oldItem);
            if (index >= 0)
            {
                FoundProgramsRowChanged(index);
            }
        }

        #endregion

        // Made on every open, since closing disposes them.
        protected override void OnOpened()
        {
            _programPeers = new LoomPeers(ClientService, Aggregator, _programs, new ProgramRows(this));
            _foundProgramPeers = new LoomPeers(ClientService, Aggregator, _foundPrograms, new FoundProgramRows(this));

            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override void OnClosing()
        {
            _programPeers?.Dispose();
            _programPeers = null;

            _foundProgramPeers?.Dispose();
            _foundProgramPeers = null;
        }

        protected override bool StaysLoaded => true;

        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            return ReloadAsync(_programs.Count, _foundPrograms.Count);
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is not AffiliateType affiliateType)
            {
                return Task.CompletedTask;
            }

            // The app may resume on this same page, which keeps its rows and its order.
            if (_affiliateType != null && affiliateType.AreTheSame(_affiliateType))
            {
                return ReloadAsync(_programs.Count, _foundPrograms.Count);
            }

            _affiliateType = affiliateType;
            _nextOffset = string.Empty;
            _nextFoundOffset = string.Empty;
            RaisePropertyChanged(nameof(HasMore));

            return Task.CompletedTask;
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateChatAffiliatePrograms>(this, Handle);
        }

        private void Handle(UpdateChatAffiliatePrograms update)
        {
            if (update.AffiliateType.AreTheSame(_affiliateType))
            {
                BeginOnUIThread(Reload);
            }
        }

        #region Loading

        private async void Reload()
        {
            await ReloadAsync(_programs.Count, _foundPrograms.Count);
        }

        // Both lists again, down to the row they had reached, with their rows in place meanwhile.
        private async Task ReloadAsync(int programs, int foundPrograms)
        {
            if (_affiliateType is not AffiliateType affiliateType)
            {
                return;
            }

            var version = ++_version;
            SetLoading(true);

            await ReloadProgramsAsync(affiliateType, programs, version);

            if (version == _version)
            {
                await ReloadFoundProgramsAsync(affiliateType, foundPrograms, version);
            }

            Loaded(version);
        }

        private async Task ReloadProgramsAsync(AffiliateType affiliateType, int count, int version)
        {
            var items = new List<ConnectedAffiliateProgram>();
            var offset = string.Empty;

            while (offset != null)
            {
                var response = await ClientService.SendAsync(new GetConnectedAffiliatePrograms(affiliateType, offset, PageSize));
                if (version != _version || response is not ConnectedAffiliatePrograms page)
                {
                    return;
                }

                foreach (var item in page.Programs)
                {
                    if (IndexOf(items, item.Url) < 0)
                    {
                        items.Add(item);
                    }
                }

                offset = GetNextOffset(page.NextOffset);

                if (items.Count >= count)
                {
                    break;
                }
            }

            _programs.ReplaceDiff(items);
            _nextOffset = offset;
        }

        private async Task ReloadFoundProgramsAsync(AffiliateType affiliateType, int count, int version)
        {
            var items = new List<FoundAffiliateProgram>();
            var offset = string.Empty;

            while (offset != null)
            {
                var response = await ClientService.SendAsync(new SearchAffiliatePrograms(affiliateType, _sortOrder, offset, PageSize));
                if (version != _version || response is not FoundAffiliatePrograms page)
                {
                    return;
                }

                foreach (var item in page.Programs)
                {
                    if (IndexOf(items, item.BotUserId) < 0)
                    {
                        items.Add(item);
                    }
                }

                offset = GetNextOffset(page.NextOffset);

                if (items.Count >= count)
                {
                    break;
                }
            }

            _foundPrograms.ReplaceDiff(items);
            _nextFoundOffset = offset;
        }

        private async void LoadPrograms()
        {
            if (_loading || _affiliateType is not AffiliateType affiliateType)
            {
                return;
            }

            var version = _version;
            SetLoading(true);

            if (_nextOffset is string offset)
            {
                var response = await ClientService.SendAsync(new GetConnectedAffiliatePrograms(affiliateType, offset, PageSize));
                if (version != _version)
                {
                    return;
                }

                // An error ends the list, or it would be asked for again at once, and the other list never.
                _nextOffset = null;

                if (response is ConnectedAffiliatePrograms page)
                {
                    foreach (var item in page.Programs)
                    {
                        if (IndexOf(_programs, item.Url) < 0)
                        {
                            _programs.Add(item);
                        }
                    }

                    _nextOffset = GetNextOffset(page.NextOffset);
                }
            }
            else if (_nextFoundOffset is string foundOffset)
            {
                var response = await ClientService.SendAsync(new SearchAffiliatePrograms(affiliateType, _sortOrder, foundOffset, PageSize));
                if (version != _version)
                {
                    return;
                }

                _nextFoundOffset = null;

                if (response is FoundAffiliatePrograms page)
                {
                    foreach (var item in page.Programs)
                    {
                        if (IndexOf(_foundPrograms, item.BotUserId) < 0)
                        {
                            _foundPrograms.Add(item);
                        }
                    }

                    _nextFoundOffset = GetNextOffset(page.NextOffset);
                }
            }

            Loaded(version);
        }

        private void SetLoading(bool value)
        {
            _loading = value;

            if (IsOpen)
            {
                Update(nameof(Loading));
            }
        }

        private void Loaded(int version)
        {
            if (version != _version)
            {
                return;
            }

            _loadedPages++;

            if (IsOpen)
            {
                Update(nameof(LoadedPages));
                Update(nameof(HasMore));
            }

            SetLoading(false);
        }

        private static string? GetNextOffset(string offset) => offset.Length > 0 ? offset : null;

        private static int IndexOf(IList<ConnectedAffiliateProgram> items, string url)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Url == url)
                {
                    return i;
                }
            }

            return -1;
        }

        private static int IndexOf(IList<FoundAffiliateProgram> items, long botUserId)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].BotUserId == botUserId)
                {
                    return i;
                }
            }

            return -1;
        }

        #endregion

        #region Sort order

        private void Sort()
        {
            if (Presenter is not LoomPresenter presenter || !Bounds("sort"u8, out var bounds))
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.Items.Add(CreateSortItem(Strings.ChannelAffiliateProgramProgramsSortDate, new AffiliateProgramSortOrderCreationDate(), _sortOrder is AffiliateProgramSortOrderCreationDate));
            flyout.Items.Add(CreateSortItem(Strings.ChannelAffiliateProgramProgramsSortRevenue, new AffiliateProgramSortOrderRevenue(), _sortOrder is AffiliateProgramSortOrderRevenue));
            flyout.Items.Add(CreateSortItem(Strings.ChannelAffiliateProgramProgramsSortProfitability, new AffiliateProgramSortOrderProfitability(), _sortOrder is AffiliateProgramSortOrderProfitability));

            flyout.ShowAt(presenter.Element, new FlyoutShowOptions
            {
                Position = new Point((float)(bounds.X + bounds.Width), (float)(bounds.Y + bounds.Height)),
                Placement = FlyoutPlacementMode.BottomEdgeAlignedRight
            });
        }

        private ToggleMenuFlyoutItem CreateSortItem(string text, AffiliateProgramSortOrder sortOrder, bool selected)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = text,
                Tag = sortOrder,
                IsChecked = selected
            };

            item.Click += OnSortOrderClick;
            return item;
        }

        // Clicking the order in use unchecks it, and changes nothing.
        private async void OnSortOrderClick(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleMenuFlyoutItem { IsChecked: true, Tag: AffiliateProgramSortOrder sortOrder })
            {
                // The offset of the old order would go on being used if the reload failed.
                _sortOrder = sortOrder;
                _nextFoundOffset = string.Empty;
                RaisePropertyChanged(nameof(SortTitle));

                await ReloadAsync(_programs.Count, 0);
            }
        }

        #endregion

        private void OpenProgram(string url)
        {
            var index = IndexOf(_programs, url);
            if (index >= 0)
            {
                ShowPopup(new ConnectedAffiliateProgramPopup(ClientService, NavigationService, _programs[index], _affiliateType));
            }
        }

        private void OpenFoundProgram(long botUserId)
        {
            var index = IndexOf(_foundPrograms, botUserId);
            if (index >= 0)
            {
                ShowPopup(new FoundAffiliateProgramPopup(ClientService, NavigationService, _foundPrograms[index], _affiliateType));
            }
        }

        private void Menu(string url, double x, double y)
        {
            var index = IndexOf(_programs, url);
            if (index < 0)
            {
                return;
            }

            var program = _programs[index];

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(LaunchProgram, program, Strings.ProfileBotOpenApp, Icons.Bot);
            flyout.CreateFlyoutItem(CopyProgram, program, Strings.CopyLink, Icons.Copy);
            flyout.CreateFlyoutItem(DisconnectProgram, program, Strings.LeaveAffiliateLinkButton, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private void LaunchProgram(ConnectedAffiliateProgram program)
        {
            if (!ClientService.TryGetUser(program.BotUserId, out User user))
            {
                return;
            }

            if (user.Type is UserTypeBot { HasMainWebApp: true })
            {
                MessageHelper.NavigateToMainWebApp(ClientService, NavigationService, user, string.Empty, new WebAppOpenModeFullSize());
            }
            else
            {
                NavigationService.NavigateToUser(program.BotUserId);
            }
        }

        private void CopyProgram(ConnectedAffiliateProgram program)
        {
            MessageHelper.CopyLink(XamlRoot, program.Url);
        }

        private async void DisconnectProgram(ConnectedAffiliateProgram program)
        {
            if (_affiliateType is not AffiliateType affiliateType || !ClientService.TryGetUser(program.BotUserId, out User user))
            {
                return;
            }

            var confirm = await ShowPopupAsync(string.Format(Strings.LeaveAffiliateLinkAlert, user.FirstName), Strings.LeaveAffiliateLink, Strings.LeaveAffiliateLinkButton, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new DisconnectAffiliateProgram(affiliateType, program.Url));
            if (response is ConnectedAffiliateProgram)
            {
                Reload();
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }
        }
    }
}
