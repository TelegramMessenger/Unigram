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
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.Views.Popups;
using Telegram.Views.Supergroups;
using Telegram.Views.Supergroups.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public enum MemberSection
    {
        Administrators,
        Banned,
        Members,
        CommunityAdministrators,
        CommunityBanned
    }

    // One host per section, because each is opened by its page type.
    public abstract partial class MemberListPage : LoomHostedPage
    {
        private readonly MemberSection _section;

        protected MemberListPage(MemberSection section)
        {
            _section = section;
        }

        protected sealed override LoomView CreateView(ISession session) => session.Resolve<MemberListView>().Use(_section);

        // The view knows its chat by now: it is navigated to before its host.
        protected override void OnNavigatedTo(Telegram.Navigation.Services.NavigatedEventArgs e)
        {
            Title = (DataContext as MemberListView)?.Title;
            base.OnNavigatedTo(e);
        }

        protected void FocusSearch() => (DataContext as MemberListView)?.FocusSearch();
    }

    public sealed partial class SupergroupAdministratorsPage : MemberListPage
    {
        public SupergroupAdministratorsPage()
            : base(MemberSection.Administrators)
        {
        }
    }

    public sealed partial class SupergroupBannedPage : MemberListPage, ISearchablePage
    {
        public SupergroupBannedPage()
            : base(MemberSection.Banned)
        {
        }

        public void Search() => FocusSearch();
    }

    public sealed partial class SupergroupMembersPage : MemberListPage, ISearchablePage
    {
        public SupergroupMembersPage()
            : base(MemberSection.Members)
        {
        }

        public void Search() => FocusSearch();
    }

    [LoomPage("MemberListPage.loom")]
    public sealed partial class MemberListView : LoomPageBase, IHandle, IDiffHandler<Td.Api.Object>, ILoomMembersPage
    {
        private const int PageSize = 200;

        private readonly LoomMembers<Td.Api.Object, MemberSource> _list;

        private MemberSection _section;

        private Chat? _chat;

        private Community? _community;
        private long _communityId;

        // How many TDLib said there are when the list was last read, and -1 before.
        private int _communityCount = -1;

        private bool _signMessages;
        private bool _showMessageSender;
        private bool _hasHiddenMembers;
        private bool _canEditTags;

        public MemberListView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _list = new LoomMembers<Td.Api.Object, MemberSource>(this, this, CreateSource, this);
        }

        internal MemberListView Use(MemberSection section)
        {
            _section = section;
            return this;
        }

        public string Title => _section switch
        {
            MemberSection.Administrators => Strings.ChannelAdministrators,
            MemberSection.Banned => Strings.ChannelBlockedUsers,
            MemberSection.Members => IsChannel ? Strings.ChannelSubscribers : Strings.ChannelMembers,
            MemberSection.CommunityAdministrators => Strings.CommunityAdministrators,
            _ => Strings.CommunityRemovedUsers
        };

        internal unsafe void FocusSearch() => Send("search"u8, null, 0);

        protected override void OnOpened() => _list.Open();

        protected override void OnClosing() => _list.Close();

        protected override bool StaysLoaded => true;

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (_section is MemberSection.CommunityAdministrators or MemberSection.CommunityBanned)
            {
                return OpenCommunityAsync(parameter);
            }

            OpenChat(parameter);
            return Task.CompletedTask;
        }

        public override void Subscribe()
        {
            if (_section is MemberSection.CommunityAdministrators or MemberSection.CommunityBanned)
            {
                Aggregator.Subscribe<UpdateCommunity>(this, Handle)
                    .Subscribe<UpdateCommunityFullInfo>(Handle);
            }
            else
            {
                Aggregator.Subscribe<UpdateChatMember>(this, Handle)
                    .Subscribe<UpdateChatPermissions>(Handle)
                    .Subscribe<UpdateSupergroup>(Handle)
                    .Subscribe<UpdateSupergroupFullInfo>(Handle)
                    .Subscribe<UpdateBasicGroup>(Handle)
                    .Subscribe<UpdateBasicGroupFullInfo>(Handle);
            }
        }

        #region States

        private MemberSection Section => _section;

        private SearchCollection<Td.Api.Object, MemberSource> Members => _list.Items;

        private bool HasMore => _list.HasMore;

        private bool Loading => _list.Loading;

        private string Query
        {
            get => _list.Query ?? string.Empty;
            set => _list.Query = value;
        }

        private bool IsChannel { get; set; }

        private bool CanAdd { get; set; }

        private string Footer { get; set; } = string.Empty;

        private bool HasEventLog { get; set; }

        private bool HasAntiSpam { get; set; }

        private bool AntiSpam { get; set; }

        private string AntiSpamFooter { get; set; } = string.Empty;

        private bool CanSign { get; set; }

        private bool CanHideMembers { get; set; }

        private bool CanChangeTags { get; set; }

        private void RaiseStates()
        {
            RaisePropertyChanged(nameof(IsChannel));
            RaisePropertyChanged(nameof(CanAdd));
            RaisePropertyChanged(nameof(Footer));
            RaisePropertyChanged(nameof(HasEventLog));
            RaisePropertyChanged(nameof(HasAntiSpam));
            RaisePropertyChanged(nameof(AntiSpam));
            RaisePropertyChanged(nameof(AntiSpamFooter));
            RaisePropertyChanged(nameof(CanSign));
            RaisePropertyChanged(nameof(SignMessages));
            RaisePropertyChanged(nameof(ShowMessageSender));
            RaisePropertyChanged(nameof(CanHideMembers));
            RaisePropertyChanged(nameof(HasHiddenMembers));
            RaisePropertyChanged(nameof(CanChangeTags));
            RaisePropertyChanged(nameof(CanEditTags));
        }

        #endregion

        #region List

        private MemberSource? CreateSource(object sender, string query)
        {
            return _section switch
            {
                MemberSection.CommunityAdministrators when _communityId != 0 => new MemberSource(KeyOf, _ => LoadCommunityAdministratorsAsync()),
                MemberSection.CommunityBanned when _communityId != 0 => new MemberSource(KeyOf, offset => LoadCommunityBannedAsync(query, offset)),
                _ => _chat?.Type switch
                {
                    ChatTypeSupergroup supergroup => new MemberSource(KeyOf, offset => LoadSupergroupAsync(supergroup.SupergroupId, query, offset)),
                    ChatTypeBasicGroup => new MemberSource(KeyOf, _ => LoadBasicGroupAsync(_chat.Id, query)),
                    _ => null
                }
            };
        }

        private void ReloadMembers()
        {
            _list.Items.UpdateQuery(Query);
        }

        private void LoadMembers() => _list.Load();

        void ILoomMembersPage.MembersLoading()
        {
            RaisePropertyChanged(nameof(Loading));
            RaisePropertyChanged(nameof(HasMore));
        }

        bool ILoomRows.Held(int from, out int first, out int count) => MembersHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => MembersRowChanged(index);

        private long KeyOf(Td.Api.Object member) => LoomPeer.OwnerOf(ClientService, member).Key;

        public bool CompareItems(Td.Api.Object oldItem, Td.Api.Object newItem)
        {
            return KeyOf(oldItem) == KeyOf(newItem);
        }

        public void UpdateItem(Td.Api.Object oldItem, Td.Api.Object newItem)
        {
        }

        private void Write(Td.Api.Object member, ref MemberRow row)
        {
            var peer = LoomPeer.Of(ClientService, member);
            row.Key = peer.Key;
            row.Id = peer.ChatId;
            row.UserId = peer.UserId;
            row.Name = peer.Name;
            row.Subtitle = SubtitleOf(member);
            row.Tag = string.Empty;
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;

            if (_section == MemberSection.Members && member is ChatMember chatMember)
            {
                row.Tag = chatMember.GetTag() ?? string.Empty;
                row.IsAdministrator = chatMember.Status is ChatMemberStatusAdministrator;
                row.IsOwner = chatMember.Status is ChatMemberStatusCreator;
            }
        }

        private string SubtitleOf(Td.Api.Object member)
        {
            switch (member)
            {
                case ChatMember chatMember when _section == MemberSection.Members:
                    return ClientService.TryGetUser(chatMember.MemberId, out User user) ? LastSeenConverter.GetLabel(user, false) : string.Empty;
                case ChatMember chatMember:
                    return ChannelParticipantToTypeConverter.Convert(ClientService, chatMember);
                case CommunityAdministrator administrator:
                    return administrator.Status is CommunityMemberStatusCreator ? Strings.ChannelCreator : Strings.ChannelAdmin;
                case CommunityBannedMember banned:
                    var date = Converters.Formatter.DateExtended(banned.BanDate);
                    return ClientService.TryGetUser(banned.BannedByUserId, out User bannedBy)
                        ? string.Format(Strings.UserRemovedBy, bannedBy.FullName()) + ", " + date
                        : date;
                default:
                    return string.Empty;
            }
        }

        private void Open(long key)
        {
            switch (_list.Find(key))
            {
                case ChatMember member when _section == MemberSection.Administrators:
                    EditAdministrator(member);
                    break;
                case ChatMember member:
                    NavigationService.NavigateToSender(member.MemberId);
                    break;
                case CommunityBannedMember member:
                    NavigationService.NavigateToSender(member.MemberId);
                    break;
                case CommunityAdministrator administrator:
                    EditCommunityAdministrator(administrator);
                    break;
            }
        }

        private void Menu(long key, double x, double y)
        {
            var flyout = new MenuFlyout();

            switch (_list.Find(key))
            {
                case ChatMember member when _section == MemberSection.Administrators:
                    flyout.CreateFlyoutItem(EditAdministrator, member, Strings.EditAdminRights, Icons.ShieldStar);
                    flyout.CreateFlyoutItem(DismissAdministrator, member, Strings.ChannelRemoveUserAdmin, Icons.SubtractCircle, destructive: true);
                    break;
                case ChatMember member when _section == MemberSection.Banned:
                    flyout.CreateFlyoutItem(AddBanned, member, IsChannel ? Strings.ChannelAddToChannel : Strings.ChannelAddToGroup, Icons.PersonAdd);
                    flyout.CreateFlyoutItem(Unban, member, Strings.ChannelDeleteFromList, Icons.Delete, destructive: true);
                    break;
                case ChatMember member:
                    AddMemberItems(flyout, member);
                    break;
                case CommunityAdministrator { Status: CommunityMemberStatusAdministrator { CanBeEdited: true } } administrator:
                    flyout.CreateFlyoutItem(EditCommunityAdministrator, administrator, Strings.EditAdminRights, Icons.ShieldStar);
                    flyout.CreateFlyoutItem(DismissCommunityAdministrator, administrator, Strings.ChannelRemoveUserAdmin, Icons.SubtractCircle, destructive: true);
                    break;
                case CommunityBannedMember member:
                    flyout.CreateFlyoutItem(UnbanFromCommunity, member, Strings.ChannelDeleteFromList, Icons.Delete, destructive: true);
                    break;
            }

            if (flyout.Items.Count > 0)
            {
                flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
            }
        }

        private async void Add()
        {
            switch (_section)
            {
                case MemberSection.Administrators when _chat != null:
                    ShowPopup(new SupergroupChooseMemberPopup(), new SupergroupChooseMemberArgs(_chat.Id, SupergroupChooseMemberMode.Promote));
                    break;
                case MemberSection.Banned when _chat != null:
                    ShowPopup(new SupergroupChooseMemberPopup(), new SupergroupChooseMemberArgs(_chat.Id, SupergroupChooseMemberMode.Block));
                    break;
                case MemberSection.Members when _chat != null:
                    ShowPopup(new ChooseChatsPopup(), new ChooseChatsConfigurationInviteToChat(_chat.Id));
                    break;
                case MemberSection.CommunityAdministrators:
                    var promoted = await ChooseChatsPopup.PickUserAsync(ClientService, NavigationService, Strings.ChannelAddAdmin, true);
                    if (promoted != null)
                    {
                        EditCommunityAdministrator(promoted, (_list.Find(promoted.Id) as CommunityAdministrator)?.Status);
                    }
                    break;
                case MemberSection.CommunityBanned:
                    var banned = await ChooseChatsPopup.PickUserAsync(ClientService, NavigationService, Strings.ChannelBlockUser, true);
                    if (banned != null)
                    {
                        await CommunityHelper.BanAsync(ClientService, NavigationService, _communityId, new MessageSenderUser(banned.Id));
                    }
                    break;
            }
        }

        #endregion

        #region Chat

        private void OpenChat(object? parameter)
        {
            if (parameter is ChatMessageTopic topic)
            {
                parameter = topic.ChatId;
            }

            if (parameter is not long chatId || !ClientService.TryGetChat(chatId, out Chat chat))
            {
                return;
            }

            _chat = chat;

            if (chat.Type is ChatTypeSupergroup supergroup)
            {
                if (ClientService.GetSupergroupFull(supergroup.SupergroupId) == null)
                {
                    ClientService.Send(new GetSupergroupFullInfo(supergroup.SupergroupId));
                }
            }
            else if (chat.Type is ChatTypeBasicGroup basicGroup)
            {
                if (ClientService.GetBasicGroupFull(basicGroup.BasicGroupId) == null)
                {
                    ClientService.Send(new GetBasicGroupFullInfo(basicGroup.BasicGroupId));
                }
            }

            ReadChat();
            ReloadMembers();
        }

        private void ReadChat()
        {
            if (_chat?.Type is ChatTypeSupergroup supergroupType && ClientService.TryGetSupergroup(supergroupType.SupergroupId, out Supergroup supergroup))
            {
                ReadSupergroup(_chat, supergroup, ClientService.GetSupergroupFull(supergroupType.SupergroupId));
            }
            else if (_chat?.Type is ChatTypeBasicGroup basicGroupType && ClientService.TryGetBasicGroup(basicGroupType.BasicGroupId, out BasicGroup basicGroup))
            {
                ReadBasicGroup(_chat, basicGroup, ClientService.GetBasicGroupFull(basicGroupType.BasicGroupId));
            }
        }

        // The full info is null until TDLib has answered.
        private void ReadSupergroup(Chat chat, Supergroup supergroup, SupergroupFullInfo? fullInfo)
        {
            IsChannel = supergroup.IsChannel;

            if (_section == MemberSection.Administrators)
            {
                HasEventLog = true;
                CanAdd = supergroup.CanPromoteMembers();
                Footer = !CanAdd ? string.Empty : supergroup.IsChannel ? Strings.ChannelAdminsInfo : Strings.MegaAdminsInfo;
                HasAntiSpam = supergroup.CanDeleteMessages() && !supergroup.IsChannel;
                AntiSpam = fullInfo?.HasAggressiveAntiSpamEnabled is true;
                AntiSpamFooter = fullInfo?.CanToggleAggressiveAntiSpam is true ? Strings.ChannelAntiSpamInfo : string.Empty;
                CanSign = supergroup.CanChangeInfo(chat) && supergroup.IsChannel;
                _signMessages = supergroup.SignMessages;
                _showMessageSender = supergroup.ShowMessageSender;
            }
            else if (_section == MemberSection.Banned)
            {
                CanAdd = supergroup.CanRestrictMembers();
                Footer = supergroup.IsChannel ? Strings.NoBlockedChannel : Strings.NoBlockedGroup;
            }
            else
            {
                CanAdd = supergroup.CanInviteUsers(chat);
                Footer = supergroup.IsChannel ? Strings.ChannelMembersInfo : string.Empty;
                CanHideMembers = fullInfo?.CanHideMembers is true;
                CanChangeTags = supergroup.CanRestrictMembers() && !supergroup.IsChannel;
                _hasHiddenMembers = fullInfo?.HasHiddenMembers is true;
                _canEditTags = chat.Permissions.CanEditTag;
            }

            RaiseStates();
        }

        private void ReadBasicGroup(Chat chat, BasicGroup basicGroup, BasicGroupFullInfo? fullInfo)
        {
            if (_section == MemberSection.Administrators)
            {
                CanAdd = basicGroup.CanPromoteMembers();
                Footer = CanAdd ? Strings.MegaAdminsInfo : string.Empty;
            }
            else if (_section == MemberSection.Banned)
            {
                CanAdd = basicGroup.CanRestrictMembers();
                Footer = Strings.NoBlockedGroup;
            }
            else
            {
                CanAdd = basicGroup.CanInviteUsers(chat);
                CanHideMembers = fullInfo?.CanHideMembers is true;
                CanChangeTags = basicGroup.CanRestrictMembers();
                _canEditTags = chat.Permissions.CanEditTag;
            }

            RaiseStates();
        }

        private void Handle(UpdateChatPermissions update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(ReadChat);
            }
        }

        private void Handle(UpdateSupergroup update)
        {
            if (_chat?.Type is ChatTypeSupergroup supergroup && supergroup.SupergroupId == update.Supergroup.Id)
            {
                BeginOnUIThread(ReadChat);
            }
        }

        private void Handle(UpdateSupergroupFullInfo update)
        {
            if (_chat?.Type is ChatTypeSupergroup supergroup && supergroup.SupergroupId == update.SupergroupId)
            {
                BeginOnUIThread(ReadChat);
            }
        }

        private void Handle(UpdateBasicGroup update)
        {
            if (_chat?.Type is ChatTypeBasicGroup basicGroup && basicGroup.BasicGroupId == update.BasicGroup.Id)
            {
                BeginOnUIThread(ReadChat);
            }
        }

        private void Handle(UpdateBasicGroupFullInfo update)
        {
            if (_chat?.Type is ChatTypeBasicGroup basicGroup && basicGroup.BasicGroupId == update.BasicGroupId)
            {
                BeginOnUIThread(ReadChat);
            }
        }

        private void Handle(UpdateChatMember update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(() => ReadMember(update.NewChatMember));
            }
        }

        private void ReadMember(ChatMember member)
        {
            var known = _list.Find(KeyOf(member)) as ChatMember;
            var included = Includes(member.Status);

            if (known == null)
            {
                if (included && Query.Length == 0)
                {
                    _list.Insert(member);
                }
            }
            else if (included)
            {
                known.Tag = member.Tag;
                known.Status = member.Status;

                _list.Changed(known);
            }
            else
            {
                _list.Take(known);
            }
        }

        private bool Includes(ChatMemberStatus status) => _section switch
        {
            MemberSection.Administrators => status is ChatMemberStatusAdministrator or ChatMemberStatusCreator,
            MemberSection.Banned => status is ChatMemberStatusBanned,
            _ => status is ChatMemberStatusMember or ChatMemberStatusAdministrator or ChatMemberStatusCreator or ChatMemberStatusRestricted
        };

        private async Task<MemberPage> LoadSupergroupAsync(long supergroupId, string query, int offset)
        {
            SupergroupMembersFilter filter = _section switch
            {
                MemberSection.Administrators => new SupergroupMembersFilterAdministrators(),
                MemberSection.Banned => new SupergroupMembersFilterBanned(query),
                _ => new SupergroupMembersFilterSearch(query)
            };

            var response = await ClientService.SendAsync(new GetSupergroupMembers(supergroupId, filter, offset, PageSize));
            if (response is ChatMembers members)
            {
                return new MemberPage(members.Members, members.Members.Count == PageSize);
            }

            return default;
        }

        // One response covers the group, so there is never a second page.
        private async Task<MemberPage> LoadBasicGroupAsync(long chatId, string query)
        {
            ChatMembersFilter? filter = _section switch
            {
                MemberSection.Administrators => new ChatMembersFilterAdministrators(),
                MemberSection.Banned => new ChatMembersFilterBanned(),
                _ => null
            };

            var response = await ClientService.SendAsync(new SearchChatMembers(chatId, query, PageSize, filter));
            if (response is ChatMembers members)
            {
                return new MemberPage(filter == null ? members.Members.OrderBy(x => x, new ChatMemberComparer(ClientService, true)).ToArray() : members.Members, false);
            }

            return default;
        }

        private async void SetStatus(ChatMember member, ChatMemberStatus status)
        {
            if (_chat == null)
            {
                return;
            }

            // Sent also when an update or a search has just taken the member off the list.
            var undo = _list.Take(member);

            var response = await ClientService.SendAsync(new SetChatMemberStatus(_chat.Id, member.MemberId, status));
            if (response is Error error)
            {
                undo?.Invoke();
                ShowToast(error);
            }
        }

        #endregion

        #region Administrators

        private bool SignMessages
        {
            get => _signMessages;
            set => SetSignMessages(value, value && _showMessageSender);
        }

        private bool ShowMessageSender
        {
            get => _showMessageSender;
            set => SetSignMessages(value || _signMessages, value);
        }

        private void SetSignMessages(bool signMessages, bool showMessageSender)
        {
            if (ClientService.TryGetSupergroup(_chat, out Supergroup supergroup))
            {
                _signMessages = signMessages;
                _showMessageSender = showMessageSender;

                RaisePropertyChanged(nameof(SignMessages));
                RaisePropertyChanged(nameof(ShowMessageSender));

                ClientService.Send(new ToggleSupergroupSignMessages(supergroup.Id, signMessages, showMessageSender));
            }
        }

        private async void ToggleAntiSpam()
        {
            if (ClientService.TryGetSupergroup(_chat, out Supergroup supergroup) && ClientService.TryGetSupergroupFull(_chat, out SupergroupFullInfo fullInfo) && fullInfo.CanToggleAggressiveAntiSpam)
            {
                AntiSpam = !AntiSpam;
                RaisePropertyChanged(nameof(AntiSpam));

                var response = await ClientService.SendAsync(new ToggleSupergroupHasAggressiveAntiSpamEnabled(supergroup.Id, AntiSpam));
                if (response is Error error)
                {
                    ReadChat();
                    ShowToast(error);
                }
            }
        }

        private void OpenEventLog()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(ChatEventLogPage), _chat.Id);
            }
        }

        private void EditAdministrator(ChatMember member)
        {
            if (_chat != null)
            {
                ShowPopup(new SupergroupEditAdministratorPopup(), new SupergroupEditMemberArgs(_chat.Id, member.MemberId));
            }
        }

        private void DismissAdministrator(ChatMember member) => SetStatus(member, new ChatMemberStatusMember());

        #endregion

        #region Banned

        private void AddBanned(ChatMember member) => SetStatus(member, new ChatMemberStatusMember());

        private void Unban(ChatMember member) => SetStatus(member, new ChatMemberStatusLeft());

        #endregion

        #region Members

        private bool HasHiddenMembers
        {
            get => _hasHiddenMembers;
            set => SetHiddenMembers(value);
        }

        private async void SetHiddenMembers(bool value)
        {
            if (ClientService.TryGetSupergroup(_chat, out Supergroup supergroup) && ClientService.TryGetSupergroupFull(_chat, out SupergroupFullInfo fullInfo) && fullInfo.CanHideMembers)
            {
                _hasHiddenMembers = value;

                var response = await ClientService.SendAsync(new ToggleSupergroupHasHiddenMembers(supergroup.Id, value));
                if (response is Error error)
                {
                    ReadChat();
                    ShowToast(error);
                }
            }
            else
            {
                _hasHiddenMembers = false;
                RaisePropertyChanged(nameof(HasHiddenMembers));
            }
        }

        private bool CanEditTags
        {
            get => _canEditTags;
            set => SetEditTags(value);
        }

        private async void SetEditTags(bool value)
        {
            if (_chat == null || _canEditTags == value)
            {
                return;
            }

            _canEditTags = value;

            var current = _chat.Permissions;
            var permissions = new ChatPermissions
            {
                CanChangeInfo = current.CanChangeInfo,
                CanPinMessages = current.CanPinMessages,
                CanInviteUsers = current.CanInviteUsers,
                CanSendPhotos = current.CanSendPhotos,
                CanSendVideos = current.CanSendVideos,
                CanSendOtherMessages = current.CanSendOtherMessages,
                CanSendAudios = current.CanSendAudios,
                CanSendDocuments = current.CanSendDocuments,
                CanSendVoiceNotes = current.CanSendVoiceNotes,
                CanSendVideoNotes = current.CanSendVideoNotes,
                CanSendPolls = current.CanSendPolls,
                CanAddLinkPreviews = current.CanAddLinkPreviews,
                CanSendBasicMessages = current.CanSendBasicMessages,
                CanReactToMessages = current.CanReactToMessages,
                CanCreateTopics = current.CanCreateTopics,
                CanEditTag = value
            };

            var response = await ClientService.SendAsync(new SetChatPermissions(_chat.Id, permissions));
            if (response is Error error)
            {
                ReadChat();
                ShowToast(error);
            }
        }

        private void AddMemberItems(MenuFlyout flyout, ChatMember member)
        {
            var status = _chat?.Type switch
            {
                ChatTypeBasicGroup basicGroup => ClientService.GetBasicGroup(basicGroup.BasicGroupId)?.Status,
                ChatTypeSupergroup supergroup => ClientService.GetSupergroup(supergroup.SupergroupId)?.Status,
                _ => null
            };

            if (_chat == null || status == null)
            {
                return;
            }

            if (ClientService.CanEditTag(_chat, member))
            {
                flyout.CreateFlyoutItem(EditTag, member, member.Status is ChatMemberStatusAdministrator or ChatMemberStatusCreator ? Strings.EditAdminTag : Strings.EditMemberTag, Icons.PersonTag);
            }

            var isMe = member.MemberId.IsUser(ClientService.Options.MyId);
            var canRestrict = !isMe
                && member.Status is not (ChatMemberStatusCreator or ChatMemberStatusAdministrator { CanBeEdited: false })
                && status is ChatMemberStatusCreator or ChatMemberStatusAdministrator { Rights.CanRestrictMembers: true };

            if (_chat.Type is ChatTypeSupergroup)
            {
                if (!isMe && member.Status is not ChatMemberStatusCreator && status is ChatMemberStatusCreator or ChatMemberStatusAdministrator { Rights.CanPromoteMembers: true })
                {
                    flyout.CreateFlyoutItem(EditAdministrator, member, member.Status is ChatMemberStatusAdministrator ? Strings.EditAdminRights : Strings.SetAsAdmin, Icons.ShieldStar);
                }

                if (canRestrict && !IsChannel)
                {
                    flyout.CreateFlyoutItem(Restrict, member, member.Status is ChatMemberStatusRestricted ? Strings.ChangePermissions : Strings.KickFromSupergroup, Icons.LockClosed);
                }
            }

            // An administrator of a basic group removes only who they invited.
            var canRemove = _chat.Type is ChatTypeBasicGroup && status is ChatMemberStatusAdministrator
                ? !isMe && member.Status is not (ChatMemberStatusCreator or ChatMemberStatusAdministrator { CanBeEdited: false }) && member.InviterUserId == ClientService.Options.MyId
                : canRestrict;

            if (canRemove)
            {
                flyout.CreateFlyoutItem(Remove, member, IsChannel ? Strings.ChannelRemoveUser : Strings.KickFromGroup, Icons.Block);
            }
        }

        private void EditTag(ChatMember member)
        {
            ShowPopup(new MemberTagEditPopup(ClientService, Aggregator, _chat, member));
        }

        private void Restrict(ChatMember member)
        {
            if (_chat != null)
            {
                ShowPopup(new SupergroupEditRestrictedPopup(), new SupergroupEditMemberArgs(_chat.Id, member.MemberId));
            }
        }

        private void Remove(ChatMember member) => SetStatus(member, new ChatMemberStatusBanned());

        #endregion

        #region Community

        private async Task OpenCommunityAsync(object? parameter)
        {
            if (parameter is not long communityId || !ClientService.TryGetCommunity(communityId, out Community community))
            {
                return;
            }

            _communityId = communityId;

            ReadCommunity(community);

            if (ClientService.TryGetCommunityFull(communityId, out CommunityFullInfo cached))
            {
                ReadCommunityFullInfo(cached);
            }

            ReloadMembers();

            if (community.HaveAccess)
            {
                var response = await ClientService.SendAsync(new GetCommunityFullInfo(communityId));
                if (response is CommunityFullInfo fullInfo)
                {
                    ReadCommunityFullInfo(fullInfo);
                }
            }
        }

        private void Handle(UpdateCommunity update)
        {
            if (update.Community.Id == _communityId)
            {
                BeginOnUIThread(() => ReadCommunity(update.Community));
            }
        }

        private void Handle(UpdateCommunityFullInfo update)
        {
            if (update.CommunityId == _communityId)
            {
                BeginOnUIThread(() => ReadCommunityFullInfo(update.CommunityFullInfo));
            }
        }

        private void ReadCommunity(Community community)
        {
            _community = community;

            CanAdd = _section == MemberSection.CommunityBanned || community.CanPromoteMembers();
            Footer = _section == MemberSection.CommunityBanned ? Strings.NoBlockedCommunity2 : string.Empty;

            RaiseStates();
        }

        // There is no update for the members themselves, only for how many they are.
        private void ReadCommunityFullInfo(CommunityFullInfo fullInfo)
        {
            var count = _section == MemberSection.CommunityBanned ? fullInfo.BannedCount : fullInfo.AdministratorCount;
            var changed = _communityCount >= 0 && _communityCount != count;

            // The administrators' own count is known once they are loaded, all in one response.
            if (_section == MemberSection.CommunityBanned)
            {
                _communityCount = count;
            }

            if (changed)
            {
                ReloadMembers();
            }
        }

        private async Task<MemberPage> LoadCommunityAdministratorsAsync()
        {
            var response = await ClientService.SendAsync(new GetCommunityAdministrators(_communityId));
            if (response is not CommunityAdministrators administrators)
            {
                return new MemberPage(_list.Items.ToArray(), false);
            }

            _communityCount = administrators.Administrators.Count;

            // The list keeps the administrators it already has, so they take their new status here.
            foreach (var administrator in administrators.Administrators)
            {
                if (_list.Find(administrator.UserId) is CommunityAdministrator known)
                {
                    known.Status = administrator.Status;
                    _list.Changed(known);
                }
            }

            return new MemberPage(administrators.Administrators.OrderBy(x => x.Status is CommunityMemberStatusCreator ? 0 : 1).ToArray(), false);
        }

        private async Task<MemberPage> LoadCommunityBannedAsync(string query, int offset)
        {
            var response = await ClientService.SendAsync(new GetCommunityBannedMembers(_communityId, query, offset, PageSize));
            if (response is CommunityBannedMembers members)
            {
                return new MemberPage(members.Members, members.Members.Count > 0 && offset + members.Members.Count < members.TotalCount);
            }

            return default;
        }

        private void EditCommunityAdministrator(CommunityAdministrator administrator)
        {
            if (ClientService.TryGetUser(administrator.UserId, out User user))
            {
                EditCommunityAdministrator(user, administrator.Status);
            }
        }

        private async void EditCommunityAdministrator(User user, CommunityMemberStatus? status)
        {
            var popup = new CommunityEditAdministratorPopup(ClientService, NavigationService, _community, user, status);

            await ShowPopupAsync(popup);

            if (popup.HasChanged)
            {
                ReloadMembers();
            }
        }

        private async void DismissCommunityAdministrator(CommunityAdministrator administrator)
        {
            _list.Take(administrator);

            var response = await ClientService.SendAsync(new SetCommunityMemberAdministratorRights(_communityId, administrator.UserId, null));
            if (response is Error error)
            {
                ShowToast(error);
            }

            ReloadMembers();
        }

        private async void UnbanFromCommunity(CommunityBannedMember member)
        {
            var undo = _list.Take(member);

            var response = await ClientService.SendAsync(new ToggleCommunityMemberIsBanned(_communityId, member.MemberId, false));
            if (response is Error error)
            {
                undo?.Invoke();
                ShowToast(error);
            }
        }

        #endregion
    }
}

namespace Telegram.Views.Communities
{
    public sealed partial class CommunityAdministratorsPage : MemberListPage
    {
        public CommunityAdministratorsPage()
            : base(MemberSection.CommunityAdministrators)
        {
        }
    }

    public sealed partial class CommunityBannedPage : MemberListPage, ISearchablePage
    {
        public CommunityBannedPage()
            : base(MemberSection.CommunityBanned)
        {
        }

        public void Search() => FocusSearch();
    }
}
