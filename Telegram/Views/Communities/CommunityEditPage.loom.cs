//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System.Linq;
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

namespace Telegram.Views.Communities
{
    public sealed partial class CommunityEditPage : LoomHostedPage
    {
        public CommunityEditPage()
        {
            Title = Strings.CommunitySettingsTitle;
            UseAction(Strings.Save);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<CommunityEditView>();
    }

    [LoomPage("CommunityEditPage.loom")]
    public sealed partial class CommunityEditView : LoomPageBase, IHandle, ILoomRows
    {
        private readonly DiffObservableCollection<CommunityChat> _items = new(new CommunityChatDiffHandler());
        private LoomPeers? _peers;

        private long _communityId;
        private Community? _community;
        private CommunityFullInfo? _fullInfo;

        private string _name = string.Empty;
        private string _originalName = string.Empty;
        private bool _canMembersAddChats;
        private bool _originalCanMembersAddChats;

        public CommunityEditView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        private DiffObservableCollection<CommunityChat> Chats => _items;

        private void Write(CommunityChat communityChat, ref ChatRow row)
        {
            row.Id = communityChat.ChatId;

            if (!ClientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                row.Name = string.Empty;
                row.Subtitle = string.Empty;
                return;
            }

            var peer = LoomPeer.Of(ClientService, chat);
            row.Name = peer.Name;
            row.Subtitle = CommunityHelper.GetSubtitle(ClientService, chat);
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        bool ILoomRows.Held(int from, out int first, out int count) => ChatsHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => ChatsRowChanged(index);

        // Made on every open, since closing disposes it.
        protected override void OnOpened()
        {
            _peers = new LoomPeers(ClientService, Aggregator, _items, this);
        }

        protected override void OnClosing()
        {
            _peers?.Dispose();
            _peers = null;
        }

        private long CommunityId => _communityId;

        private string Name
        {
            get => _name;
            set
            {
                if (Set(ref _name, value))
                {
                    ShowSave();
                }
            }
        }

        private bool CanMembersAddChats
        {
            get => _canMembersAddChats;
            set
            {
                if (Set(ref _canMembersAddChats, value))
                {
                    ShowSave();
                }
            }
        }

        private bool HasPhoto => _community?.Photo != null;

        private bool CanChangeInfo => _community != null && _community.CanChangeInfo();

        private bool CanBanMembers => _community != null && _community.CanBanMembers();

        private bool CanEditChatList => _community != null && _community.CanEditChatList();

        private bool CanAddChat => _community != null && _community.CanAddChat();

        private bool CanDelete => _community?.Status is CommunityMemberStatusCreator;

        private string Administrators => _fullInfo?.AdministratorCount.ToString("N0") ?? string.Empty;

        private string Banned => _fullInfo?.BannedCount.ToString("N0") ?? string.Empty;

        private string Requests => _fullInfo?.AddChatRequestCount.ToString("N0") ?? string.Empty;

        private bool HasNameChanged
        {
            get
            {
                var name = _name.Trim();
                return name.Length > 0 && name != _originalName;
            }
        }

        private bool HasPermissionsChanged => _canMembersAddChats != _originalCanMembersAddChats;

        private void ShowSave()
        {
            Host?.ShowAction(HasNameChanged || HasPermissionsChanged);
        }

        protected override bool StaysLoaded => true;

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is not long communityId || !ClientService.TryGetCommunity(communityId, out Community community))
            {
                return;
            }

            _communityId = communityId;
            RaisePropertyChanged(nameof(CommunityId));

            ReadCommunity(community);

            if (ClientService.TryGetCommunityFull(communityId, out CommunityFullInfo cached))
            {
                ReadFullInfo(cached);
            }

            if (community.HaveAccess)
            {
                var response = await ClientService.SendAsync(new GetCommunityFullInfo(communityId));
                if (response is CommunityFullInfo fullInfo)
                {
                    ReadFullInfo(fullInfo);
                }
            }
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateCommunity>(this, Handle)
                .Subscribe<UpdateCommunityFullInfo>(Handle);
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
                BeginOnUIThread(() => ReadFullInfo(update.CommunityFullInfo));
            }
        }

        // Anything may update the community while the page is open, the photo being set from here
        // included, and none of it is to undo what wasn't saved yet.
        private void ReadCommunity(Community community)
        {
            var nameEdited = _name != _originalName;
            var permissionsEdited = HasPermissionsChanged;

            _community = community;
            _originalName = community.Name;
            _originalCanMembersAddChats = community.Permissions.CanEditChatList;

            if (!nameEdited)
            {
                _name = _originalName;
                RaisePropertyChanged(nameof(Name));
            }

            if (!permissionsEdited)
            {
                _canMembersAddChats = _originalCanMembersAddChats;
                RaisePropertyChanged(nameof(CanMembersAddChats));
            }

            RaisePropertyChanged(nameof(HasPhoto));
            RaisePropertyChanged(nameof(CanChangeInfo));
            RaisePropertyChanged(nameof(CanBanMembers));
            RaisePropertyChanged(nameof(CanEditChatList));
            RaisePropertyChanged(nameof(CanAddChat));
            RaisePropertyChanged(nameof(CanDelete));
            ShowSave();
        }

        private void ReadFullInfo(CommunityFullInfo fullInfo)
        {
            _fullInfo = fullInfo;

            RaisePropertyChanged(nameof(Administrators));
            RaisePropertyChanged(nameof(Banned));
            RaisePropertyChanged(nameof(Requests));

            _items.ReplaceDiff(fullInfo.Chats);
        }

        protected override async void OnAction()
        {
            if (HasNameChanged)
            {
                var response = await ClientService.SendAsync(new SetCommunityName(_communityId, _name.Trim()));
                if (response is Error error)
                {
                    ShowToast(error);
                    return;
                }
            }

            if (HasPermissionsChanged)
            {
                var response = await ClientService.SendAsync(new SetCommunityPermissions(_communityId, new CommunityPermissions(_canMembersAddChats)));
                if (response is Error error)
                {
                    ShowToast(error);
                    return;
                }
            }

            GoBack();
        }

        private void SetPhoto()
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ChoosePhoto, Strings.ChoosePhotoOrVideo, Icons.Image);
            flyout.CreateFlyoutItem(CreatePhoto, Strings.StickersName, Icons.Sticker);

            if (HasPhoto)
            {
                flyout.CreateFlyoutItem(DeletePhoto, Strings.DeletePhoto, Icons.Delete, destructive: true);
            }

            ShowMenuUnder(flyout, "photo"u8);
        }

        private async void ChoosePhoto()
        {
            var photo = await Session.Resolve<IProfilePhotoService>().PreviewSetPhotoAsync(NavigationService);
            if (photo != null)
            {
                SavePhoto(photo);
            }
        }

        private async void CreatePhoto()
        {
            var photo = await Session.Resolve<IProfilePhotoService>().PreviewCreatePhotoAsync(NavigationService);
            if (photo != null)
            {
                SavePhoto(photo);
            }
        }

        private async void DeletePhoto()
        {
            var confirm = await ShowPopupAsync(Strings.AreYouSureDeletePhoto, Strings.AreYouSureDeletePhotoTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                SavePhoto(null);
            }
        }

        private async void SavePhoto(InputChatPhoto? photo)
        {
            var response = await ClientService.SendAsync(new SetCommunityPhoto(_communityId, photo));
            if (response is Error error)
            {
                ShowToast(error);
            }
        }

        private void OpenAdministrators()
        {
            NavigationService.Navigate(typeof(CommunityAdministratorsPage), _communityId);
        }

        private void OpenBanned()
        {
            NavigationService.Navigate(typeof(CommunityBannedPage), _communityId);
        }

        private void OpenRequests()
        {
            ShowPopup(new CommunityRequestsPopup(), _communityId);
        }

        private void OpenNotifications()
        {
            if (_community != null)
            {
                ShowPopup(new ChatNotificationsPopup(), _community);
            }
        }

        private async void AddChat()
        {
            var response = await ClientService.SendAsync(new GetSuitableCommunityChats());
            if (response is Error error)
            {
                ShowToast(error);
            }
            else if (response is Td.Api.Chats chats)
            {
                var suitable = ClientService.GetChats(chats.ChatIds).ToList();
                if (suitable.Count > 0)
                {
                    ShowPopup(new CommunityAddChatPopup(ClientService, NavigationService, _community, suitable));
                }
                else
                {
                    ShowToast(Strings.CommunityNoChatsToAdd, ToastPopupIcon.Info);
                }
            }
        }

        private void Open(long chatId)
        {
            var communityChat = FindChat(chatId);
            if (communityChat != null)
            {
                OpenChat(communityChat);
            }
        }

        private async void OpenChat(CommunityChat communityChat)
        {
            if (!ClientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                return;
            }

            var channel = CommunityHelper.IsChannel(chat.Type);

            var type = communityChat.GetCommunityChatType(ClientService);
            if (type == CommunityChatType.Hidden)
            {
                ShowToast(channel
                    ? Strings.CommunityHiddenChannelUnavailable
                    : Strings.CommunityHiddenGroupUnavailable);
            }
            else if (type == CommunityChatType.CanSendJoinRequest)
            {
                var confirm = await ShowPopupAsync(channel
                    ? Strings.RequestToJoinChannelDescription
                    : Strings.RequestToJoinGroupDescription, chat.Title, channel
                    ? Strings.RequestToJoinChannel
                    : Strings.RequestToJoinGroup, Strings.Cancel);

                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }

                var response = await ClientService.SendAsync(new JoinChat(chat.Id));
                MessageHelper.HandleChatJoinResult(ClientService, NavigationService, chat.Id, channel, response);
            }
            else
            {
                HidePopup(typeof(CommunityPopup));
                NavigationService.NavigateToChat(chat);
            }
        }

        private void Menu(long chatId, double x, double y)
        {
            var communityChat = FindChat(chatId);
            if (communityChat == null || !ClientService.TryGetChat(chatId, out Chat chat))
            {
                return;
            }

            var flyout = new MenuFlyout();

            var type = communityChat.GetCommunityChatType(ClientService);
            if (type is CommunityChatType.Joined or CommunityChatType.CanView)
            {
                flyout.CreateFlyoutItem(OpenChat, communityChat, CommunityHelper.IsBot(chat.Type)
                    ? Strings.CommunityMenuViewBot
                    : CommunityHelper.IsChannel(chat.Type)
                    ? Strings.CommunityMenuViewChannel
                    : Strings.CommunityMenuViewGroup, Icons.ChatEmpty);
            }

            if (CanRemove(chat))
            {
                flyout.CreateFlyoutItem(RemoveChat, chat, Strings.CommunityMenuRemoveFromCommunity, Icons.Dismiss, destructive: true);
            }

            if (flyout.Items.Count > 0)
            {
                flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
            }
        }

        private bool CanRemove(Chat chat)
        {
            if (CanEditChatList)
            {
                return true;
            }
            else if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                return supergroup.Status is ChatMemberStatusCreator;
            }
            else if (ClientService.TryGetUser(chat, out User user))
            {
                return user.Type is UserTypeBot { CanBeEdited: true };
            }

            return false;
        }

        private async void RemoveChat(Chat chat)
        {
            await CommunityHelper.RemoveAsync(ClientService, NavigationService, _communityId, chat);
        }

        private async void Delete()
        {
            if (_community == null)
            {
                return;
            }

            var confirm = await ShowPopupAsync(string.Format(Strings.CommunityDeleteAlert, _community.Name), Strings.CommunityDelete, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new DeleteCommunity(_communityId));
            if (response is Error error)
            {
                ShowToast(error);
            }
            else
            {
                GoBack();
            }
        }

        private CommunityChat? FindChat(long chatId)
        {
            foreach (var communityChat in _items)
            {
                if (communityChat.ChatId == chatId)
                {
                    return communityChat;
                }
            }

            return null;
        }

        private sealed partial class CommunityChatDiffHandler : IDiffHandler<CommunityChat>
        {
            public bool CompareItems(CommunityChat oldItem, CommunityChat newItem)
            {
                return oldItem?.ChatId == newItem?.ChatId;
            }

            public void UpdateItem(CommunityChat oldItem, CommunityChat newItem)
            {
                oldItem.CanViewHistory = newItem.CanViewHistory;
                oldItem.IsHidden = newItem.IsHidden;
            }
        }
    }
}
