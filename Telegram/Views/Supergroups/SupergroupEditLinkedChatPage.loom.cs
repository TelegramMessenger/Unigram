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
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Create;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public sealed partial class SupergroupEditLinkedChatPage : LoomHostedPage
    {
        public SupergroupEditLinkedChatPage()
        {
            ShowHeader = false;
            Title = Strings.Discussion;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SupergroupEditLinkedChatView>();
    }

    [LoomPage("SupergroupEditLinkedChatPage.loom")]
    public sealed partial class SupergroupEditLinkedChatView : LoomPageBase, IHandle, ILoomRows
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private readonly RangeObservableCollection<Chat> _items = new();
        private LoomPeers? _peers;

        private Chat? _chat;
        private Chat? _linkedChat;
        private IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.DiscussionChannelGroupSetHelp);
        private bool _hasLinkedChat;
        private bool _isChannel;
        private bool _joinToSendMessages;
        private bool _joinByRequest;
        private double _scrolled;
        private double _progress;

        public SupergroupEditLinkedChatView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        private RangeObservableCollection<Chat> Chats => _items;

        private void Write(Chat chat, ref LinkedChatRow row)
        {
            var peer = LoomPeer.Of(ClientService, chat);
            row.Id = chat.Id;
            row.Name = peer.Name;
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;

            if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                row.Subtitle = supergroup.HasActiveUsername(out string username)
                    ? $"@{username}"
                    : Locale.Declension(supergroup.IsChannel ? Strings.R.Subscribers : Strings.R.Members, supergroup.MemberCount);
            }
            else
            {
                row.Subtitle = string.Empty;
            }
        }

        bool ILoomRows.Held(int from, out int first, out int count) => ChatsHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => ChatsRowChanged(index);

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

        private bool HasLinkedChat => _hasLinkedChat;

        private string UnlinkTitle => _isChannel ? Strings.DiscussionUnlinkGroup : Strings.DiscussionUnlinkChannel;

        private bool CanEditJoin => _isChannel && _linkedChat != null;

        private string JoinFooter => _joinToSendMessages ? Strings.ChannelSettingsJoinRequestInfo : Strings.ChannelSettingsJoinToSendInfo;

        private bool JoinToSendMessages
        {
            get => _joinToSendMessages;
            set => SetJoinToSendMessages(value);
        }

        private bool JoinByRequest
        {
            get => _joinByRequest;
            set => SetJoinByRequest(value);
        }

        protected override bool StaysLoaded => true;

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is long chatId && ClientService.TryGetChat(chatId, out Chat chat))
            {
                _chat = chat;

                if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
                {
                    var fullInfo = ClientService.GetSupergroupFull(chat);
                    if (fullInfo == null)
                    {
                        ClientService.Send(new GetSupergroupFullInfo(supergroup.Id));
                    }

                    ReadSupergroup(chat, supergroup, fullInfo);
                }
            }

            return Task.CompletedTask;
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateSupergroup>(this, Handle)
                .Subscribe<UpdateSupergroupFullInfo>(Handle);
        }

        private void Handle(UpdateSupergroup update)
        {
            if (_chat is Chat chat && chat.Type is ChatTypeSupergroup type && type.SupergroupId == update.Supergroup.Id)
            {
                BeginOnUIThread(() => ReadSupergroup(chat, update.Supergroup, ClientService.GetSupergroupFull(chat)));
            }
            else if (_linkedChat?.Type is ChatTypeSupergroup linked && linked.SupergroupId == update.Supergroup.Id)
            {
                BeginOnUIThread(() => ReadJoin(update.Supergroup));
            }
        }

        private void Handle(UpdateSupergroupFullInfo update)
        {
            if (_chat is Chat chat && chat.Type is ChatTypeSupergroup type && type.SupergroupId == update.SupergroupId)
            {
                BeginOnUIThread(() => ReadSupergroup(chat, ClientService.GetSupergroup(update.SupergroupId), update.SupergroupFullInfo));
            }
        }

        private void ReadSupergroup(Chat chat, Supergroup supergroup, SupergroupFullInfo? fullInfo)
        {
            _isChannel = supergroup.IsChannel;
            _hasLinkedChat = supergroup.HasLinkedChat;
            _linkedChat = fullInfo != null ? ClientService.GetChat(fullInfo.LinkedChatId) : null;

            _info = LoomMarkdown.Spans(_linkedChat != null && !_isChannel
                ? string.Format(Strings.DiscussionGroupHelp, _linkedChat.Title)
                : string.Format(Strings.DiscussionChannelGroupSetHelp2, (_linkedChat ?? chat).Title));

            if (ClientService.TryGetSupergroup(_linkedChat, out Supergroup linkedSupergroup))
            {
                ReadJoin(linkedSupergroup);
            }

            RaisePropertyChanged(nameof(Info));
            RaisePropertyChanged(nameof(HasLinkedChat));
            RaisePropertyChanged(nameof(UnlinkTitle));
            RaisePropertyChanged(nameof(CanEditJoin));

            if (_linkedChat != null)
            {
                _items.ReplaceWith(new[] { _linkedChat });
            }
            else if (fullInfo != null)
            {
                LoadSuitableChats();
            }
        }

        private void ReadJoin(Supergroup linkedSupergroup)
        {
            _joinToSendMessages = linkedSupergroup.JoinToSendMessages;
            _joinByRequest = linkedSupergroup.JoinByRequest;

            RaisePropertyChanged(nameof(JoinToSendMessages));
            RaisePropertyChanged(nameof(JoinByRequest));
            RaisePropertyChanged(nameof(JoinFooter));
        }

        private async void LoadSuitableChats()
        {
            var response = await ClientService.SendAsync(new GetSuitableDiscussionChats());
            if (response is Td.Api.Chats chats && _linkedChat == null)
            {
                _items.ReplaceWith(ClientService.GetChats(chats.ChatIds));
            }
        }

        private async void SetJoinToSendMessages(bool value)
        {
            if (_joinToSendMessages == value || !ClientService.TryGetSupergroup(_linkedChat, out Supergroup supergroup))
            {
                return;
            }

            _joinToSendMessages = value;
            RaisePropertyChanged(nameof(JoinToSendMessages));
            RaisePropertyChanged(nameof(JoinFooter));

            var response = await ClientService.SendAsync(new ToggleSupergroupJoinToSendMessages(supergroup.Id, value));

            ReadJoin(supergroup);

            if (response is Error error)
            {
                ShowToast(error);
            }
        }

        private async void SetJoinByRequest(bool value)
        {
            var linkedChat = _linkedChat;
            if (_joinByRequest == value || linkedChat == null || !ClientService.TryGetSupergroup(linkedChat, out Supergroup supergroup))
            {
                return;
            }

            _joinByRequest = value;
            RaisePropertyChanged(nameof(JoinByRequest));

            var fullInfo = ClientService.GetSupergroupFull(linkedChat);
            fullInfo ??= await ClientService.SendAsync(new GetSupergroupFullInfo(supergroup.Id)) as SupergroupFullInfo;

            var response = await ClientService.SendAsync(new GetChatInviteLinks(linkedChat.Id, ClientService.Options.MyId, false, 0, string.Empty, 1));
            if (response is ChatInviteLinks inviteLinks && fullInfo != null)
            {
                var message = Locale.Declension(value ? Strings.R.ApproveNewMembersEnableForLinks : Strings.R.ApproveNewMembersDisableForLinks, inviteLinks.TotalCount);

                var confirm = await ShowPopupAsync(message, Strings.ApproveNewMembersApplyToLinksTitle, Strings.ApproveNewMembersApplyToLinksApply, Strings.ApproveNewMembersApplyToLinksDontApply);

                response = await ClientService.SendAsync(new ToggleSupergroupJoinByRequest(supergroup.Id, value, fullInfo.GuardBotUserId, confirm == ModalPopupResult.Primary));
            }

            ReadJoin(supergroup);

            if (response is Error error)
            {
                ShowToast(error);
            }
        }

        private async void LinkPicked(long linkedChatId)
        {
            var chat = _chat;
            if (chat == null || !ClientService.TryGetChat(linkedChatId, out Chat linkedChat))
            {
                return;
            }

            var supergroup = ClientService.GetSupergroup(chat);
            if (supergroup == null)
            {
                return;
            }

            var fullInfo = ClientService.GetSupergroupFull(chat);
            if (fullInfo == null)
            {
                return;
            }

            if (fullInfo.LinkedChatId == linkedChat.Id)
            {
                NavigationService.NavigateToChat(linkedChat);
            }
            else
            {
                string message;
                bool history = false;
                if (ClientService.TryGetSupergroup(linkedChat, out Supergroup linkedSupergroup))
                {
                    var linkedFullInfo = ClientService.GetSupergroupFull(linkedChat);
                    linkedFullInfo ??= await ClientService.SendAsync(new GetSupergroupFullInfo(linkedSupergroup.Id)) as SupergroupFullInfo;

                    if (linkedFullInfo == null)
                    {
                        return;
                    }

                    if (linkedSupergroup.HasActiveUsername())
                    {
                        if (supergroup.HasActiveUsername())
                        {
                            message = string.Format(Strings.DiscussionLinkGroupPublicAlert, linkedChat.Title, chat.Title);
                        }
                        else
                        {
                            message = string.Format(Strings.DiscussionLinkGroupPrivateAlert, linkedChat.Title, chat.Title);
                        }
                    }
                    else
                    {
                        message = string.Format(Strings.DiscussionLinkGroupPublicPrivateAlert, linkedChat.Title, chat.Title);
                    }

                    if (!linkedFullInfo.IsAllHistoryAvailable)
                    {
                        message += "\r\n\r\n" + Strings.DiscussionLinkGroupAlertHistory;
                        history = true;
                    }
                }
                else
                {
                    message = string.Format(Strings.DiscussionLinkGroupPublicPrivateAlert, linkedChat.Title, chat.Title);
                    history = true;
                }

                var confirm = await ShowPopupAsync(message, Strings.DiscussionLinkGroup, Strings.DiscussionLinkGroup, Strings.Cancel);
                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }

                if (linkedChat.Type is ChatTypeBasicGroup)
                {
                    var upgraded = await UpgradeAsync(linkedChat);
                    if (upgraded == null)
                    {
                        return;
                    }

                    linkedChat = upgraded;
                }

                if (history && linkedChat.Type is ChatTypeSupergroup super)
                {
                    await ClientService.SendAsync(new ToggleSupergroupIsAllHistoryAvailable(super.SupergroupId, true));
                }

                var response = await ClientService.SendAsync(new SetChatDiscussionGroup(chat.Id, linkedChat.Id));
                if (response is Ok)
                {
                    GoBack(clearForward: true);
                }
                else if (response is Error error)
                {
                    ShowToast(error);
                }
            }
        }

        private async void Unlink()
        {
            var chat = _chat;
            if (chat == null)
            {
                return;
            }

            var supergroup = ClientService.GetSupergroup(chat);
            if (supergroup == null)
            {
                return;
            }

            var fullInfo = ClientService.GetSupergroupFull(chat);
            if (fullInfo == null)
            {
                return;
            }

            var linkedChat = ClientService.GetChat(fullInfo.LinkedChatId);
            if (linkedChat == null)
            {
                return;
            }

            var confirm = await ShowPopupAsync(string.Format(Strings.DiscussionUnlinkChannelAlert, linkedChat.Title), Strings.DiscussionUnlinkGroup, Strings.DiscussionUnlink, Strings.Cancel);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new SetChatDiscussionGroup(supergroup.IsChannel ? chat.Id : linkedChat.Id, 0));
            if (response is Error error)
            {
                ShowToast(error);
            }
            else if (!supergroup.IsChannel)
            {
                GoBack(clearForward: true);
            }
        }

        private async void CreateGroup()
        {
            var chat = _chat;
            if (chat == null)
            {
                return;
            }

            var completion = new TaskCompletionSource<Chat>();

            var confirm = await ShowPopupAsync(new NewGroupPopup(completion, string.Format(Strings.GroupCreateDiscussionDefaultName, chat.Title)));
            if (confirm == ModalPopupResult.Primary)
            {
                var linkedChat = await completion.Task;
                if (linkedChat != null)
                {
                    if (linkedChat.Type is ChatTypeSupergroup supergroup)
                    {
                        await ClientService.SendAsync(new ToggleSupergroupIsAllHistoryAvailable(supergroup.SupergroupId, true));
                    }

                    var response = await ClientService.SendAsync(new SetChatDiscussionGroup(chat.Id, linkedChat.Id));
                    if (response is Ok)
                    {
                        GoBack(clearForward: true);
                    }
                    else if (response is Error error)
                    {
                        ShowToast(error);
                    }
                }
            }
        }

        private async Task<Chat?> UpgradeAsync(Chat oldChat)
        {
            var response = await ClientService.SendAsync(new UpgradeBasicGroupChatToSupergroupChat(oldChat.Id));
            if (response is Chat newChat && newChat.Type is ChatTypeSupergroup supergroup)
            {
                NavigationService.ReplaceChatInBackStack(oldChat.Id, newChat.Id);
                await ClientService.SendAsync(new GetSupergroupFullInfo(supergroup.SupergroupId));

                return newChat;
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }

            return null;
        }
    }
}
