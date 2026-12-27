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
using Telegram.Converters;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Chats;
using Telegram.Views.Supergroups.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public partial class SupergroupEditTypeArgs
    {
        public SupergroupEditTypeArgs(long chatId, bool isNewChat)
        {
            ChatId = chatId;
            IsNewChat = isNewChat;
        }

        public long ChatId { get; }

        public bool IsNewChat { get; }
    }

    public sealed partial class SupergroupEditTypePage : LoomHostedPage
    {
        public SupergroupEditTypePage()
        {
            Title = Strings.ChannelSettings;
            UseAction(Strings.Done);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SupergroupEditTypeView>();
    }

    [LoomPage("SupergroupEditTypePage.loom")]
    public sealed partial class SupergroupEditTypeView : LoomPageBase, IHandle
    {
        private const int MinUsernameLength = 5;
        private const int MaxUsernameLength = 32;

        // No username can be this, so the link being edited keeps its row whatever is typed.
        private const string EditableId = "*";

        private readonly DiffObservableCollection<UsernameLink> _links = new(new DiffHandler<UsernameLink>((x, y) => x.Id == y.Id));
        private readonly DebouncedProperty<string> _check;
        private readonly string _linkPrefix;

        private Chat? _chat;
        private Supergroup? _supergroup;
        private bool _navigateToChat;

        private bool _isPublic;
        private string _username = string.Empty;
        private bool _joinToSendMessages;
        private bool _joinByRequest;
        private bool _hasProtectedContent;

        // What TDLib has, to tell what the user has changed from it.
        private bool _originalIsPublic;
        private string _originalUsername = string.Empty;
        private bool _originalJoinToSendMessages;
        private bool _originalJoinByRequest;
        private bool _originalHasProtectedContent;

        private bool _isChecking;
        private bool _isAvailable;
        private IReadOnlyList<LoomSpan> _usernameError = Array.Empty<LoomSpan>();

        private string _inviteLink = string.Empty;
        private bool _hasFullInfo;
        private bool _hasRequestedInviteLink;

        private long _guardBotUserId;
        private IReadOnlyList<LoomSpan> _joinInfo = Array.Empty<LoomSpan>();

        private bool _hasTooManyPublicChats;
        private bool _isCheckingLimit;
        private bool _saving;
        private bool _left;

        public SupergroupEditTypeView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _check = new DebouncedProperty<string>(Constants.TypingTimeout, CheckAvailability);
            _linkPrefix = MeUrlPrefixConverter.Convert(clientService, string.Empty);
        }

        private sealed record UsernameLink(string Id, string Name, bool IsActive);

        private DiffObservableCollection<UsernameLink> Links => _links;

        private void Write(UsernameLink link, ref PublicLinkRow row)
        {
            row.Id = link.Id;
            row.Name = link.Name;
            row.Active = link.IsActive;
            row.Editable = link.Id == EditableId;
        }

        private bool IsChannel => _supergroup?.IsChannel ?? false;

        private bool IsPublic => _isPublic;

        private string LinkPrefix => _linkPrefix;

        // Pasted over everything, a whole link is as good as its name.
        private string Username
        {
            get => _username;
            set
            {
                var username = value.Trim();
                if (username.StartsWith(_linkPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    username = username.Substring(_linkPrefix.Length);
                }

                var changed = _username != username;

                _username = username;
                RaisePropertyChanged();

                if (changed)
                {
                    ValidateUsername();
                    ReadLinks();
                    ShowDone();
                }
            }
        }

        private bool IsChecking => _isChecking;

        private string AvailableInfo => _isAvailable ? string.Format(Strings.LinkAvailable, _username) : string.Empty;

        private IReadOnlyList<LoomSpan> UsernameError => _usernameError;

        private string InviteLink => _inviteLink;

        private bool HasLinkedChat => _supergroup != null && _supergroup.HasLinkedChat && !_supergroup.IsChannel;

        private bool CanJoinToSend => HasLinkedChat;

        // TDLib refuses join requests for a channel as a whole, only its invite links can ask for them.
        private bool CanApprove => !IsChannel && (!HasLinkedChat || _joinToSendMessages);

        private bool JoinToSendMessages
        {
            get => _joinToSendMessages;
            set
            {
                if (Set(ref _joinToSendMessages, value))
                {
                    ReadJoin();
                }
            }
        }

        private bool JoinByRequest
        {
            get => _joinByRequest;
            set => Set(ref _joinByRequest, value);
        }

        private IReadOnlyList<LoomSpan> JoinInfo => _joinInfo;

        private bool HasProtectedContent
        {
            get => _hasProtectedContent;
            set => Set(ref _hasProtectedContent, value);
        }

        // A public chat needs a name known to be free, unless it keeps the links it has.
        private bool CanSave => !_saving
            && _chat != null
            && (!_isPublic || _isAvailable || (_originalIsPublic && _username == _originalUsername));

        private void ShowDone()
        {
            Host?.ShowAction(true, CanSave);
        }

        protected override bool StaysLoaded => true;

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _left = false;

            if (parameter is SupergroupEditTypeArgs args)
            {
                _navigateToChat = args.IsNewChat;
                parameter = args.ChatId;
            }

            if (parameter is long chatId && ClientService.TryGetChat(chatId, out Chat chat))
            {
                ReadChat(chat);

                if (!_originalIsPublic)
                {
                    LoadPublicLimit();
                }
            }

            ShowDone();
            return Task.CompletedTask;
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _left = !suspending;
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateSupergroup>(this, Handle)
                .Subscribe<UpdateSupergroupFullInfo>(Handle)
                .Subscribe<UpdateBasicGroupFullInfo>(Handle)
                .Subscribe<UpdateChatHasProtectedContent>(Handle);
        }

        private void Handle(UpdateSupergroup update)
        {
            if (_chat?.Type is ChatTypeSupergroup type && type.SupergroupId == update.Supergroup.Id)
            {
                BeginOnUIThread(() => ReadSupergroup(update.Supergroup));
            }
        }

        private void Handle(UpdateSupergroupFullInfo update)
        {
            if (_chat?.Type is ChatTypeSupergroup type && type.SupergroupId == update.SupergroupId)
            {
                BeginOnUIThread(() => ReadFullInfo(update.SupergroupFullInfo.InviteLink, update.SupergroupFullInfo.GuardBotUserId));
            }
        }

        private void Handle(UpdateBasicGroupFullInfo update)
        {
            if (_chat?.Type is ChatTypeBasicGroup type && type.BasicGroupId == update.BasicGroupId)
            {
                BeginOnUIThread(() => ReadFullInfo(update.BasicGroupFullInfo.InviteLink, 0));
            }
        }

        private void Handle(UpdateChatHasProtectedContent update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(() => ReadProtectedContent(update.HasProtectedContent));
            }
        }

        #region Reading

        private void ReadChat(Chat chat)
        {
            if (_chat?.Id != chat.Id)
            {
                _chat = chat;
                _supergroup = null;
                _inviteLink = string.Empty;
                _hasFullInfo = false;
                _hasRequestedInviteLink = false;
                RaisePropertyChanged(nameof(InviteLink));
            }

            ReadProtectedContent(chat.HasProtectedContent);

            if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                ReadSupergroup(supergroup);

                if (ClientService.TryGetSupergroupFull(chat, out SupergroupFullInfo fullInfo))
                {
                    ReadFullInfo(fullInfo.InviteLink, fullInfo.GuardBotUserId);
                }
                else
                {
                    ClientService.Send(new GetSupergroupFullInfo(supergroup.Id));
                }
            }
            else if (ClientService.TryGetBasicGroup(chat, out BasicGroup basicGroup))
            {
                ReadJoin();

                if (ClientService.TryGetBasicGroupFull(chat, out BasicGroupFullInfo fullInfo))
                {
                    ReadFullInfo(fullInfo.InviteLink, 0);
                }
                else
                {
                    ClientService.Send(new GetBasicGroupFullInfo(basicGroup.Id));
                }
            }

            Host?.Title = IsChannel ? Strings.ChannelSettingsTitle : Strings.GroupSettingsTitle;
        }

        // The chat updates for many reasons while the page is open, and none is to undo what wasn't saved yet.
        private void ReadSupergroup(Supergroup supergroup)
        {
            _supergroup = supergroup;

            var isPublic = supergroup.HasActiveUsername();
            var username = supergroup.EditableUsername();

            if (_isPublic == _originalIsPublic)
            {
                _isPublic = isPublic;
            }

            if (_username == _originalUsername)
            {
                _username = username;
            }

            if (_joinToSendMessages == _originalJoinToSendMessages)
            {
                _joinToSendMessages = supergroup.JoinToSendMessages;
            }

            if (_joinByRequest == _originalJoinByRequest)
            {
                _joinByRequest = supergroup.JoinByRequest;
            }

            _originalIsPublic = isPublic;
            _originalUsername = username;
            _originalJoinToSendMessages = supergroup.JoinToSendMessages;
            _originalJoinByRequest = supergroup.JoinByRequest;

            if (_username == _originalUsername)
            {
                ShowStatus();
            }

            RaisePropertyChanged(nameof(IsChannel));
            RaisePropertyChanged(nameof(IsPublic));
            RaisePropertyChanged(nameof(Username));
            RaisePropertyChanged(nameof(JoinToSendMessages));
            RaisePropertyChanged(nameof(JoinByRequest));

            ReadJoin();
            ReadLinks();
            ShowDone();
        }

        private void ReadFullInfo(ChatInviteLink? inviteLink, long guardBotUserId)
        {
            _hasFullInfo = true;
            _guardBotUserId = guardBotUserId;

            if (inviteLink != null)
            {
                _inviteLink = inviteLink.InviteLink;
                RaisePropertyChanged(nameof(InviteLink));
            }

            ReadJoin();
            RequestInviteLink();
        }

        private void ReadProtectedContent(bool value)
        {
            if (_hasProtectedContent == _originalHasProtectedContent)
            {
                _hasProtectedContent = value;
            }

            _originalHasProtectedContent = value;
            RaisePropertyChanged(nameof(HasProtectedContent));
        }

        private void ReadJoin()
        {
            string info;
            if (HasLinkedChat)
            {
                info = _joinToSendMessages
                    ? Strings.ChannelSettingsJoinRequestInfo
                    : Strings.ChannelSettingsJoinToSendInfo;
            }
            else if (ClientService.TryGetUser(_guardBotUserId, out User guardBot) && guardBot.HasActiveUsername(out string username))
            {
                info = string.Format(IsChannel
                    ? Strings.ChannelSettingsJoinRequestInfoManagedBy
                    : _isPublic
                    ? Strings.GroupPublicSettingsJoinRequestInfoManagedBy
                    : Strings.GroupPrivateSettingsJoinRequestInfoManagedBy, "@" + username);
            }
            else
            {
                info = IsChannel
                    ? Strings.ChannelSettingsJoinRequestInfo2
                    : _isPublic
                    ? Strings.GroupPublicSettingsJoinRequestInfo2
                    : Strings.GroupPrivateSettingsJoinRequestInfo2;
            }

            _joinInfo = LoomMarkdown.Spans(info, "guard");

            RaisePropertyChanged(nameof(CanJoinToSend));
            RaisePropertyChanged(nameof(CanApprove));
            RaisePropertyChanged(nameof(JoinInfo));
        }

        // The link being edited shows what is typed for it.
        private void ReadLinks()
        {
            var items = new List<UsernameLink>();
            var usernames = _supergroup?.Usernames;

            if (usernames != null && usernames.ActiveUsernames.Count + usernames.DisabledUsernames.Count > 1)
            {
                AddLinks(items, usernames.ActiveUsernames, true);
                AddLinks(items, usernames.DisabledUsernames, false);
            }

            _links.ReplaceDiff(items);

            // The diff keeps the old record of a link that stays.
            for (int i = 0; i < items.Count && i < _links.Count; i++)
            {
                if (_links[i] != items[i])
                {
                    _links[i] = items[i];
                }
            }
        }

        private void AddLinks(List<UsernameLink> items, IReadOnlyList<string> usernames, bool active)
        {
            foreach (var username in usernames)
            {
                items.Add(username == _originalUsername
                    ? new UsernameLink(EditableId, _username, active)
                    : new UsernameLink(username, username, active));
            }
        }

        // Asked for once: a link made this way isn't the chat's primary one, so the full info may never have it.
        private async void RequestInviteLink()
        {
            if (_chat is not Chat chat || !_hasFullInfo || _hasRequestedInviteLink || _isPublic || _originalIsPublic || _inviteLink.Length > 0)
            {
                return;
            }

            _hasRequestedInviteLink = true;

            var response = await ClientService.SendAsync(new CreateChatInviteLink(chat.Id, string.Empty, 0, 0, false));
            if (response is ChatInviteLink inviteLink && _chat?.Id == chat.Id && _inviteLink.Length == 0)
            {
                _inviteLink = inviteLink.InviteLink;
                RaisePropertyChanged(nameof(InviteLink));
            }
        }

        #endregion

        #region Public or private

        private async void ChoosePublic()
        {
            if (_isPublic || _isCheckingLimit)
            {
                return;
            }

            if (_hasTooManyPublicChats)
            {
                // The popup lets the user make another chat private, so the limit may be gone since.
                _isCheckingLimit = true;
                await LoadPublicLimitAsync();
                _isCheckingLimit = false;

                if (_hasTooManyPublicChats)
                {
                    ShowPublicLimit();
                    return;
                }
            }

            SetIsPublic(true);

            // Reaching the limit cleared the answer for the name that is still in the field.
            if (!_isAvailable && _usernameError.Count == 0)
            {
                ValidateUsername();
            }
        }

        private void ChoosePrivate()
        {
            SetIsPublic(false);
        }

        private void SetIsPublic(bool value)
        {
            if (Set(ref _isPublic, value, nameof(IsPublic)))
            {
                ReadJoin();
                ShowDone();
                RequestInviteLink();
            }
        }

        private async void LoadPublicLimit()
        {
            await LoadPublicLimitAsync();

            if (_hasTooManyPublicChats && _isPublic)
            {
                ShowPublicLimit();
            }
        }

        private async Task LoadPublicLimitAsync()
        {
            var response = await ClientService.SendAsync(new CheckChatUsername(CheckedChatId, "username"));
            _hasTooManyPublicChats = response is CheckChatUsernameResultPublicChatsTooMany;
        }

        private void ShowPublicLimit()
        {
            if (_left)
            {
                return;
            }

            if (!_originalIsPublic)
            {
                SetIsPublic(false);
            }

            NavigationService.ShowLimitReached(new PremiumLimitTypeCreatedPublicChatCount());
        }

        // A basic group has no username to check for: it is upgraded to a new chat first.
        private long CheckedChatId => _chat?.Type is ChatTypeSupergroup ? _chat.Id : 0;

        #endregion

        #region Username

        private void ValidateUsername()
        {
            _check.Cancel();

            if (_username == _originalUsername || _username.Length == 0)
            {
                ShowStatus();
            }
            else if (GetInvalidReason(_username) is string reason)
            {
                ShowError(reason);
            }
            else
            {
                ShowStatus(isChecking: true);
                _check.Set(_username);
            }
        }

        private static string? GetInvalidReason(string username)
        {
            if (username.Length < MinUsernameLength)
            {
                return Strings.UsernameInvalidShort;
            }
            else if (username.Length > MaxUsernameLength)
            {
                return Strings.UsernameInvalidLong;
            }
            else if (username[0] is >= '0' and <= '9')
            {
                return Strings.UsernameInvalidStartNumber;
            }

            foreach (var symbol in username)
            {
                if (!MessageHelper.IsValidUsernameSymbol(symbol))
                {
                    return Strings.UsernameInvalid;
                }
            }

            return null;
        }

        private void ShowStatus(bool isChecking = false, bool isAvailable = false, IReadOnlyList<LoomSpan>? error = null)
        {
            _isChecking = isChecking;
            _isAvailable = isAvailable;
            _usernameError = error ?? Array.Empty<LoomSpan>();

            RaisePropertyChanged(nameof(IsChecking));
            RaisePropertyChanged(nameof(AvailableInfo));
            RaisePropertyChanged(nameof(UsernameError));
        }

        private void ShowError(string error)
        {
            ShowStatus(error: new[] { new LoomSpan(error, 400, false) });
        }

        private async void CheckAvailability(string username)
        {
            if (!_isChecking || username != _username)
            {
                return;
            }

            var response = await ClientService.SendAsync(new CheckChatUsername(CheckedChatId, username));

            // The answer to a name that isn't in the field anymore.
            if (!_isChecking || username != _username)
            {
                return;
            }

            if (response is CheckChatUsernameResultOk)
            {
                ShowStatus(isAvailable: true);
            }
            else if (response is CheckChatUsernameResultUsernameInvalid)
            {
                ShowError(Strings.UsernameInvalid);
            }
            else if (response is CheckChatUsernameResultUsernameOccupied)
            {
                ShowError(Strings.UsernameInUse);
            }
            else if (response is CheckChatUsernameResultUsernamePurchasable)
            {
                ShowStatus(error: LoomMarkdown.Spans(Strings.UsernameInUsePurchase, "fragment"));
            }
            else if (response is CheckChatUsernameResultPublicChatsTooMany)
            {
                ShowStatus();

                _hasTooManyPublicChats = true;
                ShowPublicLimit();
            }
            else if (response is Error error)
            {
                ShowError(error.Message);
            }
            else
            {
                ShowError(Strings.UsernameInvalid);
            }

            ShowDone();
        }

        private void OpenFragment()
        {
            MessageHelper.OpenUrl(ClientService, NavigationService, "https://fragment.com/username/" + _username);
        }

        #endregion

        #region Links

        private void CopyInviteLink()
        {
            MessageHelper.CopyLink(XamlRoot, _inviteLink);
        }

        private void OpenInviteLinks()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(ChatInviteLinksPage), _chat.Id);
            }
        }

        private async void Open(string id)
        {
            var link = Find(id);
            if (link == null || _supergroup is not Supergroup supergroup)
            {
                return;
            }

            var confirm = await ShowPopupAsync(
                link.IsActive ? Strings.UsernameDeactivateLinkProfileMessage : Strings.UsernameActivateLinkProfileMessage,
                link.IsActive ? Strings.UsernameDeactivateLink : Strings.UsernameActivateLink,
                link.IsActive ? Strings.Hide : Strings.Show,
                Strings.Cancel);

            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new ToggleSupergroupUsernameIsActive(supergroup.Id, link.Name, !link.IsActive));
            if (response is Error error)
            {
                ShowToast(error);
            }
        }

        private UsernameLink? Find(string id)
        {
            foreach (var link in _links)
            {
                if (link.Id == id)
                {
                    return link;
                }
            }

            return null;
        }

        // The page takes the drop from this one change, so it has to come before any other update.
        private async void Move(string id, string? before)
        {
            var (from, to) = PlacesOf(_links, x => x.Id == id, before == null ? null : x => x.Id == before);

            if (_supergroup is not Supergroup supergroup || from < 0 || to < 0 || from >= _links.Count || to >= _links.Count)
            {
                return;
            }

            _links.Move(from, to);

            var order = new MutableVector<string>();

            foreach (var link in _links)
            {
                if (link.IsActive)
                {
                    order.Add(link.Id == EditableId ? _originalUsername : link.Name);
                }
            }

            var response = await ClientService.SendAsync(new ReorderSupergroupActiveUsernames(supergroup.Id, order));
            if (response is Error error)
            {
                ReadLinks();
                ShowToast(error);
            }
        }

        private void OpenGuardBot()
        {
            if (_chat != null && _guardBotUserId != 0)
            {
                ShowPopup(new SupergroupEditAdministratorPopup(), new SupergroupEditMemberArgs(_chat.Id, new MessageSenderUser(_guardBotUserId)));
            }
        }

        #endregion

        #region Saving

        protected override async void OnAction()
        {
            if (!CanSave)
            {
                return;
            }

            _saving = true;
            ShowDone();

            var saved = await SaveAsync();

            _saving = false;
            ShowDone();

            // Going back once more would close the page the user went to meanwhile.
            if (!saved || _left)
            {
                return;
            }

            if (_navigateToChat)
            {
                NavigationService.NavigateToChat(_chat);
            }
            else
            {
                NavigationService.GoBack();
            }
        }

        private async Task<bool> SaveAsync()
        {
            // Read before the first request: its update changes what the page shows for the rest.
            var isPublic = _isPublic;
            var username = isPublic ? _username : string.Empty;
            var joinToSendMessages = _joinToSendMessages;
            var joinByRequest = _joinByRequest;
            var hasProtectedContent = _hasProtectedContent;

            // A basic group has neither a username nor join requests of its own.
            if (_chat?.Type is ChatTypeBasicGroup && (username.Length > 0 || joinByRequest))
            {
                var upgraded = await UpgradeAsync(_chat);
                if (!upgraded)
                {
                    return false;
                }
            }

            if (_chat is not Chat chat)
            {
                return false;
            }

            if (chat.HasProtectedContent != hasProtectedContent)
            {
                var response = await ClientService.SendAsync(new ToggleChatHasProtectedContent(chat.Id, hasProtectedContent));
                if (response is Error error)
                {
                    ShowToast(error);
                    return false;
                }
            }

            if (!ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                return chat.Type is ChatTypeBasicGroup;
            }

            // Before join requests, which a public channel can't have.
            var saved = await SaveUsernameAsync(supergroup, isPublic, username);
            if (!saved)
            {
                return false;
            }

            var hasLinkedChat = supergroup.HasLinkedChat && !supergroup.IsChannel;
            if (hasLinkedChat && supergroup.JoinToSendMessages != joinToSendMessages)
            {
                var response = await ClientService.SendAsync(new ToggleSupergroupJoinToSendMessages(supergroup.Id, joinToSendMessages));
                if (response is Error error)
                {
                    ShowToast(error);
                    return false;
                }
            }

            var canApprove = !supergroup.IsChannel && (!hasLinkedChat || joinToSendMessages);
            if (canApprove && supergroup.JoinByRequest != joinByRequest)
            {
                return await SaveJoinByRequestAsync(chat, supergroup, joinByRequest);
            }

            return true;
        }

        // The page is on the new chat from here on, so that saving again after an error doesn't upgrade it twice.
        private async Task<bool> UpgradeAsync(Chat oldChat)
        {
            var response = await ClientService.SendAsync(new UpgradeBasicGroupChatToSupergroupChat(oldChat.Id));
            if (response is Chat newChat && newChat.Type is ChatTypeSupergroup)
            {
                NavigationService.ReplaceChatInBackStack(oldChat.Id, newChat.Id);
                ReadChat(newChat);
                return true;
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }

            return false;
        }

        private async Task<bool> SaveUsernameAsync(Supergroup supergroup, bool isPublic, string username)
        {
            var editable = supergroup.EditableUsername();
            var disableOthers = !isPublic && HasOtherActiveUsername(supergroup, editable);

            if (username != editable)
            {
                var response = await ClientService.SendAsync(new SetSupergroupUsername(supergroup.Id, username));
                if (response is Error error)
                {
                    if (error.MessageEquals(ErrorType.CHANNELS_ADMIN_PUBLIC_TOO_MUCH))
                    {
                        _hasTooManyPublicChats = true;
                        ShowPublicLimit();
                    }
                    else
                    {
                        ShowToast(error);
                    }

                    return false;
                }
            }

            // The other links keep a chat public without the one that can be edited. They go last, so that an error
            // above leaves them as they were.
            if (disableOthers)
            {
                var response = await ClientService.SendAsync(new DisableAllSupergroupUsernames(supergroup.Id));
                if (response is Error error)
                {
                    ShowToast(error);
                    return false;
                }
            }

            return true;
        }

        private static bool HasOtherActiveUsername(Supergroup supergroup, string editable)
        {
            if (supergroup.Usernames != null)
            {
                foreach (var username in supergroup.Usernames.ActiveUsernames)
                {
                    if (username != editable)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private async Task<bool> SaveJoinByRequestAsync(Chat chat, Supergroup supergroup, bool joinByRequest)
        {
            var response = await ClientService.SendAsync(new GetChatInviteLinks(chat.Id, ClientService.Options.MyId, false, 0, string.Empty, 1));
            if (response is ChatInviteLinks inviteLinks)
            {
                var fullInfo = ClientService.GetSupergroupFull(chat);
                fullInfo ??= await ClientService.SendAsync(new GetSupergroupFullInfo(supergroup.Id)) as SupergroupFullInfo;

                var message = supergroup.IsChannel
                    ? Locale.Declension(joinByRequest ? Strings.R.ApproveNewMembersEnableForLinksChannel : Strings.R.ApproveNewMembersDisableForLinksChannel, inviteLinks.TotalCount)
                    : Locale.Declension(joinByRequest ? Strings.R.ApproveNewMembersEnableForLinks : Strings.R.ApproveNewMembersDisableForLinks, inviteLinks.TotalCount);

                var confirm = await ShowPopupAsync(message, Strings.ApproveNewMembersApplyToLinksTitle, Strings.ApproveNewMembersApplyToLinksApply, Strings.ApproveNewMembersApplyToLinksDontApply);

                response = await ClientService.SendAsync(new ToggleSupergroupJoinByRequest(supergroup.Id, joinByRequest, fullInfo?.GuardBotUserId ?? 0, confirm == ModalPopupResult.Primary));
            }

            if (response is Error error)
            {
                ShowToast(error);
                return false;
            }

            return true;
        }

        #endregion
    }
}
