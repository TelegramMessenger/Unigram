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
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsBlockedChatsPage : LoomHostedPage
    {
        public SettingsBlockedChatsPage()
        {
            ShowHeader = false;
            Title = Strings.BlockedUsers;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsBlockedChatsView>();
    }

    [LoomPage("SettingsBlockedChatsPage.loom")]
    public sealed partial class SettingsBlockedChatsView : LoomPageBase, IIncrementalCollectionOwner, ILoomRows
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private readonly IncrementalCollection<MessageSender> _items;
        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.BlockedUsersInfo);
        private readonly IReadOnlyList<LoomSpan> _footer = LoomMarkdown.Spans(Strings.UnblockText);
        private LoomPeers? _peers;
        private double _scrolled;
        private double _progress;
        private bool _loading;

        public SettingsBlockedChatsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _items = new IncrementalCollection<MessageSender>(this);
        }

        protected override bool StaysLoaded => true;

        // Someone may have been unblocked from their profile, and the next page starts at the count of rows.
        protected override async Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (_loading || _items.Count == 0)
            {
                return;
            }

            _loading = true;
            Update(nameof(Loading));

            var senders = new List<MessageSender>();
            var count = _items.Count;
            var complete = true;

            while (senders.Count < count)
            {
                var response = await ClientService.SendAsync(new GetBlockedMessageSenders(new BlockListMain(), senders.Count, Math.Min(count - senders.Count, 100)));
                if (response is not MessageSenders page)
                {
                    complete = false;
                    break;
                }

                if (page.Senders.Count == 0)
                {
                    break;
                }

                senders.AddRange(page.Senders);
            }

            // Not when one was blocked or unblocked here meanwhile, which the answers may miss.
            if (complete && count == _items.Count && !AreSame(senders))
            {
                _items.ReplaceWith(senders);
            }

            _loading = false;
            Update(nameof(Loading));
        }

        private bool AreSame(List<MessageSender> senders)
        {
            if (senders.Count != _items.Count)
            {
                return false;
            }

            for (int i = 0; i < senders.Count; i++)
            {
                if (!senders[i].AreTheSame(_items[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private IncrementalCollection<MessageSender> Senders => _items;

        private void Write(MessageSender sender, ref SenderRow row)
        {
            var peer = LoomPeer.Of(ClientService, sender);
            row.Key = peer.Key;
            row.Id = peer.ChatId;
            row.UserId = peer.UserId;
            row.Name = peer.Name;
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        bool ILoomRows.Held(int from, out int first, out int count) => SendersHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => SendersRowChanged(index);

        private IReadOnlyList<LoomSpan> Info => _info;

        private IReadOnlyList<LoomSpan> Footer => _footer;

        private bool HasMore => _items.HasMoreItems;

        private bool Loading => _loading;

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

        private async void LoadSenders()
        {
            if (_loading)
            {
                return;
            }

            _loading = true;
            Update(nameof(Loading));

            await _items.LoadMoreItemsAsync(20);

            _loading = false;
            Update(nameof(Loading));
            Update(nameof(HasMore));
        }

        private async void Block()
        {
            var selected = await ChooseChatsPopup.PickChatAsync(NavigationService, Strings.BlockUser, ChooseChatsOptions.Users);
            if (selected == null)
            {
                return;
            }

            MessageSender sender = selected.Type is ChatTypePrivate privata
                ? new MessageSenderUser(privata.UserId)
                : new MessageSenderChat(selected.Id);

            ClientService.Send(new SetMessageSenderBlockList(sender, new BlockListMain()));

            foreach (var item in _items)
            {
                if (item.AreTheSame(sender))
                {
                    return;
                }
            }

            _items.Insert(0, sender);
        }

        private async void Unblock(MessageSender sender)
        {
            var confirm = await ShowPopupAsync(Strings.AreYouSureUnblockContact, Strings.AppName, Strings.OK, Strings.Cancel);
            if (confirm == ModalPopupResult.Primary)
            {
                _items.Remove(sender);
                ClientService.Send(new SetMessageSenderBlockList(sender, null));
            }
        }

        public async Task<IncrementalLoadResult> LoadMoreItemsAsync(uint count)
        {
            Logger.Info();

            var totalCount = 0u;
            var hasMoreItems = false;

            var response = await ClientService.SendAsync(new GetBlockedMessageSenders(new BlockListMain(), _items.Count, 20));
            if (response is MessageSenders chats)
            {
                foreach (var sender in chats.Senders)
                {
                    _items.Add(sender);
                    totalCount++;
                }

                hasMoreItems = chats.Senders.Count > 0;
            }

            return new IncrementalLoadResult(totalCount, hasMoreItems);
        }

        private void Open(long chatId, long userId)
        {
            NavigationService.NavigateToSender(SenderOf(chatId, userId));
        }

        private void Menu(long chatId, long userId, double x, double y)
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Unblock, SenderOf(chatId, userId), Strings.Unblock, Icons.SubtractCircle);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        // The list holds the senders TDLib gave, so the one removed is found by its id, not by reference.
        private MessageSender SenderOf(long chatId, long userId)
        {
            foreach (var sender in _items)
            {
                if (sender is MessageSenderChat chat && chat.ChatId == chatId && userId == 0)
                {
                    return sender;
                }
                else if (sender is MessageSenderUser user && user.UserId == userId && chatId == 0)
                {
                    return sender;
                }
            }

            return chatId != 0 ? new MessageSenderChat(chatId) : new MessageSenderUser(userId);
        }

        // Made on every open, since closing disposes it.
        protected override void OnOpened()
        {
            _peers = new LoomPeers(ClientService, Aggregator, _items, this);

            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override void OnClosing()
        {
            _peers?.Dispose();
            _peers = null;
        }
    }
}
