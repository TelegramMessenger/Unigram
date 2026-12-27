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
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Native;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Supergroups;
using Telegram.Views.Chats;
using Telegram.Views.Chats.Popups;
using Telegram.Views.Popups;
using Telegram.Views.Supergroups.Popups;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public sealed partial class SupergroupEditPage : LoomHostedPage
    {
        public SupergroupEditPage()
        {
            Title = Strings.ChannelEdit;
            UseAction(Strings.Done);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SupergroupEditView>();

        // A page at its top is made anew by going back, which would lose what isn't saved yet.
        public override HostedPagePositionBase? GetPosition()
        {
            var position = base.GetPosition();
            if (position == null && DataContext is SupergroupEditView { HasChanged: true } view)
            {
                return new HostedPageListViewPosition(view, 0, string.Empty);
            }

            return position;
        }
    }

    [LoomPage("SupergroupEditPage.loom")]
    public sealed partial class SupergroupEditView : LoomPageBase, IHandle
    {
        private const int WelcomeMessageLength = 10;

        private Chat? _chat;

        // One pair or the other, by the chat's type. The full info is missing until TDLib has answered.
        private Supergroup? _supergroup;
        private SupergroupFullInfo? _supergroupFull;
        private BasicGroup? _basicGroup;
        private BasicGroupFullInfo? _basicGroupFull;

        private string _name = string.Empty;
        private string _about = string.Empty;
        private bool _isAllHistoryAvailable;

        // What TDLib has, to tell what the user has changed from it.
        private string _originalName = string.Empty;
        private string _originalAbout = string.Empty;
        private bool _originalIsAllHistoryAvailable;

        private bool _hasAutomaticTranslation;
        private bool _isTranslationLocked;
        private bool _isChangingTranslation;
        private ChatBoostStatus? _boostStatus;

        private int? _inviteLinkCount;
        private long _requestedCommunityId;

        private bool _saving;

        public SupergroupEditView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        private long ChatId => _chat?.Id ?? 0;

        private bool IsChannel => _supergroup != null && _supergroup.IsChannel;

        private bool IsCreator => (_supergroup?.Status ?? _basicGroup?.Status) is ChatMemberStatusCreator;

        private bool IsPublic => _supergroup != null && _supergroup.HasActiveUsername();

        private bool CanChangeInfo => _chat != null
            && (_supergroup != null ? _supergroup.CanChangeInfo(_chat) : _basicGroup != null && _basicGroup.CanChangeInfo(_chat));

        // TDLib takes the colors and the translation from administrators only, whatever the members may change.
        private bool IsInfoAdministrator => _supergroup?.Status is ChatMemberStatusCreator or ChatMemberStatusAdministrator { Rights.CanChangeInfo: true };

        // An answer or an update may come once the page was left. Opening the view reads everything again.
        private void Raise(string propertyName)
        {
            if (IsOpen)
            {
                RaisePropertyChanged(propertyName);
            }
        }

        #region Name and description

        private string Name
        {
            get => _name;
            set
            {
                if (Set(ref _name, value))
                {
                    ShowDone();
                }
            }
        }

        private string About
        {
            get => _about;
            set => Set(ref _about, value);
        }

        // Not before the description is known: one typed over it unseen would replace it.
        private bool CanChangeAbout => CanChangeInfo && (_supergroupFull != null || _basicGroupFull != null);

        private void SetPhoto()
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ChoosePhoto, Strings.ChoosePhotoOrVideo, Icons.Image);
            flyout.CreateFlyoutItem(CreatePhoto, Strings.StickersName, Icons.Sticker);

            ShowMenuUnder(flyout, "photo"u8);
        }

        private async void ChoosePhoto()
        {
            if (_chat != null)
            {
                await Session.Resolve<IProfilePhotoService>().SetPhotoAsync(NavigationService, _chat.Id);
            }
        }

        private async void CreatePhoto()
        {
            if (_chat != null)
            {
                await Session.Resolve<IProfilePhotoService>().CreatePhotoAsync(NavigationService, _chat.Id);
            }
        }

        #endregion

        #region Type, history, color, topics

        private bool HasType => IsCreator;

        private string TypeInfo
        {
            get
            {
                if (IsPublic)
                {
                    return IsChannel ? Strings.TypePublic : Strings.TypePublicGroup;
                }

                var hasProtectedContent = _chat != null && _chat.HasProtectedContent;

                if (IsChannel)
                {
                    return hasProtectedContent ? Strings.TypePrivateRestrictedForwards : Strings.TypePrivate;
                }

                return hasProtectedContent ? Strings.TypePrivateGroupRestrictedForwards : Strings.TypePrivateGroup;
            }
        }

        private bool HasLinkedChat => IsCreator && _supergroup != null && (_supergroup.IsChannel || _supergroup.HasLinkedChat);

        private string LinkedChat
        {
            get
            {
                if (_supergroupFull == null)
                {
                    return _supergroup != null && _supergroup.HasLinkedChat ? string.Empty : Strings.DiscussionInfoShort;
                }

                if (ClientService.TryGetChat(_supergroupFull.LinkedChatId, out Chat linkedChat) && ClientService.TryGetSupergroup(linkedChat, out Supergroup linkedSupergroup))
                {
                    return linkedSupergroup.HasActiveUsername(out string username)
                        ? "@" + username
                        : linkedChat.Title;
                }

                return Strings.DiscussionInfoShort;
            }
        }

        // Everyone can read the history of a public group, and of one with a linked channel, and TDLib refuses
        // to hide it in one with topics. The box waits for the full info, so as not to show a value that isn't
        // the group's.
        private bool HasHistory => _supergroup != null
            ? _supergroupFull != null && CanChangeInfo && !IsPublic && !_supergroup.IsChannel && !_supergroup.HasLinkedChat && !_supergroup.IsForum && !_supergroup.IsDirectMessagesGroup
            : IsCreator;

        // The index in the box: 0 is visible, 1 is hidden.
        private int History
        {
            get => _isAllHistoryAvailable ? 0 : 1;
            set
            {
                if (value is 0 or 1)
                {
                    Set(ref _isAllHistoryAvailable, value == 0);
                }
            }
        }

        private bool HasColor => IsInfoAdministrator && IsPremiumAvailable;

        // Only a channel writes under its own name.
        private IReadOnlyList<string> NameColors => _chat != null && IsChannel
            ? LoomColors.OfName(ClientService, _chat.AccentColorId)
            : Array.Empty<string>();

        private IReadOnlyList<string> ProfileColors => _chat != null
            ? LoomColors.OfProfile(ClientService, _chat.ProfileAccentColorId)
            : Array.Empty<string>();

        private bool HasTopics => IsCreator && (_supergroup == null || (!_supergroup.IsChannel && !_supergroup.HasLinkedChat));

        private string Topics => _supergroup != null && _supergroup.IsForum ? Strings.TopicsEnabled : Strings.TopicsDisabled;

        private void OpenType()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupEditTypePage), _chat.Id);
            }
        }

        private void OpenLinkedChat()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupEditLinkedChatPage), _chat.Id);
            }
        }

        private void OpenColor()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupProfileColorPage), _chat.Id);
            }
        }

        private void OpenTopics()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupTopicsPage), _chat.Id);
            }
        }

        #endregion

        #region Automatic translation

        private bool CanTranslate => IsChannel && IsInfoAdministrator;

        private bool HasAutomaticTranslation => _hasAutomaticTranslation;

        private bool IsTranslationLocked => _isTranslationLocked;

        private async void LoadBoostStatus(Chat chat)
        {
            var response1 = await ClientService.SendAsync(new GetChatBoostFeatures(true));
            if (response1 is not ChatBoostFeatures features)
            {
                return;
            }

            var response2 = await ClientService.SendAsync(new GetChatBoostStatus(chat.Id));
            if (response2 is ChatBoostStatus boostStatus && _chat?.Id == chat.Id)
            {
                _boostStatus = boostStatus;
                _isTranslationLocked = boostStatus.Level < features.MinAutomaticTranslationBoostLevel;
                Raise(nameof(IsTranslationLocked));
            }
        }

        private async void ChangeTranslation()
        {
            if (_isChangingTranslation || _chat is not Chat chat || _supergroup is not Supergroup supergroup || _boostStatus is not ChatBoostStatus boostStatus)
            {
                return;
            }

            _isChangingTranslation = true;
            await ChangeTranslationAsync(chat, supergroup, boostStatus);
            _isChangingTranslation = false;
        }

        private async Task ChangeTranslationAsync(Chat chat, Supergroup supergroup, ChatBoostStatus boostStatus)
        {
            var response1 = await ClientService.SendAsync(new GetChatBoostFeatures(true));
            if (response1 is not ChatBoostFeatures features)
            {
                return;
            }

            if (boostStatus.Level >= features.MinAutomaticTranslationBoostLevel)
            {
                var value = !_hasAutomaticTranslation;
                _hasAutomaticTranslation = value;
                Raise(nameof(HasAutomaticTranslation));

                var response = await ClientService.SendAsync(new ToggleSupergroupHasAutomaticTranslation(supergroup.Id, value));
                if (response is Error error && _chat?.Id == chat.Id)
                {
                    _hasAutomaticTranslation = supergroup.HasAutomaticTranslation;
                    Raise(nameof(HasAutomaticTranslation));
                    ShowToast(error);
                }
            }
            else
            {
                var response2 = await ClientService.SendAsync(new GetAvailableChatBoostSlots());
                if (response2 is ChatBoostSlots slots && IsOpen)
                {
                    ShowPopup(new ChatBoostFeaturesPopup(ClientService, NavigationService, chat, boostStatus, slots, features, ChatBoostFeature.AutoTranslate, features.MinAutomaticTranslationBoostLevel));
                }
            }
        }

        #endregion

        #region Direct messages

        private sealed record Badge(string Text, int Weight, bool Italic, string? Image = null);

        private sealed record Brief(string Text, int Weight, bool Italic, bool Spoiler = false, LoomArgument? Foreground = null, string? Image = null);

        private sealed record DirectChat(
            long Id,
            string Name,
            bool Fake,
            bool Scam,
            bool Verified,
            bool Premium,
            long EmojiStatus,
            long EmojiStatusColor,
            long BotVerification,
            bool Direct,
            bool Muted,
            string Time,
            IReadOnlyList<Brief> Brief,
            bool IsUnread,
            string Unread,
            string Mention,
            string MentionColor,
            string Description);

        // The full info still has the chat for a moment once it was turned off.
        private long DirectChatId => _supergroupFull == null || (_supergroup!.IsChannel && !_supergroup.HasDirectMessagesGroup)
            ? 0
            : _supergroupFull.DirectMessagesChatId;

        private bool HasDirectMessages => IsCreator && IsChannel;

        private IReadOnlyList<Badge> DirectMessages
        {
            get
            {
                // And doesn't have it yet once it was turned on.
                if (_supergroupFull == null || (_supergroup!.HasDirectMessagesGroup && _supergroupFull.DirectMessagesChatId == 0))
                {
                    return Array.Empty<Badge>();
                }

                if (!ClientService.TryGetChat(DirectChatId, out Chat directChat))
                {
                    return new[] { new Badge(Strings.PostSuggestionsOff, 400, false) };
                }

                var price = ClientService.PaidMessageStarCount(directChat);
                if (price > 0)
                {
                    return new[]
                    {
                        new Badge(string.Empty, 400, false, nameof(Icons.PremiumStar)),
                        new Badge(" " + price.ToString("N0"), 400, false)
                    };
                }

                return new[] { new Badge(Strings.PostSuggestionsFree, 400, false) };
            }
        }

        // A screen reader can't read the star.
        private string DirectMessagesDescription
        {
            get
            {
                var badges = DirectMessages;
                if (badges.Count == 0)
                {
                    return string.Empty;
                }

                return ClientService.TryGetChat(DirectChatId, out Chat directChat) && ClientService.PaidMessageStarCount(directChat) is > 0 and var price
                    ? Locale.Declension(Strings.R.StarsCount, price)
                    : badges[0].Text;
            }
        }

        // The chat of a channel's direct messages, or the channel of the chat, or nothing.
        private IReadOnlyList<DirectChat> DirectChats => ClientService.TryGetChat(DirectChatId, out Chat chat)
            ? new[] { DirectChatOf(chat) }
            : Array.Empty<DirectChat>();

        private DirectChat DirectChatOf(Chat chat)
        {
            var peer = LoomPeer.Of(ClientService, chat);
            var brief = BriefOf(chat);
            var time = chat.LastMessage != null ? Converters.Formatter.DateExtended(chat.LastMessage.Date) : string.Empty;
            var muted = ClientService.Notifications.IsMuted(chat);
            var unreadCount = chat.ViewAsTopics ? ClientService.UnreadTopicCount(chat.Id) : chat.UnreadCount;

            // The mention's own badge says it all when it is the one unread message.
            var isUnread = (unreadCount > 0 || chat.IsMarkedAsUnread)
                && !(unreadCount == 1 && chat.UnreadMentionCount == 1 && chat.LastMessage?.ContainsUnreadMention is true);

            var (mention, mentionColor) = chat.UnreadMentionCount > 0
                ? (nameof(Icons.MentionFilled), "#007aff")
                : chat.UnreadReactionCount > 0
                ? (nameof(Icons.HeartFilled), "#ff2d55")
                : chat.UnreadPollVoteCount > 0
                ? (nameof(Icons.PollFilled), "#af52de")
                : (string.Empty, string.Empty);

            var description = new List<string>();

            if (peer.Verified)
            {
                description.Add(Strings.AccDescrVerified);
            }

            if (peer.Scam)
            {
                description.Add(Strings.ScamMessage);
            }
            else if (peer.Fake)
            {
                description.Add(Strings.FakeMessage);
            }

            if (unreadCount > 0)
            {
                description.Add(Locale.Declension(Strings.R.NewMessages, unreadCount));
            }

            if (chat.UnreadMentionCount > 0)
            {
                description.Add(Locale.Declension(Strings.R.AccDescrMentionCount, chat.UnreadMentionCount));
            }

            if (chat.UnreadReactionCount > 0)
            {
                description.Add(Strings.AccDescrMentionReaction);
            }

            if (muted)
            {
                description.Add(Strings.AccDescrNotificationsMuted);
            }

            if (brief.Count > 0)
            {
                description.Add(string.Concat(brief.Where(x => !x.Spoiler).Select(x => x.Text)));
            }

            if (time.Length > 0)
            {
                description.Add(time);
            }

            return new DirectChat(
                chat.Id,
                peer.Name,
                peer.Fake,
                peer.Scam,
                peer.Verified,
                peer.Premium,
                peer.EmojiStatus,
                peer.EmojiStatusColor,
                peer.BotVerification,
                ClientService.TryGetSupergroup(chat, out Supergroup supergroup) && supergroup.IsDirectMessagesGroup,
                muted,
                time,
                brief,
                isUnread,
                unreadCount > 0 ? unreadCount.ToString() : string.Empty,
                mention,
                mentionColor,
                string.Join(", ", description));
        }

        // The last message or the draft, as ChatCell writes it.
        private IReadOnlyList<Brief> BriefOf(Chat chat)
        {
            var spans = new List<Brief>();

            if (chat.DraftMessage != null)
            {
                var draft = chat.DraftMessage.Content switch
                {
                    DraftMessageContentText text => ChatCell.TrimBriefLabel(text.Text),
                    DraftMessageContentRichMessage richMessage => PageBlockHelper.GetPreviewText(richMessage.Message, false),
                    _ => null
                };

                var isEmpty = string.IsNullOrEmpty(draft?.Text);

                spans.Add(new Brief(isEmpty ? Strings.Draft : Strings.Draft + ": ", 400, false, Foreground: "danger"));
                AddBrief(spans, draft);
            }
            else if (chat.LastMessage != null)
            {
                var message = chat.LastMessage;

                var from = ChatCell.UpdateFromLabel(ClientService, chat, message);
                if (!string.IsNullOrEmpty(from))
                {
                    spans.Add(new Brief(from.Replace('\n', ' '), 400, false, Foreground: "accent"));
                }

                if (message.ForwardInfo != null && !message.IsSaved(ClientService.Options.MyId))
                {
                    spans.Add(new Brief(string.Empty, 400, false, Image: nameof(Icons.ArrowForwardFilled14)));
                    spans.Add(new Brief(" ", 400, false));
                }
                else if (message.ReplyTo is MessageReplyToStory)
                {
                    spans.Add(new Brief(string.Empty, 400, false, Image: nameof(Icons.ArrowStoryFilled14)));
                    spans.Add(new Brief(" ", 400, false));
                }

                MessageContent content = ClientService.TryGetMediaAlbum(chat.Id, message.MediaAlbumId, out MessageAlbumLastMessage album)
                    ? album
                    : message.Content;

                // Media is named by an emoji, for want of its small picture.
                AddBrief(spans, ChatCell.UpdateBriefLabel(content, message.IsOutgoing, true, out _, true));
            }
            else if (chat.LastReadOutboxMessageId != 0 || chat.LastReadInboxMessageId != 0)
            {
                spans.Add(new Brief(Strings.HistoryCleared, 400, false, Foreground: "accent"));
            }

            return spans;
        }

        private static void AddBrief(List<Brief> spans, FormattedText? text)
        {
            if (string.IsNullOrEmpty(text?.Text))
            {
                return;
            }

            var previous = 0;

            // Runs rather than entities, which can be nested and would write their text twice.
            foreach (var run in TextStyleRun.GetRuns(text))
            {
                AddBrief(spans, text!.Text, previous, run.Start, TextStyle.None);
                AddBrief(spans, text.Text, run.Start, run.End, run.Flags);
                previous = run.End;
            }

            AddBrief(spans, text!.Text, previous, text.Text.Length, TextStyle.None);
        }

        private static void AddBrief(List<Brief> spans, string text, int start, int end, TextStyle style)
        {
            if (end > start)
            {
                spans.Add(new Brief(
                    text.Substring(start, end - start).Replace('\n', ' '),
                    (style & TextStyle.Bold) != 0 ? 600 : 400,
                    (style & TextStyle.Italic) != 0,
                    (style & TextStyle.Spoiler) != 0));
            }
        }

        private void RaiseDirectMessages()
        {
            Raise(nameof(DirectMessages));
            Raise(nameof(DirectMessagesDescription));
            Raise(nameof(DirectChats));
        }

        private void OpenDirectMessages()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupDirectMessagesPage), _chat.Id);
            }
        }

        private void OpenDirectChat()
        {
            if (DirectChatId != 0)
            {
                NavigationService.NavigateToChat(DirectChatId);
            }
        }

        #endregion

        #region Members and content

        private string Reactions => _chat?.AvailableReactions switch
        {
            ChatAvailableReactionsAll => Strings.AllReactions,
            ChatAvailableReactionsSome { Reactions.Count: > 0 } some => some.Reactions.Count.ToString("N0"),
            ChatAvailableReactionsSome => Strings.ReactionsOff,
            _ => string.Empty
        };

        private bool HasWelcomeMessage => _supergroup != null
            ? _supergroup.CanSendWelcomeMessages()
            : _basicGroup != null && _basicGroup.CanSendWelcomeMessages();

        private string WelcomeMessage
        {
            get
            {
                var messages = _chat != null ? ClientService.GetWelcomeMessages(_chat.Id) : null;
                if (messages == null || messages.Count == 0)
                {
                    return Strings.WelcomeMessageOff;
                }

                var text = ChatCell.UpdateBriefLabel(messages[0].Content, false, false, out _).Text.Replace('\n', ' ');
                if (text.Length <= WelcomeMessageLength)
                {
                    return text;
                }

                var length = char.IsHighSurrogate(text[WelcomeMessageLength - 1])
                    ? WelcomeMessageLength - 1
                    : WelcomeMessageLength;

                return text.Substring(0, length) + "...";
            }
        }

        private bool HasInviteLinks => _chat != null
            && (_supergroup != null ? _supergroup.CanInviteUsers(_chat) && !IsPublic : _basicGroup != null && _basicGroup.CanInviteUsers(_chat));

        private string InviteLinks => _inviteLinkCount?.ToString("N0") ?? string.Empty;

        private bool HasPermissions => _supergroup != null
            ? !_supergroup.IsChannel && _supergroup.CanRestrictMembers()
            : IsCreator;

        private string Permissions => _chat != null
            ? string.Format("{0}/{1}", _chat.Permissions.Count(), _chat.Permissions.Total())
            : string.Empty;

        private string Administrators => _supergroupFull != null
            ? _supergroupFull.AdministratorCount.ToString("N0")
            : _basicGroupFull != null
            ? _basicGroupFull.Members.Count(x => x.Status is ChatMemberStatusCreator or ChatMemberStatusAdministrator).ToString("N0")
            : string.Empty;

        private string Members => _supergroupFull != null
            ? _supergroupFull.MemberCount.ToString("N0")
            : _basicGroupFull != null
            ? _basicGroupFull.Members.Count.ToString("N0")
            : string.Empty;

        private bool HasRemoved => _supergroup != null;

        private string Removed => _supergroupFull?.BannedCount.ToString("N0") ?? string.Empty;

        private bool HasStatistics => _supergroupFull != null && _supergroupFull.CanGetStatistics;

        private bool HasEventLog => _supergroup != null;

        private bool HasAffiliatePrograms => IsChannel && _supergroup!.CanPostMessages();

        private async void LoadInviteLinkCount(Chat chat)
        {
            var response = await ClientService.SendAsync(new GetChatInviteLinks(chat.Id, ClientService.Options.MyId, false, 0, string.Empty, 1));
            if (response is ChatInviteLinks inviteLinks && _chat?.Id == chat.Id)
            {
                _inviteLinkCount = inviteLinks.TotalCount;
                Raise(nameof(InviteLinks));
            }
        }

        private void OpenReactions()
        {
            if (_chat != null)
            {
                ShowPopup(new SupergroupReactionsPopup(), _chat.Id);
            }
        }

        private void OpenWelcomeMessage()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(ChatWelcomeMessagesPage), _chat.Id);
            }
        }

        private void OpenInviteLinks()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(ChatInviteLinksPage), _chat.Id);
            }
        }

        private void OpenPermissions()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupPermissionsPage), _chat.Id);
            }
        }

        private void OpenAdministrators()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupAdministratorsPage), _chat.Id);
            }
        }

        private void OpenMembers()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupMembersPage), _chat.Id);
            }
        }

        private void OpenRemoved()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupBannedPage), _chat.Id);
            }
        }

        private void OpenStatistics()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(RevenuePage), _chat.Id);
            }
        }

        private void OpenEventLog()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(ChatEventLogPage), _chat.Id);
            }
        }

        private void OpenAffiliatePrograms()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(ChatAffiliatePage), new AffiliateTypeChannel(_chat.Id));
            }
        }

        #endregion

        #region Community

        private long CommunityId => _supergroupFull?.CommunityId ?? 0;

        // A basic group is in no community: adding it to one upgrades it.
        private bool HasCommunity => IsCreator && (_supergroup == null
            || (!_supergroup.IsDirectMessagesGroup && _supergroupFull != null && (CommunityId == 0 || ClientService.TryGetCommunity(CommunityId, out _))));

        private string CommunityName => ClientService.TryGetCommunity(CommunityId, out Community community)
            ? community.Name
            : string.Empty;

        private string CommunityChats => ClientService.TryGetCommunityFull(CommunityId, out CommunityFullInfo fullInfo)
            ? Locale.Declension(Strings.R.Chats, fullInfo.Chats.Count)
            : string.Empty;

        private void ReadCommunity()
        {
            // Asked for once: the answer comes as an update, and an error would be asked for again on every one.
            if (HasCommunity && CommunityId != 0 && CommunityId != _requestedCommunityId && ClientService.TryGetCommunity(CommunityId, out Community community))
            {
                _requestedCommunityId = CommunityId;
                CommunityHelper.TryGetFullInfo(ClientService, community, out _);
            }

            Raise(nameof(HasCommunity));
            Raise(nameof(CommunityId));
            Raise(nameof(CommunityName));
            Raise(nameof(CommunityChats));
        }

        private async void AddToCommunity()
        {
            if (_chat is not Chat chat)
            {
                return;
            }

            await ShowPopupAsync(new CommunityAddPopup(ClientService, NavigationService, chat));

            // Adding a basic group upgrades it, which leaves the page on a chat that is gone.
            if (ClientService.TryGetBasicGroup(chat, out BasicGroup basicGroup) && basicGroup.UpgradedToSupergroupId != 0)
            {
                var response = await ClientService.SendAsync(new CreateSupergroupChat(basicGroup.UpgradedToSupergroupId, false));
                if (response is Chat upgraded)
                {
                    NavigationService.ReplaceChatInBackStack(chat.Id, upgraded.Id);
                    ReadChat(upgraded);
                }
            }
        }

        private void OpenCommunity()
        {
            if (ClientService.TryGetCommunity(CommunityId, out Community community))
            {
                CommunityHelper.Open(NavigationService, community);
            }
        }

        private async void RemoveFromCommunity()
        {
            if (_chat != null && CommunityId != 0)
            {
                await CommunityHelper.RemoveAsync(ClientService, NavigationService, CommunityId, _chat);
            }
        }

        #endregion

        #region Delete

        private bool CanDelete => IsCreator;

        private async void Delete()
        {
            if (_chat is not Chat chat)
            {
                return;
            }

            Logger.Info(chat.Type);

            var response1 = await ClientService.SendAsync(new GetChat(chat.Id));
            var popup = new DeleteChatPopup(ClientService, response1 as Chat ?? chat, null, false, true);

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            Function request = popup.IsChecked
                ? new DeleteChat(chat.Id)
                : new LeaveChat(chat.Id);

            var response2 = await ClientService.SendAsync(request);
            if (response2 is Error error)
            {
                ShowToast(error);
            }
            else
            {
                NavigationService.RemoveChatFromStack(chat.Id);
            }
        }

        #endregion

        #region Reading

        protected override bool StaysLoaded => true;

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is long chatId && ClientService.TryGetChat(chatId, out Chat chat))
            {
                ReadChat(chat);
            }

            ShowDone();
            return Task.CompletedTask;
        }

        private void ReadChat(Chat chat)
        {
            if (_chat?.Id != chat.Id)
            {
                // What was typed holds for the supergroup a basic group has become, and for no other chat.
                if (_chat != null && !IsUpgradeOf(_chat, chat))
                {
                    _name = _originalName = string.Empty;
                    _about = _originalAbout = string.Empty;
                    _isAllHistoryAvailable = _originalIsAllHistoryAvailable = false;
                }

                _chat = chat;
                _supergroup = null;
                _supergroupFull = null;
                _basicGroup = null;
                _basicGroupFull = null;
                _boostStatus = null;
                _isTranslationLocked = false;
                _inviteLinkCount = null;
            }

            _requestedCommunityId = 0;

            ReadName();

            if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                _supergroup = supergroup;
                _hasAutomaticTranslation = supergroup.HasAutomaticTranslation;

                if (ClientService.TryGetSupergroupFull(chat, out SupergroupFullInfo fullInfo))
                {
                    ReadFullInfo(fullInfo);
                }

                // Asked for even so: what the other pages change, direct messages among it, only makes TDLib's
                // own copy expire, and it isn't read again until someone asks.
                ClientService.Send(new GetSupergroupFullInfo(supergroup.Id));
            }
            else if (ClientService.TryGetBasicGroup(chat, out BasicGroup basicGroup))
            {
                _basicGroup = basicGroup;

                if (ClientService.TryGetBasicGroupFull(chat, out BasicGroupFullInfo fullInfo))
                {
                    ReadFullInfo(fullInfo);
                }

                ClientService.Send(new GetBasicGroupFullInfo(basicGroup.Id));
            }

            RaiseChat();

            ClientService.Send(new LoadChatWelcomeMessages(chat.Id));
            LoadInviteLinkCount(chat);

            if (IsChannel)
            {
                LoadBoostStatus(chat);
            }
        }

        private bool IsUpgradeOf(Chat oldChat, Chat newChat)
        {
            return ClientService.TryGetBasicGroup(oldChat, out BasicGroup basicGroup)
                && basicGroup.UpgradedToSupergroupId != 0
                && newChat.Type is ChatTypeSupergroup supergroup
                && supergroup.SupergroupId == basicGroup.UpgradedToSupergroupId;
        }

        // The chat updates for many reasons while the page is open, a photo set from here included,
        // and none is to undo what wasn't saved yet.
        private void ReadName()
        {
            var name = _chat?.Title ?? string.Empty;

            if (_name == _originalName)
            {
                _name = name;
            }

            _originalName = name;
        }

        private void ReadAbout(string? value)
        {
            var about = value ?? string.Empty;

            if (_about == _originalAbout)
            {
                _about = about;
            }

            _originalAbout = about;
        }

        private void ReadFullInfo(SupergroupFullInfo fullInfo)
        {
            if (_isAllHistoryAvailable == _originalIsAllHistoryAvailable)
            {
                _isAllHistoryAvailable = fullInfo.IsAllHistoryAvailable;
            }

            _supergroupFull = fullInfo;
            _originalIsAllHistoryAvailable = fullInfo.IsAllHistoryAvailable;

            ReadAbout(fullInfo.Description);
        }

        private void ReadFullInfo(BasicGroupFullInfo fullInfo)
        {
            _basicGroupFull = fullInfo;

            ReadAbout(fullInfo.Description);
        }

        private void RaiseChat()
        {
            Raise(nameof(ChatId));
            Raise(nameof(Name));
            Raise(nameof(About));
            Raise(nameof(IsChannel));
            Raise(nameof(CanChangeInfo));
            Raise(nameof(CanChangeAbout));
            Raise(nameof(HasType));
            Raise(nameof(TypeInfo));
            Raise(nameof(HasLinkedChat));
            Raise(nameof(LinkedChat));
            Raise(nameof(HasHistory));
            Raise(nameof(History));
            Raise(nameof(HasColor));
            Raise(nameof(NameColors));
            Raise(nameof(ProfileColors));
            Raise(nameof(CanTranslate));
            Raise(nameof(HasAutomaticTranslation));
            Raise(nameof(IsTranslationLocked));
            Raise(nameof(IsPremium));
            Raise(nameof(HasTopics));
            Raise(nameof(Topics));
            Raise(nameof(HasDirectMessages));
            Raise(nameof(Reactions));
            Raise(nameof(HasWelcomeMessage));
            Raise(nameof(WelcomeMessage));
            Raise(nameof(HasInviteLinks));
            Raise(nameof(InviteLinks));
            Raise(nameof(HasPermissions));
            Raise(nameof(Permissions));
            Raise(nameof(Administrators));
            Raise(nameof(Members));
            Raise(nameof(HasRemoved));
            Raise(nameof(Removed));
            Raise(nameof(HasStatistics));
            Raise(nameof(HasEventLog));
            Raise(nameof(HasAffiliatePrograms));
            Raise(nameof(CanDelete));
            RaiseDirectMessages();
            ReadCommunity();
            ShowDone();
        }

        #endregion

        #region Updates

        // The photos follow their own updates.
        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateSupergroup>(this, Handle)
                .Subscribe<UpdateSupergroupFullInfo>(Handle)
                .Subscribe<UpdateBasicGroup>(Handle)
                .Subscribe<UpdateBasicGroupFullInfo>(Handle)
                .Subscribe<UpdateChatTitle>(Handle)
                .Subscribe<UpdateChatPermissions>(Handle)
                .Subscribe<UpdateChatAccentColors>(Handle)
                .Subscribe<UpdateChatAvailableReactions>(Handle)
                .Subscribe<UpdateChatWelcomeMessages>(Handle)
                .Subscribe<UpdateChatLastMessage>(Handle)
                .Subscribe<UpdateChatReadInbox>(Handle)
                .Subscribe<UpdateCommunity>(Handle)
                .Subscribe<UpdateCommunityFullInfo>(Handle);
        }

        private void Handle(UpdateSupergroup update)
        {
            if (_chat?.Type is ChatTypeSupergroup type && type.SupergroupId == update.Supergroup.Id)
            {
                BeginOnUIThread(() => ReadSupergroup(update.Supergroup));
            }
            else if (ClientService.TryGetChat(DirectChatId, out Chat directChat) && directChat.Type is ChatTypeSupergroup directType && directType.SupergroupId == update.Supergroup.Id)
            {
                // It holds the price of a message.
                BeginOnUIThread(RaiseDirectMessages);
            }
        }

        private void ReadSupergroup(Supergroup supergroup)
        {
            if (_supergroup?.Id == supergroup.Id)
            {
                _supergroup = supergroup;
                _hasAutomaticTranslation = supergroup.HasAutomaticTranslation;
                RaiseChat();
            }
        }

        private void Handle(UpdateSupergroupFullInfo update)
        {
            if (_chat?.Type is ChatTypeSupergroup type && type.SupergroupId == update.SupergroupId)
            {
                BeginOnUIThread(() => ReadSupergroupFullInfo(update));
            }
        }

        private void ReadSupergroupFullInfo(UpdateSupergroupFullInfo update)
        {
            if (_supergroup?.Id == update.SupergroupId)
            {
                ReadFullInfo(update.SupergroupFullInfo);
                RaiseChat();
            }
        }

        private void Handle(UpdateBasicGroup update)
        {
            if (_chat?.Type is ChatTypeBasicGroup type && type.BasicGroupId == update.BasicGroup.Id)
            {
                BeginOnUIThread(() => ReadBasicGroup(update.BasicGroup));
            }
        }

        private void ReadBasicGroup(BasicGroup basicGroup)
        {
            if (_basicGroup?.Id == basicGroup.Id)
            {
                _basicGroup = basicGroup;
                RaiseChat();
            }
        }

        private void Handle(UpdateBasicGroupFullInfo update)
        {
            if (_chat?.Type is ChatTypeBasicGroup type && type.BasicGroupId == update.BasicGroupId)
            {
                BeginOnUIThread(() => ReadBasicGroupFullInfo(update));
            }
        }

        private void ReadBasicGroupFullInfo(UpdateBasicGroupFullInfo update)
        {
            if (_basicGroup?.Id == update.BasicGroupId)
            {
                ReadFullInfo(update.BasicGroupFullInfo);
                RaiseChat();
            }
        }

        private void Handle(UpdateChatTitle update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(ReadTitle);
            }
            else if (DirectChatId == update.ChatId)
            {
                BeginOnUIThread(RaiseDirectMessages);
            }
        }

        private void ReadTitle()
        {
            ReadName();
            Raise(nameof(Name));
            ShowDone();
        }

        private void Handle(UpdateChatPermissions update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(RaiseChat);
            }
        }

        // The page of the colors goes back here before TDLib has answered.
        private void Handle(UpdateChatAccentColors update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(RaiseColors);
            }
        }

        private void RaiseColors()
        {
            Raise(nameof(NameColors));
            Raise(nameof(ProfileColors));
        }

        private void Handle(UpdateChatAvailableReactions update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(() => Raise(nameof(Reactions)));
            }
        }

        private void Handle(UpdateChatWelcomeMessages update)
        {
            if (_chat?.Id == update.ChatId)
            {
                BeginOnUIThread(() => Raise(nameof(WelcomeMessage)));
            }
        }

        private void Handle(UpdateChatLastMessage update)
        {
            if (DirectChatId == update.ChatId)
            {
                BeginOnUIThread(RaiseDirectMessages);
            }
        }

        private void Handle(UpdateChatReadInbox update)
        {
            if (DirectChatId == update.ChatId)
            {
                BeginOnUIThread(RaiseDirectMessages);
            }
        }

        private void Handle(UpdateCommunity update)
        {
            if (CommunityId == update.Community.Id)
            {
                BeginOnUIThread(ReadCommunity);
            }
        }

        private void Handle(UpdateCommunityFullInfo update)
        {
            if (CommunityId == update.CommunityId)
            {
                BeginOnUIThread(ReadCommunity);
            }
        }

        #endregion

        #region Saving

        internal bool HasChanged => _name != _originalName
            || _about != _originalAbout
            || _isAllHistoryAvailable != _originalIsAllHistoryAvailable;

        // There from the start, and it can't be pressed while the chat would be left without a name.
        private bool CanSave => !_saving && _chat != null && _name.Trim().Length > 0;

        private void ShowDone()
        {
            Host?.ShowAction(true, CanSave);
        }

        protected override async void OnAction()
        {
            if (!CanSave)
            {
                return;
            }

            _saving = true;
            ShowDone();

            var saved = await SaveAsync(_chat!);

            _saving = false;
            ShowDone();

            if (saved)
            {
                GoBack();
            }
        }

        private async Task<bool> SaveAsync(Chat chat)
        {
            // Read before the first request, whose update brings the originals up to date.
            var name = _name != _originalName ? _name.Trim() : null;
            var about = _about != _originalAbout ? _about.Format() : null;
            var isAllHistoryAvailable = _isAllHistoryAvailable;
            var canChangeHistory = HasHistory;

            if (name != null && name != chat.Title)
            {
                var response = await ClientService.SendAsync(new SetChatTitle(chat.Id, name));
                if (response is Error error)
                {
                    ShowToast(error);
                    return false;
                }
            }

            if (about != null && about != _originalAbout)
            {
                var response = await ClientService.SendAsync(new SetChatDescription(chat.Id, about));
                if (response is Error error)
                {
                    ShowToast(error);
                    return false;
                }
            }

            // Only a supergroup can show its history to new members.
            if (chat.Type is ChatTypeBasicGroup && isAllHistoryAvailable)
            {
                var response = await ClientService.SendAsync(new UpgradeBasicGroupChatToSupergroupChat(chat.Id));
                if (response is Error error)
                {
                    if (error.MessageEquals(ErrorType.CHANNELS_TOO_MUCH))
                    {
                        NavigationService.ShowLimitReached(new PremiumLimitTypeSupergroupCount());
                    }
                    else
                    {
                        AlertsService.ShowAddUserAlert(XamlRoot, error.Message, false);
                    }

                    return false;
                }
                else if (response is Chat { Type: ChatTypeSupergroup upgraded } upgradedChat)
                {
                    // The page is on the new chat from here on, so that saving again after an error doesn't upgrade it twice.
                    NavigationService.ReplaceChatInBackStack(chat.Id, upgradedChat.Id);
                    await ClientService.SendAsync(new GetSupergroupFullInfo(upgraded.SupergroupId));

                    chat = upgradedChat;
                    ReadChat(upgradedChat);
                }
            }

            if (chat.Type is ChatTypeSupergroup supergroup && canChangeHistory && isAllHistoryAvailable != _originalIsAllHistoryAvailable)
            {
                var response = await ClientService.SendAsync(new ToggleSupergroupIsAllHistoryAvailable(supergroup.SupergroupId, isAllHistoryAvailable));
                if (response is Error error)
                {
                    ShowToast(error);
                    return false;
                }
            }

            return true;
        }

        #endregion
    }
}
