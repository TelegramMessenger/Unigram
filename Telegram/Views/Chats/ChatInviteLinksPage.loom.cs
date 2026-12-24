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
using Telegram.Converters;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Chats.Popups;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Chats
{
    public partial class ChatInviteLinksArgs
    {
        public ChatInviteLinksArgs(long chatId, long creatorUserId)
        {
            ChatId = chatId;
            CreatorUserId = creatorUserId;
        }

        public long ChatId { get; }

        public long CreatorUserId { get; }
    }

    public sealed partial class ChatInviteLinksPage : LoomHostedPage
    {
        public ChatInviteLinksPage()
        {
            ShowHeader = false;
            Title = Strings.InviteLinks;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<ChatInviteLinksView>();
    }

    [LoomPage("ChatInviteLinksPage.loom")]
    public sealed partial class ChatInviteLinksView : LoomPageBase, IHandle, ILoomRows
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private const int SecondsPerDay = 60 * 60 * 24;

        private readonly RangeObservableCollection<ChatInviteLink> _inviteLinks = new();
        private readonly RangeObservableCollection<MessageSender> _creators = new();
        private readonly RangeObservableCollection<ChatInviteLink> _revokedLinks = new();
        private readonly Dictionary<long, int> _linkCounts = new();
        private LoomPeers? _peers;

        private IReadOnlyList<LoomSpan> _info = Array.Empty<LoomSpan>();
        private IReadOnlyList<LoomSpan> _joined = Array.Empty<LoomSpan>();
        private ChatInviteLink? _primaryLink;

        private long _chatId;
        private long _creatorUserId;

        private long _supergroupId;
        private long _basicGroupId;

        private bool _isChannel;
        private bool _isPublic;
        private bool _canCreateJoinRequests;

        // The lists load one after the other, in the order they are on the page.
        private bool _hasMoreInviteLinks;
        private bool _hasMoreCreators;
        private bool _hasMoreRevokedLinks;
        private bool _loading;
        private int _loadedPages;

        // Where the next page of the list being loaded starts.
        private int _offsetDate;
        private string _offsetInviteLink = string.Empty;

        // Runs only while a link on screen has less than a day left, which its row counts down.
        private DispatcherTimer? _countdown;
        private int _countedAt;

        private double _scrolled;
        private double _progress;

        public ChatInviteLinksView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        private IReadOnlyList<LoomSpan> Info => _info;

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

        private bool IsChannel => _isChannel;

        private string PrimaryLink => _primaryLink != null ? GetShortLink(_primaryLink) : string.Empty;

        // TDLib only gives the primary link to an administrator who can invite, so for anyone else it stays null.
        private bool HasPrimaryLink => _primaryLink != null;

        // A public chat shows its username's link, which can't be revoked.
        private bool CanRevokePrimaryLink => _primaryLink != null && !_isPublic;

        private IReadOnlyList<LoomSpan> Joined => _joined;

        private RangeObservableCollection<ChatInviteLink> InviteLinks => _inviteLinks;

        private RangeObservableCollection<MessageSender> Creators => _creators;

        private RangeObservableCollection<ChatInviteLink> RevokedLinks => _revokedLinks;

        private bool HasMore => _hasMoreInviteLinks || _hasMoreCreators || _hasMoreRevokedLinks;

        private bool Loading => _loading;

        // A page can add no row, the primary link alone for one, so the rows can't tell the engine that it has loaded.
        private int LoadedPages => _loadedPages;

        #region Rows

        private void Write(ChatInviteLink inviteLink, ref LinkRow row)
        {
            var now = DateTime.Now.ToUnixTimeSeconds();

            row.Id = inviteLink.InviteLink;
            row.Title = inviteLink.Name.Length > 0 ? inviteLink.Name : GetShortLink(inviteLink);
            row.Subtitle = GetSubtitle(inviteLink, now);
            row.Price = inviteLink.SubscriptionPricing != null
                ? inviteLink.SubscriptionPricing.StarCount.ToString("N0")
                : string.Empty;

            if (inviteLink.IsRevoked)
            {
                row.Icon = nameof(Icons.LinkDiagonalBroken);
                row.Color = "secondary";
                row.Progress = 0;
            }
            else if (inviteLink.ExpirationDate > 0 || inviteLink.MemberLimit > 0)
            {
                var progress = GetProgress(inviteLink, now);
                var color = GetColor(progress);

                row.Icon = nameof(Icons.LinkDiagonal);
                row.Color = string.Format("#{0:x2}{1:x2}{2:x2}", color.R, color.G, color.B);

                // Only a link partly used up has a ring, and one never too short to see.
                row.Progress = progress is > 0 and < 1 ? Math.Max(progress, 0.05) : 0;

                if (IsCountingDown(inviteLink, now, now))
                {
                    StartCountdown(now);
                }
            }
            else
            {
                row.Icon = inviteLink.SubscriptionPricing != null
                    ? nameof(Icons.TicketDiagonal)
                    : nameof(Icons.LinkDiagonal);
                row.Color = "accent";
                row.Progress = 0;
            }
        }

        private void Write(MessageSender sender, ref CreatorRow row)
        {
            var peer = LoomPeer.Of(ClientService, sender);
            _linkCounts.TryGetValue(peer.UserId, out int count);

            row.Id = peer.UserId;
            row.Name = peer.Name;
            row.Subtitle = Locale.Declension(Strings.R.InviteLinkCount, count);
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        bool ILoomRows.Held(int from, out int first, out int count) => CreatorsHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => CreatorsRowChanged(index);

        private static string GetShortLink(ChatInviteLink inviteLink)
        {
            return inviteLink.InviteLink.Replace("https://", string.Empty);
        }

        private static bool IsUsedUp(ChatInviteLink inviteLink)
        {
            return inviteLink.MemberLimit > 0 && inviteLink.MemberCount >= inviteLink.MemberLimit;
        }

        private static string GetSubtitle(ChatInviteLink inviteLink, int now)
        {
            var expired = IsUsedUp(inviteLink) || (inviteLink.ExpirationDate > 0 && inviteLink.ExpirationDate <= now);
            var usable = !expired && !inviteLink.IsRevoked;

            string joined;
            if (inviteLink.MemberCount > 0)
            {
                joined = Locale.Declension(Strings.R.PeopleJoined, inviteLink.MemberCount);

                if (inviteLink.MemberLimit > 0 && usable)
                {
                    joined = string.Format("{0}, {1}", joined, Locale.Declension(Strings.R.PeopleJoinedRemaining, inviteLink.MemberLimit - inviteLink.MemberCount));
                }
            }
            else if (inviteLink.MemberLimit > 0 && usable)
            {
                joined = Locale.Declension(Strings.R.CanJoin, inviteLink.MemberLimit);
            }
            else
            {
                joined = Strings.NoOneJoined;
            }

            string status;
            if (inviteLink.IsRevoked)
            {
                status = Strings.Revoked;
            }
            else if (expired)
            {
                status = Strings.Expired;
            }
            else if (inviteLink.ExpirationDate > 0)
            {
                var left = inviteLink.ExpirationDate - now;
                status = left >= SecondsPerDay
                    ? Locale.Declension(Strings.R.DaysLeft, left / SecondsPerDay)
                    : TimeSpan.FromSeconds(left).ToDuration(true);
            }
            else
            {
                return joined;
            }

            return joined + " " + Icons.BulletSpace + status;
        }

        // What is left of the link, by time or by members, whichever runs out first.
        private static float GetProgress(ChatInviteLink inviteLink, int now)
        {
            var usage = 1f;
            var time = 1f;

            if (inviteLink.ExpirationDate > 0)
            {
                var date = inviteLink.EditDate > 0 ? inviteLink.EditDate : inviteLink.Date;
                var total = inviteLink.ExpirationDate - date;
                time = total > 0 ? 1f - (now - date) / (float)total : 0;
            }

            if (inviteLink.MemberLimit > 0)
            {
                usage = (inviteLink.MemberLimit - inviteLink.MemberCount) / (float)inviteLink.MemberLimit;
            }

            return Math.Clamp(Math.Min(time, usage), 0, 1);
        }

        private static Color GetColor(float progress)
        {
            var green = Color.FromArgb(0xff, 0x60, 0xc2, 0x55);
            var yellow = Color.FromArgb(0xff, 0xf2, 0xc0, 0x4b);
            var red = Color.FromArgb(0xff, 0xeb, 0x60, 0x60);

            return progress > 0.5f
                ? ColorsHelper.AlphaBlend(green, yellow, 1f - (progress - 0.5f) / 0.5f)
                : ColorsHelper.AlphaBlend(yellow, red, 1f - progress / 0.5f);
        }

        #endregion

        #region Countdown

        // Whether the link's last day is on, or ended after since.
        private static bool IsCountingDown(ChatInviteLink inviteLink, int since, int now)
        {
            return inviteLink.ExpirationDate > since && inviteLink.ExpirationDate - now < SecondsPerDay && !IsUsedUp(inviteLink);
        }

        private void StartCountdown(int now)
        {
            if (_countdown == null)
            {
                _countdown = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1)
                };

                _countdown.Tick += OnTick;
            }

            if (!_countdown.IsEnabled)
            {
                _countedAt = now;
                _countdown.Start();
            }
        }

        private void OnTick(object? sender, object e)
        {
            var now = DateTime.Now.ToUnixTimeSeconds();
            var counting = false;
            var from = 0;

            while (InviteLinksHeld(from, out int first, out int count))
            {
                var last = Math.Min(first + count, _inviteLinks.Count);

                for (int i = first; i < last; i++)
                {
                    if (IsCountingDown(_inviteLinks[i], _countedAt, now))
                    {
                        InviteLinksRowChanged(i);
                        counting |= _inviteLinks[i].ExpirationDate > now;
                    }
                }

                from = first + count;
            }

            _countedAt = now;

            // A row that comes back on screen is written again, which starts it.
            if (!counting)
            {
                _countdown?.Stop();
            }
        }

        #endregion

        // Made on every open, since closing disposes it.
        protected override void OnOpened()
        {
            _peers = new LoomPeers(ClientService, Aggregator, _creators, this);

            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override void OnClosing()
        {
            _peers?.Dispose();
            _peers = null;

            if (_countdown != null)
            {
                _countdown.Tick -= OnTick;
                _countdown.Stop();
                _countdown = null;
            }
        }

        protected override bool StaysLoaded => true;

        // The links here only change on this page, but another administrator's are changed on a page of their own.
        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (ClientService.TryGetChat(_chatId, out Chat chat))
            {
                ReadChat(chat);
            }

            if (_hasMoreCreators || _creatorUserId != ClientService.Options.MyId)
            {
                return Task.CompletedTask;
            }

            return LoadCreatorsAsync();
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is long id)
            {
                parameter = new ChatInviteLinksArgs(id, ClientService.Options.MyId);
            }

            if (parameter is ChatInviteLinksArgs args)
            {
                _chatId = args.ChatId;
                _creatorUserId = args.CreatorUserId;

                _hasMoreInviteLinks = true;
                _hasMoreCreators = _creatorUserId == ClientService.Options.MyId;
                _hasMoreRevokedLinks = true;

                if (ClientService.TryGetChat(_chatId, out Chat chat))
                {
                    ReadChat(chat);
                }

                _info = LoomMarkdown.Spans(_isChannel ? Strings.PrimaryLinkHelpChannel : Strings.PrimaryLinkHelp);

                RaisePropertyChanged(nameof(Info));
                RaisePropertyChanged(nameof(IsChannel));
                RaisePropertyChanged(nameof(HasMore));
            }

            return Task.CompletedTask;
        }

        private void ReadChat(Chat chat)
        {
            if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                _isChannel = supergroup.IsChannel;
                _canCreateJoinRequests = !supergroup.IsPublic();

                if (supergroup.HasActiveUsername(out string username))
                {
                    _isPublic = true;

                    SetPrimaryLink(new ChatInviteLink
                    {
                        InviteLink = MeUrlPrefixConverter.Convert(ClientService, username)
                    });
                }
                else
                {
                    _isPublic = false;

                    // Not for a public chat, whose full info has the private link it doesn't show.
                    _supergroupId = supergroup.Id;

                    if (ClientService.TryGetSupergroupFull(chat, out SupergroupFullInfo fullInfo))
                    {
                        SetPrimaryLink(fullInfo.InviteLink);
                    }
                    else
                    {
                        ClientService.Send(new GetSupergroupFullInfo(supergroup.Id));
                    }
                }
            }
            else if (ClientService.TryGetBasicGroup(chat, out BasicGroup basicGroup))
            {
                _basicGroupId = basicGroup.Id;
                _canCreateJoinRequests = true;

                if (ClientService.TryGetBasicGroupFull(chat, out BasicGroupFullInfo fullInfo))
                {
                    SetPrimaryLink(fullInfo.InviteLink);
                }
                else
                {
                    ClientService.Send(new GetBasicGroupFullInfo(basicGroup.Id));
                }
            }
        }

        private void SetPrimaryLink(ChatInviteLink? inviteLink)
        {
            _primaryLink = inviteLink;
            _joined = inviteLink?.MemberCount > 0
                ? LoomMarkdown.Spans(string.Format("**{0}**", Locale.Declension(Strings.R.PeopleJoined, inviteLink.MemberCount)), "joined")
                : Array.Empty<LoomSpan>();

            RaisePropertyChanged(nameof(PrimaryLink));
            RaisePropertyChanged(nameof(HasPrimaryLink));
            RaisePropertyChanged(nameof(CanRevokePrimaryLink));
            RaisePropertyChanged(nameof(Joined));
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateSupergroupFullInfo>(this, Handle)
                .Subscribe<UpdateBasicGroupFullInfo>(Handle);
        }

        private void Handle(UpdateSupergroupFullInfo update)
        {
            if (update.SupergroupId == _supergroupId)
            {
                BeginOnUIThread(() => SetPrimaryLink(update.SupergroupFullInfo.InviteLink));
            }
        }

        private void Handle(UpdateBasicGroupFullInfo update)
        {
            if (update.BasicGroupId == _basicGroupId)
            {
                BeginOnUIThread(() => SetPrimaryLink(update.BasicGroupFullInfo.InviteLink));
            }
        }

        #region Loading

        private async void LoadLinks()
        {
            if (_loading || !HasMore)
            {
                return;
            }

            _loading = true;
            Update(nameof(Loading));

            if (_hasMoreInviteLinks)
            {
                _hasMoreInviteLinks = await LoadPageAsync(_inviteLinks, false);
            }
            else if (_hasMoreCreators)
            {
                await LoadCreatorsAsync();
                _hasMoreCreators = false;
            }
            else
            {
                _hasMoreRevokedLinks = await LoadPageAsync(_revokedLinks, true);
            }

            _loadedPages++;
            _loading = false;
            Update(nameof(LoadedPages));
            Update(nameof(HasMore));
            Update(nameof(Loading));
        }

        // Whether there may be another page: TDLib says so only by an empty one.
        private async Task<bool> LoadPageAsync(RangeObservableCollection<ChatInviteLink> items, bool revoked)
        {
            var hasMore = false;

            var response = await ClientService.SendAsync(new GetChatInviteLinks(_chatId, _creatorUserId, revoked, _offsetDate, _offsetInviteLink, 100));
            if (response is ChatInviteLinks inviteLinks)
            {
                foreach (var item in inviteLinks.InviteLinks)
                {
                    _offsetDate = item.Date;
                    _offsetInviteLink = item.InviteLink;

                    if (IsPrimaryLink(item))
                    {
                        SetPrimaryLink(item);
                        continue;
                    }

                    // One created or revoked here before its list had loaded is already in it.
                    if (IndexOf(items, item.InviteLink) < 0)
                    {
                        items.Add(item);
                    }

                    hasMore = true;
                }
            }

            if (!hasMore)
            {
                _offsetDate = 0;
                _offsetInviteLink = string.Empty;
            }

            return hasMore;
        }

        private async Task LoadCreatorsAsync()
        {
            var response = await ClientService.SendAsync(new GetChatInviteLinkCounts(_chatId));
            if (response is ChatInviteLinkCounts inviteLinks)
            {
                _linkCounts.Clear();

                foreach (var item in inviteLinks.InviteLinkCounts)
                {
                    if (item.UserId != ClientService.Options.MyId)
                    {
                        _linkCounts[item.UserId] = item.InviteLinkCount;
                    }
                }

                // Read again when the page comes back or the app resumes, so some rows may be here already.
                var known = new HashSet<long>();

                for (int i = _creators.Count - 1; i >= 0; i--)
                {
                    if (_creators[i] is MessageSenderUser user && _linkCounts.ContainsKey(user.UserId))
                    {
                        known.Add(user.UserId);
                        CreatorsRowChanged(i);
                    }
                    else
                    {
                        _creators.RemoveAt(i);
                    }
                }

                foreach (var item in inviteLinks.InviteLinkCounts)
                {
                    if (_linkCounts.ContainsKey(item.UserId) && known.Add(item.UserId))
                    {
                        _creators.Add(new MessageSenderUser(item.UserId));
                    }
                }
            }
        }

        // Whether the link is the one at the top of the page, rather than another administrator's primary link or
        // the one of a public chat, which are in the list.
        private bool IsPrimaryLink(ChatInviteLink inviteLink)
        {
            return inviteLink.IsPrimary
                && !_isPublic
                && _creatorUserId == ClientService.Options.MyId
                && (_primaryLink == null || _primaryLink.InviteLink == inviteLink.InviteLink);
        }

        #endregion

        private static int IndexOf(RangeObservableCollection<ChatInviteLink> items, string inviteLink)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].InviteLink == inviteLink)
                {
                    return i;
                }
            }

            return -1;
        }

        private ChatInviteLink? Find(string id)
        {
            var index = IndexOf(_inviteLinks, id);
            if (index >= 0)
            {
                return _inviteLinks[index];
            }

            index = IndexOf(_revokedLinks, id);
            return index >= 0 ? _revokedLinks[index] : null;
        }

        private void Open(string id)
        {
            if (Find(id) is ChatInviteLink inviteLink)
            {
                OpenInviteLink(inviteLink);
            }
        }

        private void OpenPrimary()
        {
            if (_primaryLink != null)
            {
                OpenInviteLink(_primaryLink);
            }
        }

        private void OpenInviteLink(ChatInviteLink inviteLink)
        {
            ShowPopup(new ChatInviteLinkInfoPopup(this, _chatId, inviteLink));
        }

        private void OpenCreator(long userId)
        {
            NavigationService.Navigate(typeof(ChatInviteLinksPage), new ChatInviteLinksArgs(_chatId, userId));
        }

        private void Menu(string id, double x, double y)
        {
            if (Find(id) is not ChatInviteLink inviteLink)
            {
                return;
            }

            var flyout = new MenuFlyout();

            if (inviteLink.IsRevoked)
            {
                flyout.CreateFlyoutItem(DeleteLink, inviteLink, Strings.Delete, Icons.Delete, destructive: true);
            }
            else
            {
                flyout.CreateFlyoutItem(CopyLink, inviteLink, Strings.CopyLink, Icons.Copy);
                flyout.CreateFlyoutItem(ShareLink, inviteLink, Strings.ShareLink, Icons.Share);
                flyout.CreateFlyoutItem(EditLink, inviteLink, Strings.EditLink, Icons.Edit);
                flyout.CreateFlyoutItem(RevokeLink, inviteLink, Strings.RevokeLink, Icons.Delete, destructive: true);
            }

            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private void PrimaryMenu()
        {
            if (_primaryLink == null || Presenter is not LoomPresenter presenter || !Bounds("more"u8, out var bounds))
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(RevokeLink, _primaryLink, Strings.RevokeLink, Icons.Delete, destructive: true);
            flyout.ShowAt(presenter.Element, new FlyoutShowOptions
            {
                Position = new Point((float)(bounds.X + bounds.Width), (float)(bounds.Y + bounds.Height)),
                Placement = FlyoutPlacementMode.BottomEdgeAlignedRight
            });
        }

        private void CopyPrimary()
        {
            if (_primaryLink != null)
            {
                CopyLink(_primaryLink);
            }
        }

        private void SharePrimary()
        {
            if (_primaryLink != null)
            {
                ShareLink(_primaryLink);
            }
        }

        private async void CreateLink()
        {
            var popup = new ChatInviteLinkPopup(ClientService, _chatId, _isChannel, _canCreateJoinRequests, null);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(popup.Request);
                if (response is ChatInviteLink newLink && IndexOf(_inviteLinks, newLink.InviteLink) < 0)
                {
                    _inviteLinks.Insert(0, newLink);
                }
            }
        }

        public void CopyLink(ChatInviteLink inviteLink)
        {
            MessageHelper.CopyLink(XamlRoot, inviteLink.InviteLink);
        }

        public async void ShareLink(ChatInviteLink inviteLink)
        {
            await ShowPopupAsync(new ChooseChatsPopup(), new ChooseChatsConfigurationPostText(inviteLink.InviteLink));
        }

        public async void EditLink(ChatInviteLink inviteLink)
        {
            var popup = new ChatInviteLinkPopup(ClientService, _chatId, _isChannel, _canCreateJoinRequests, inviteLink);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(popup.Request);
                if (response is ChatInviteLink newLink)
                {
                    var index = IndexOf(_inviteLinks, inviteLink.InviteLink);
                    if (index >= 0)
                    {
                        _inviteLinks[index] = newLink;
                    }
                }
            }
        }

        public async void RevokeLink(ChatInviteLink inviteLink)
        {
            var confirm = await ShowPopupAsync(Strings.RevokeAlert, Strings.RevokeLink, Strings.RevokeButton, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new RevokeChatInviteLink(_chatId, inviteLink.InviteLink));
            if (response is ChatInviteLinks inviteLinks)
            {
                var index = IndexOf(_inviteLinks, inviteLink.InviteLink);
                if (index >= 0)
                {
                    _inviteLinks.RemoveAt(index);
                }

                for (int i = inviteLinks.InviteLinks.Count - 1; i >= 0; i--)
                {
                    var newLink = inviteLinks.InviteLinks[i];
                    if (newLink.IsRevoked)
                    {
                        if (IndexOf(_revokedLinks, newLink.InviteLink) < 0)
                        {
                            _revokedLinks.Insert(0, newLink);
                        }
                    }
                    else if (newLink.IsPrimary)
                    {
                        // A primary link is replaced by a new one, where the revoked one was.
                        if (index < 0)
                        {
                            SetPrimaryLink(newLink);
                        }
                        else if (IndexOf(_inviteLinks, newLink.InviteLink) < 0)
                        {
                            _inviteLinks.Insert(index, newLink);
                        }
                    }
                }
            }
        }

        public async void DeleteLink(ChatInviteLink inviteLink)
        {
            var confirm = await ShowPopupAsync(Strings.DeleteLinkHelp, Strings.DeleteLink, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(new DeleteRevokedChatInviteLink(_chatId, inviteLink.InviteLink));
                if (response is Ok)
                {
                    var index = IndexOf(_revokedLinks, inviteLink.InviteLink);
                    if (index >= 0)
                    {
                        _revokedLinks.RemoveAt(index);
                    }
                }
            }
        }

        private async void RevokeAll()
        {
            var confirm = await ShowPopupAsync(Strings.DeleteAllRevokedLinkHelp, Strings.DeleteAllRevokedLinks, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(new DeleteAllRevokedChatInviteLinks(_chatId, _creatorUserId));
                if (response is Ok)
                {
                    _revokedLinks.Clear();
                    _hasMoreRevokedLinks = false;
                    Update(nameof(HasMore));
                }
            }
        }
    }
}
