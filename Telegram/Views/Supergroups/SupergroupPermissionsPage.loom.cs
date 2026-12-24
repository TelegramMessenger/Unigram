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
using System.Globalization;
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
using Telegram.Views.Supergroups.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public sealed partial class SupergroupPermissionsPage : LoomHostedPage, ISearchablePage
    {
        public SupergroupPermissionsPage()
        {
            Title = Strings.ChannelPermissions;
            UseAction(Strings.Done);
            ShowAction(true);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SupergroupPermissionsView>();

        // A page at its top is made anew by going back, which would lose what isn't saved yet.
        public override HostedPagePositionBase? GetPosition()
        {
            var position = base.GetPosition();
            if (position == null && DataContext is SupergroupPermissionsView { HasChanged: true } view)
            {
                return new HostedPageListViewPosition(view, 0, string.Empty);
            }

            return position;
        }

        public void Search() => (DataContext as SupergroupPermissionsView)?.FocusSearch();
    }

    [LoomPage("SupergroupPermissionsPage.loom")]
    public sealed partial class SupergroupPermissionsView : LoomPageBase, IHandle, IDiffHandler<Td.Api.Object>, ILoomMembersPage
    {
        [Flags]
        private enum Permission
        {
            None = 0,
            BasicMessages = 1 << 0,
            Photos = 1 << 1,
            Videos = 1 << 2,
            OtherMessages = 1 << 3,
            Audios = 1 << 4,
            Documents = 1 << 5,
            VoiceNotes = 1 << 6,
            VideoNotes = 1 << 7,
            Polls = 1 << 8,
            LinkPreviews = 1 << 9,
            Reactions = 1 << 10,
            InviteUsers = 1 << 11,
            PinMessages = 1 << 12,
            EditTag = 1 << 13,
            ChangeInfo = 1 << 14,

            // Has no row, and is sent back as it was.
            CreateTopics = 1 << 15,

            Media = Photos | Videos | OtherMessages | Audios | Documents | VoiceNotes | VideoNotes | Polls | LinkPreviews | Reactions
        }

        private const int PageSize = 200;
        private const int DefaultMaxStars = 9000;

        private static readonly int[] _slowModeDelays = { 0, 10, 30, 60, 5 * 60, 15 * 60, 60 * 60 };

        private readonly LoomMembers<Td.Api.Object, MemberSource> _list;
        private readonly string[] _slowModeTitles;

        private Chat? _chat;
        private bool _saving;

        // Each setting as TDLib last said it, next to what the page shows.
        private Permission _savedPermissions;
        private Permission _permissions;
        private int _savedSlowModeDelay;
        private int _slowModeDelay;

        // The price and the boosts are 0 when they are off, and the sliders keep where they were.
        private int _savedStars;
        private int _stars = 1;
        private bool _chargePerMessage;
        private int _savedBoosts;
        private int _boosts = 1;
        private bool _unrestrictBoosters;

        public SupergroupPermissionsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _list = new LoomMembers<Td.Api.Object, MemberSource>(this, this, CreateSource, this);
            _slowModeTitles = Array.ConvertAll(_slowModeDelays, SlowModeTitleOf);
        }

        internal unsafe void FocusSearch() => Send("search"u8, null, 0);

        protected override void OnOpened() => _list.Open();

        protected override void OnClosing() => _list.Close();

        protected override bool StaysLoaded => true;

        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            Host?.ShowAction(true, !_saving);
            ReadChat();

            // An exception may have been removed from the group on the page of removed users.
            ReloadMembers();
            return Task.CompletedTask;
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is ChatMessageTopic topic)
            {
                parameter = topic.ChatId;
            }

            if (parameter is long chatId && ClientService.TryGetChat(chatId, out Chat chat))
            {
                _chat = chat;

                if (chat.Type is ChatTypeSupergroup supergroup && ClientService.GetSupergroupFull(supergroup.SupergroupId) == null)
                {
                    ClientService.Send(new GetSupergroupFullInfo(supergroup.SupergroupId));
                }

                ReadChat();
                ReloadMembers();
            }

            return Task.CompletedTask;
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateChatMember>(this, Handle)
                .Subscribe<UpdateChatPermissions>(Handle)
                .Subscribe<UpdateSupergroup>(Handle)
                .Subscribe<UpdateSupergroupFullInfo>(Handle)
                .Subscribe<UpdateBasicGroup>(Handle);
        }

        #region Chat

        private bool IsPublic { get; set; }

        private bool CanRestrict { get; set; }

        private bool CanCharge { get; set; }

        private string Removed { get; set; } = string.Empty;

        private void ReadChat()
        {
            if (_chat == null)
            {
                return;
            }

            ReadPermissions(_chat.Permissions);

            if (ClientService.TryGetSupergroup(_chat, out Supergroup supergroup))
            {
                IsPublic = supergroup.HasLinkedChat || supergroup.IsPublic();
                CanRestrict = supergroup.CanRestrictMembers();

                ReadStars((int)supergroup.PaidMessageStarCount);

                // The full info is missing until TDLib has answered.
                if (ClientService.TryGetSupergroupFull(_chat, out SupergroupFullInfo fullInfo))
                {
                    CanCharge = fullInfo.CanEnablePaidMessages || supergroup.PaidMessageStarCount > 0;
                    Removed = fullInfo.BannedCount.ToString("N0");

                    ReadSlowModeDelay(fullInfo.SlowModeDelay);
                    ReadBoosts(fullInfo.UnrestrictBoostCount);
                }
            }
            else if (ClientService.TryGetBasicGroup(_chat, out BasicGroup basicGroup))
            {
                CanRestrict = basicGroup.CanRestrictMembers();
                Removed = 0.ToString("N0");
            }

            RaisePropertyChanged(nameof(IsPublic));
            RaisePropertyChanged(nameof(CanRestrict));
            RaisePropertyChanged(nameof(CanCharge));
            RaisePropertyChanged(nameof(Removed));
            RaisePermissions();
            RaisePrice();
            RaiseSlowMode();
            RaiseBoosters();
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

        private void OpenRemoved()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(SupergroupBannedPage), _chat.Id);
            }
        }

        #endregion

        #region Permissions

        private bool CanSendBasicMessages
        {
            get => Allows(Permission.BasicMessages);
            set => Allow(Permission.BasicMessages, value);
        }

        private bool CanSendPhotos
        {
            get => Allows(Permission.Photos);
            set => Allow(Permission.Photos, value);
        }

        private bool CanSendVideos
        {
            get => Allows(Permission.Videos);
            set => Allow(Permission.Videos, value);
        }

        private bool CanSendOtherMessages
        {
            get => Allows(Permission.OtherMessages);
            set => Allow(Permission.OtherMessages, value);
        }

        private bool CanSendAudios
        {
            get => Allows(Permission.Audios);
            set => Allow(Permission.Audios, value);
        }

        private bool CanSendDocuments
        {
            get => Allows(Permission.Documents);
            set => Allow(Permission.Documents, value);
        }

        private bool CanSendVoiceNotes
        {
            get => Allows(Permission.VoiceNotes);
            set => Allow(Permission.VoiceNotes, value);
        }

        private bool CanSendVideoNotes
        {
            get => Allows(Permission.VideoNotes);
            set => Allow(Permission.VideoNotes, value);
        }

        private bool CanSendPolls
        {
            get => Allows(Permission.Polls);
            set => Allow(Permission.Polls, value);
        }

        private bool CanAddLinkPreviews
        {
            get => Allows(Permission.LinkPreviews);
            set => Allow(Permission.LinkPreviews, value);
        }

        private bool CanReactToMessages
        {
            get => Allows(Permission.Reactions);
            set => Allow(Permission.Reactions, value);
        }

        private bool CanInviteUsers
        {
            get => Allows(Permission.InviteUsers);
            set => Allow(Permission.InviteUsers, value);
        }

        private bool CanPinMessages
        {
            get => Allows(Permission.PinMessages);
            set => Allow(Permission.PinMessages, value);
        }

        private bool CanEditTag
        {
            get => Allows(Permission.EditTag);
            set => Allow(Permission.EditTag, value);
        }

        private bool CanChangeInfo
        {
            get => Allows(Permission.ChangeInfo);
            set => Allow(Permission.ChangeInfo, value);
        }

        private int MediaCount
        {
            get
            {
                var count = 0;

                for (var media = _permissions & Permission.Media; media != 0; media &= media - 1)
                {
                    count++;
                }

                return count;
            }
        }

        private bool Allows(Permission permission) => (_permissions & permission) != 0;

        private void Allow(Permission permission, bool value)
        {
            if (value)
            {
                _permissions |= permission;
            }
            else
            {
                _permissions &= ~permission;

                // There is no link to preview without text.
                if (permission == Permission.BasicMessages)
                {
                    _permissions &= ~Permission.LinkPreviews;
                }
            }

            RaisePermissions();
        }

        private void SetMedia(bool value) => Allow(Permission.Media, value);

        // An update leaves alone what was changed here and isn't saved yet, one permission at a time.
        private void ReadPermissions(ChatPermissions permissions)
        {
            var read = PermissionsOf(permissions);
            var edited = _permissions ^ _savedPermissions;

            _savedPermissions = read;
            _permissions = (_permissions & edited) | (read & ~edited);
        }

        private void RaisePermissions()
        {
            RaisePropertyChanged(nameof(CanSendBasicMessages));
            RaisePropertyChanged(nameof(CanSendPhotos));
            RaisePropertyChanged(nameof(CanSendVideos));
            RaisePropertyChanged(nameof(CanSendOtherMessages));
            RaisePropertyChanged(nameof(CanSendAudios));
            RaisePropertyChanged(nameof(CanSendDocuments));
            RaisePropertyChanged(nameof(CanSendVoiceNotes));
            RaisePropertyChanged(nameof(CanSendVideoNotes));
            RaisePropertyChanged(nameof(CanSendPolls));
            RaisePropertyChanged(nameof(CanAddLinkPreviews));
            RaisePropertyChanged(nameof(CanReactToMessages));
            RaisePropertyChanged(nameof(CanInviteUsers));
            RaisePropertyChanged(nameof(CanPinMessages));
            RaisePropertyChanged(nameof(CanEditTag));
            RaisePropertyChanged(nameof(CanChangeInfo));
            RaisePropertyChanged(nameof(MediaCount));
            RaisePropertyChanged(nameof(CanUnrestrictBoosters));
        }

        private static Permission PermissionsOf(ChatPermissions permissions)
        {
            return (permissions.CanSendBasicMessages ? Permission.BasicMessages : 0)
                | (permissions.CanSendPhotos ? Permission.Photos : 0)
                | (permissions.CanSendVideos ? Permission.Videos : 0)
                | (permissions.CanSendOtherMessages ? Permission.OtherMessages : 0)
                | (permissions.CanSendAudios ? Permission.Audios : 0)
                | (permissions.CanSendDocuments ? Permission.Documents : 0)
                | (permissions.CanSendVoiceNotes ? Permission.VoiceNotes : 0)
                | (permissions.CanSendVideoNotes ? Permission.VideoNotes : 0)
                | (permissions.CanSendPolls ? Permission.Polls : 0)
                | (permissions.CanAddLinkPreviews ? Permission.LinkPreviews : 0)
                | (permissions.CanReactToMessages ? Permission.Reactions : 0)
                | (permissions.CanInviteUsers ? Permission.InviteUsers : 0)
                | (permissions.CanPinMessages ? Permission.PinMessages : 0)
                | (permissions.CanEditTag ? Permission.EditTag : 0)
                | (permissions.CanChangeInfo ? Permission.ChangeInfo : 0)
                | (permissions.CanCreateTopics ? Permission.CreateTopics : 0);
        }

        private ChatPermissions GetPermissions()
        {
            return new ChatPermissions
            {
                CanSendBasicMessages = Allows(Permission.BasicMessages),
                CanSendPhotos = Allows(Permission.Photos),
                CanSendVideos = Allows(Permission.Videos),
                CanSendOtherMessages = Allows(Permission.OtherMessages),
                CanSendAudios = Allows(Permission.Audios),
                CanSendDocuments = Allows(Permission.Documents),
                CanSendVoiceNotes = Allows(Permission.VoiceNotes),
                CanSendVideoNotes = Allows(Permission.VideoNotes),
                CanSendPolls = Allows(Permission.Polls),
                CanAddLinkPreviews = Allows(Permission.LinkPreviews),
                CanReactToMessages = Allows(Permission.Reactions),
                CanInviteUsers = Allows(Permission.InviteUsers),
                CanPinMessages = Allows(Permission.PinMessages),
                CanEditTag = Allows(Permission.EditTag),
                CanChangeInfo = Allows(Permission.ChangeInfo),
                CanCreateTopics = Allows(Permission.CreateTopics)
            };
        }

        #endregion

        #region Paid messages

        private bool ChargePerMessage
        {
            get => _chargePerMessage;
            set => Set(ref _chargePerMessage, value);
        }

        private double Price
        {
            get => _stars;
            set
            {
                var stars = (int)Math.Round(value);
                if (_stars != stars)
                {
                    _stars = stars;
                    RaisePrice();
                }
            }
        }

        private long MaxStars => ClientService.Options.PaidMessageStarCountMax > 0 ? ClientService.Options.PaidMessageStarCountMax : DefaultMaxStars;

        private double MaxPrice => MaxStars;

        private string MaxPriceText => MaxStars.ToString("N0");

        private string PriceText => Locale.Declension(Strings.R.StarsCount, _stars);

        private string PriceInfo => PriceInfoFor(_stars);

        // What a fee earns after the commission, in dollars cut to the cent.
        private string PriceInfoFor(long stars)
        {
            var permille = ClientService.Options.PaidMessageEarningsPerMille;
            var cents = (long)(stars * (permille / 1000d) / 1000d * ClientService.Options.ThousandStarToUsdRate);
            var percent = permille % 10 == 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}%", permille / 10)
                : string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", permille / 10d);

            return string.Format(Strings.GroupMessagesPriceInfo, percent, (cents / 100d).ToString(CultureInfo.InvariantCulture));
        }

        private async void EnterPrice()
        {
            var popup = new InputPopup(InputPopupType.Stars)
            {
                Title = Strings.GroupMessagesChargePrice,
                Header = Strings.GroupMessagesPriceHeader,
                Footer = PriceInfoFor(_stars),
                Value = _stars,
                Minimum = 1,
                Maximum = MaxStars,
                PrimaryButtonText = Strings.OK,
                SecondaryButtonText = Strings.Cancel
            };

            popup.ValueChanged += OnPriceTyped;

            var confirm = await ShowPopupAsync(popup);

            popup.ValueChanged -= OnPriceTyped;

            if (confirm == ModalPopupResult.Primary)
            {
                Price = popup.Value;
            }
        }

        private void OnPriceTyped(object? sender, InputPopupValueChangedEventArgs args)
        {
            args.Footer = PriceInfoFor(args.Value);
        }

        private int Stars => _chargePerMessage ? _stars : 0;

        private void ReadStars(int stars)
        {
            var edited = Stars != _savedStars;
            _savedStars = stars;

            if (!edited)
            {
                _chargePerMessage = stars > 0;
                _stars = stars > 0 ? stars : _stars;
            }
        }

        private void RaisePrice()
        {
            RaisePropertyChanged(nameof(ChargePerMessage));
            RaisePropertyChanged(nameof(MaxPrice));
            RaisePropertyChanged(nameof(MaxPriceText));
            RaisePropertyChanged(nameof(Price));
            RaisePropertyChanged(nameof(PriceText));
            RaisePropertyChanged(nameof(PriceInfo));
        }

        #endregion

        #region Slow mode

        private IReadOnlyList<string> SlowModeTitles => _slowModeTitles;

        // A delay between two steps shows as the longer one, and is kept until the slider moves.
        private double SlowMode
        {
            get
            {
                for (int i = 0; i < _slowModeDelays.Length; i++)
                {
                    if (_slowModeDelay <= _slowModeDelays[i])
                    {
                        return i;
                    }
                }

                return _slowModeDelays.Length - 1;
            }
            set
            {
                var step = Math.Clamp((int)Math.Round(value), 0, _slowModeDelays.Length - 1);
                if (step != (int)SlowMode)
                {
                    _slowModeDelay = _slowModeDelays[step];
                    RaiseSlowMode();
                }
            }
        }

        private string SlowModeInfo => _slowModeDelay switch
        {
            0 => Strings.SlowmodeInfoOff,
            < 60 => string.Format(Strings.SlowmodeInfoSelected, Locale.Declension(Strings.R.Seconds, _slowModeDelay)),
            < 60 * 60 => string.Format(Strings.SlowmodeInfoSelected, Locale.Declension(Strings.R.Minutes, _slowModeDelay / 60)),
            _ => string.Format(Strings.SlowmodeInfoSelected, Locale.Declension(Strings.R.Hours, _slowModeDelay / 60 / 60))
        };

        private static string SlowModeTitleOf(int delay) => delay switch
        {
            0 => Strings.SlowmodeOff,
            < 60 => string.Format(Strings.SlowmodeSeconds, delay),
            < 60 * 60 => string.Format(Strings.SlowmodeMinutes, delay / 60),
            _ => string.Format(Strings.SlowmodeHours, delay / 60 / 60)
        };

        private void ReadSlowModeDelay(int delay)
        {
            var edited = _slowModeDelay != _savedSlowModeDelay;
            _savedSlowModeDelay = delay;

            if (!edited)
            {
                _slowModeDelay = delay;
            }
        }

        private void RaiseSlowMode()
        {
            RaisePropertyChanged(nameof(SlowModeTitles));
            RaisePropertyChanged(nameof(SlowMode));
            RaisePropertyChanged(nameof(SlowModeInfo));
            RaisePropertyChanged(nameof(CanUnrestrictBoosters));
        }

        #endregion

        #region Boosters

        // There has to be a restriction to lift, and only a supergroup has boosters.
        private bool CanUnrestrictBoosters
        {
            get
            {
                const Permission messages = Permission.BasicMessages | Permission.Media;

                return _chat?.Type is ChatTypeSupergroup
                    && CanRestrict
                    && ((_permissions & messages) != messages || _slowModeDelay > 0);
            }
        }

        private bool UnrestrictBoosters
        {
            get => _unrestrictBoosters;
            set => Set(ref _unrestrictBoosters, value);
        }

        private double Boosts
        {
            get => _boosts;
            set => _boosts = (int)Math.Round(value);
        }

        private int UnrestrictBoostCount => _unrestrictBoosters ? _boosts : 0;

        private void ReadBoosts(int count)
        {
            var edited = UnrestrictBoostCount != _savedBoosts;
            _savedBoosts = count;

            if (!edited)
            {
                _unrestrictBoosters = count > 0;
                _boosts = count > 0 ? count : _boosts;
            }
        }

        private void RaiseBoosters()
        {
            RaisePropertyChanged(nameof(UnrestrictBoosters));
            RaisePropertyChanged(nameof(Boosts));
            RaisePropertyChanged(nameof(CanUnrestrictBoosters));
        }

        #endregion

        #region Save

        internal bool HasChanged => _permissions != _savedPermissions
            || _slowModeDelay != _savedSlowModeDelay
            || Stars != _savedStars
            || UnrestrictBoostCount != _savedBoosts;

        protected override async void OnAction()
        {
            if (_chat == null || _saving)
            {
                return;
            }

            _saving = true;
            Host?.ShowAction(true, false);

            var error = await SaveAsync(_chat);

            _saving = false;
            Host?.ShowAction(true);

            if (error != null)
            {
                ShowToast(error);
                return;
            }

            GoBack(clearForward: true);
        }

        private async Task<Error?> SaveAsync(Chat chat)
        {
            if (_permissions != _savedPermissions)
            {
                var response = await ClientService.SendAsync(new SetChatPermissions(chat.Id, GetPermissions()));
                if (response is Error error)
                {
                    return error;
                }
            }

            // Slow mode is the only setting here that a basic group has to be upgraded for.
            if (chat.Type is ChatTypeBasicGroup)
            {
                if (_slowModeDelay == 0)
                {
                    return null;
                }

                var response = await ClientService.SendAsync(new UpgradeBasicGroupChatToSupergroupChat(chat.Id));
                if (response is Error error)
                {
                    return error;
                }
                else if (response is Chat { Type: ChatTypeSupergroup upgraded } upgradedChat)
                {
                    NavigationService.ReplaceChatInBackStack(chat.Id, upgradedChat.Id);
                    await ClientService.SendAsync(new GetSupergroupFullInfo(upgraded.SupergroupId));

                    chat = upgradedChat;

                    _chat = upgradedChat;
                    ReadChat();
                    ReloadMembers();
                }
            }

            if (Stars != _savedStars)
            {
                var response = await ClientService.SendAsync(new SetChatPaidMessageStarCount(chat.Id, Stars));
                if (response is Error error)
                {
                    return error;
                }
            }

            if (_slowModeDelay != _savedSlowModeDelay)
            {
                var response = await ClientService.SendAsync(new SetChatSlowModeDelay(chat.Id, _slowModeDelay));
                if (response is Error error)
                {
                    return error;
                }
            }

            if (UnrestrictBoostCount != _savedBoosts && CanRestrict && chat.Type is ChatTypeSupergroup supergroup)
            {
                var response = await ClientService.SendAsync(new SetSupergroupUnrestrictBoostCount(supergroup.SupergroupId, UnrestrictBoostCount));
                if (response is Error error)
                {
                    return error;
                }
            }

            return null;
        }

        #endregion

        #region Exceptions

        private SearchCollection<Td.Api.Object, MemberSource> Members => _list.Items;

        private bool HasMore => _list.HasMore;

        private bool Loading => _list.Loading;

        private string Query
        {
            get => _list.Query ?? string.Empty;
            set => _list.Query = value;
        }

        private MemberSource? CreateSource(object sender, string query) => _chat?.Type switch
        {
            ChatTypeSupergroup supergroup => new MemberSource(KeyOf, offset => LoadSupergroupAsync(supergroup.SupergroupId, query, offset)),
            ChatTypeBasicGroup => new MemberSource(KeyOf, _ => LoadBasicGroupAsync(_chat.Id, query)),
            _ => null
        };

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
            row.Subtitle = member is ChatMember chatMember ? ChannelParticipantToTypeConverter.Convert(ClientService, chatMember) : string.Empty;
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        private async Task<MemberPage> LoadSupergroupAsync(long supergroupId, string query, int offset)
        {
            var response = await ClientService.SendAsync(new GetSupergroupMembers(supergroupId, new SupergroupMembersFilterRestricted(query), offset, PageSize));
            if (response is ChatMembers members)
            {
                return new MemberPage(members.Members, members.Members.Count == PageSize);
            }

            return default;
        }

        // One response covers the group, so there is never a second page.
        private async Task<MemberPage> LoadBasicGroupAsync(long chatId, string query)
        {
            var response = await ClientService.SendAsync(new SearchChatMembers(chatId, query, PageSize, new ChatMembersFilterRestricted()));
            if (response is ChatMembers members)
            {
                return new MemberPage(members.Members, false);
            }

            return default;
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
            var restricted = member.Status is ChatMemberStatusRestricted;

            if (_list.Find(KeyOf(member)) is ChatMember known)
            {
                if (restricted)
                {
                    known.Tag = member.Tag;
                    known.Status = member.Status;
                    known.InviterUserId = member.InviterUserId;

                    _list.Changed(known);
                }
                else
                {
                    _list.Take(known);
                }
            }
            else if (restricted && Query.Length == 0)
            {
                _list.Insert(member);
            }
        }

        private void AddException()
        {
            if (_chat != null)
            {
                ShowPopup(new SupergroupChooseMemberPopup(), new SupergroupChooseMemberArgs(_chat.Id, SupergroupChooseMemberMode.Restrict));
            }
        }

        private void Edit(long key)
        {
            if (_list.Find(key) is ChatMember member)
            {
                EditMember(member);
            }
        }

        private void Menu(long key, double x, double y)
        {
            if (_list.Find(key) is ChatMember member)
            {
                var flyout = new MenuFlyout();
                flyout.CreateFlyoutItem(EditMember, member, Strings.ChannelEditPermissions, Icons.Key);
                flyout.CreateFlyoutItem(Unrestrict, member, Strings.ChannelDeleteFromList, Icons.Delete, destructive: true);
                flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
            }
        }

        private void EditMember(ChatMember member)
        {
            if (_chat != null)
            {
                ShowPopup(new SupergroupEditRestrictedPopup(), new SupergroupEditMemberArgs(_chat.Id, member.MemberId));
            }
        }

        private async void Unrestrict(ChatMember member)
        {
            if (_chat == null)
            {
                return;
            }

            ChatMemberStatus status = member.Status is ChatMemberStatusRestricted { IsMember: true }
                ? new ChatMemberStatusMember()
                : new ChatMemberStatusLeft();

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
    }
}
