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
using Telegram.Converters;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Folders;

namespace Telegram.Views.Business
{
    public sealed partial class BusinessBotsPage : LoomBusinessPage
    {
        public BusinessBotsPage()
            : base(Strings.BusinessBots)
        {
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<BusinessBotsView>();
    }

    [LoomPage("BusinessBotsPage.loom")]
    public sealed partial class BusinessBotsView : LoomBusinessRecipientsView, ILoomRows
    {
        private readonly DiffObservableCollection<MessageSender> _results = new(new DiffHandler<MessageSender>((x, y) => x.AreTheSame(y)));
        private readonly DebouncedProperty<string> _search;

        private BusinessConnectedBot? _cached;
        private BusinessBotRights _rights = CopyRights(null);
        private bool _usernamesAllowed;
        private bool _giftsAllowed;
        private long _botUserId;
        private string _query = string.Empty;
        private int _searches;
        private LoomPeers? _peers;

        public BusinessBotsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator, Strings.BusinessBotsInfo, Strings.BusinessBotUnsavedChanges)
        {
            _search = new DebouncedProperty<string>(Constants.TypingTimeout, Search);
        }

        #region Bot

        // Null shows the text field, also for a bot TDLib doesn't know.
        private MessageSender? Bot => ClientService.TryGetUser(_botUserId, out User _) ? new MessageSenderUser(_botUserId) : null;

        private DiffObservableCollection<MessageSender> Results => _results;

        private string Query
        {
            get => _query;
            set
            {
                if (_query != value)
                {
                    _query = value;
                    _search.Set(value);
                }
            }
        }

        private void Write(MessageSender sender, ref BotRow row)
        {
            var peer = LoomPeer.Of(ClientService, sender);
            row.Id = peer.UserId;
            row.Name = peer.Name;
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;

            if (ClientService.TryGetUser(sender, out User user))
            {
                row.Subtitle = user.Type is UserTypeBot bot
                    ? LastSeenConverter.GetLabel(user, bot)
                    : LastSeenConverter.GetLabel(user, false);
            }
        }

        bool ILoomRows.Held(int from, out int first, out int count) => ResultsHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => ResultsRowChanged(index);

        private void SetBot(long userId)
        {
            _botUserId = userId;
            RaisePropertyChanged(nameof(Bot));
            ShowDone();
        }

        private void RemoveBot()
        {
            SetBot(0);
        }

        private void Add(long userId)
        {
            if (ClientService.TryGetUser(userId, out User user) && user.Type is UserTypeBot { CanConnectToBusiness: true })
            {
                var connected = _cached?.BotUserId == userId ? _cached.Rights : null;

                _rights = CopyRights(connected);
                _usernamesAllowed = false;
                _giftsAllowed = false;
                RaiseRights();

                SetBot(userId);
                ClearSearch();
            }
            else
            {
                ShowPopup(Strings.BusinessBotNotSupportedMessage, Strings.BusinessBotNotSupportedTitle, Strings.OK);
            }
        }

        private void ClearSearch()
        {
            _query = string.Empty;
            RaisePropertyChanged(nameof(Query));

            _search.Cancel();
            Search(string.Empty);
        }

        private async void Search(string query)
        {
            var search = ++_searches;
            var found = new List<MessageSender>();

            if (!string.IsNullOrWhiteSpace(query))
            {
                var requests = new Function[]
                {
                    new SearchChats(query, new SearchChatTypeFilterBot(), 50),
                    new SearchChatsOnServer(query, new SearchChatTypeFilterBot(), 50),
                    new SearchPublicChats(query, new SearchChatTypeFilterBot())
                };

                foreach (var request in requests)
                {
                    var response = await ClientService.SendAsync(request);
                    if (search != _searches)
                    {
                        return;
                    }

                    if (response is Td.Api.Chats chats)
                    {
                        AddBots(found, chats);
                    }

                    // The last results stay until there are new ones, or the search ends with none.
                    if (found.Count > 0)
                    {
                        _results.ReplaceDiff(found);
                    }
                }
            }

            _results.ReplaceDiff(found);
        }

        private void AddBots(List<MessageSender> found, Td.Api.Chats chats)
        {
            foreach (var chat in ClientService.GetChats(chats.ChatIds))
            {
                if (ClientService.TryGetUser(chat, out User user) && user.Type is UserTypeBot)
                {
                    var sender = new MessageSenderUser(user.Id);
                    if (!found.Any(x => x.AreTheSame(sender)))
                    {
                        found.Add(sender);
                    }
                }
            }
        }

        #endregion

        #region Recipients

        protected override bool ExcludesFromSelected => true;

        private void Write(ChatFolderElement element, ref RecipientRow row)
        {
            var peer = PeerOf(element);
            row.Key = KeyOf(element);
            row.Id = peer.ChatId;
            row.Flag = FlagOf(element);
            row.Name = peer.Name;
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        #endregion

        #region Permissions

        private bool CanReply
        {
            get => _rights.CanReply;
            set
            {
                _rights.CanReply = value;
                ShowDone();
            }
        }

        private bool CanReadMessages
        {
            get => _rights.CanReadMessages;
            set
            {
                _rights.CanReadMessages = value;
                ShowDone();
            }
        }

        private bool CanDeleteSentMessages
        {
            get => _rights.CanDeleteSentMessages;
            set
            {
                _rights.CanDeleteSentMessages = value;
                ShowDone();
            }
        }

        private bool CanDeleteAllMessages
        {
            get => _rights.CanDeleteAllMessages;
            set
            {
                _rights.CanDeleteAllMessages = value;
                ShowDone();
            }
        }

        private bool CanEditName
        {
            get => _rights.CanEditName;
            set
            {
                _rights.CanEditName = value;
                ShowDone();
            }
        }

        private bool CanEditBio
        {
            get => _rights.CanEditBio;
            set
            {
                _rights.CanEditBio = value;
                ShowDone();
            }
        }

        private bool CanEditProfilePhoto
        {
            get => _rights.CanEditProfilePhoto;
            set
            {
                _rights.CanEditProfilePhoto = value;
                ShowDone();
            }
        }

        private bool CanEditUsername
        {
            get => _rights.CanEditUsername;
            set => SetUsernameRights(x => x.CanEditUsername = value, value);
        }

        private bool CanViewGiftsAndStars
        {
            get => _rights.CanViewGiftsAndStars;
            set
            {
                _rights.CanViewGiftsAndStars = value;
                ShowDone();
            }
        }

        private bool CanSellGifts
        {
            get => _rights.CanSellGifts;
            set => SetGiftRights(x => x.CanSellGifts = value, value);
        }

        private bool CanChangeGiftSettings
        {
            get => _rights.CanChangeGiftSettings;
            set => SetGiftRights(x => x.CanChangeGiftSettings = value, value);
        }

        private bool CanTransferGifts
        {
            get => _rights.CanTransferAndUpgradeGifts;
            set => SetGiftRights(x => x.CanTransferAndUpgradeGifts = value, value);
        }

        private bool CanTransferStars
        {
            get => _rights.CanTransferStars;
            set => SetGiftRights(x => x.CanTransferStars = value, value);
        }

        private bool CanManageStories
        {
            get => _rights.CanManageStories;
            set
            {
                _rights.CanManageStories = value;
                ShowDone();
            }
        }

        private void SetProfileRights(bool value)
        {
            SetUsernameRights(x =>
            {
                x.CanEditName = value;
                x.CanEditBio = value;
                x.CanEditProfilePhoto = value;
                x.CanEditUsername = value;
            }, value);
        }

        private void SetGiftRights(bool value)
        {
            SetGiftRights(x =>
            {
                x.CanViewGiftsAndStars = value;
                x.CanSellGifts = value;
                x.CanChangeGiftSettings = value;
                x.CanTransferAndUpgradeGifts = value;
                x.CanTransferStars = value;
            }, value);
        }

        private async void SetUsernameRights(Action<BusinessBotRights> set, bool value)
        {
            if (value && !_usernamesAllowed)
            {
                _usernamesAllowed = await AllowAsync(Strings.BusinessBotPermissionsUsernamesWarningText);

                if (!_usernamesAllowed)
                {
                    return;
                }
            }

            SetRights(set);
        }

        private async void SetGiftRights(Action<BusinessBotRights> set, bool value)
        {
            if (value && !_giftsAllowed)
            {
                _giftsAllowed = await AllowAsync(Strings.BusinessBotPermissionsGiftsWarningText);

                if (!_giftsAllowed)
                {
                    return;
                }
            }

            SetRights(set);
        }

        private void SetRights(Action<BusinessBotRights> set)
        {
            set(_rights);
            RaiseRights();
            ShowDone();
        }

        // Asked once for each bot, before it gets a right that can give away what is the user's.
        private async Task<bool> AllowAsync(string warning)
        {
            // The page has ticked the box already, which stays empty until the user allows it.
            RaiseRights();

            if (!ClientService.TryGetUser(_botUserId, out User user))
            {
                return false;
            }

            var confirm = await ShowPopupAsync(string.Format(warning, user.ActiveUsername()), Strings.BusinessBotPermissionsWarning, Strings.Allow, Strings.Cancel, destructive: true);
            return confirm == ModalPopupResult.Primary;
        }

        // Never TDLib's own object, which the page would change. A new bot starts with the rights over messages alone.
        private static BusinessBotRights CopyRights(BusinessBotRights? rights) => new()
        {
            CanReply = rights?.CanReply ?? true,
            CanReadMessages = rights?.CanReadMessages ?? true,
            CanDeleteSentMessages = rights?.CanDeleteSentMessages ?? true,
            CanDeleteAllMessages = rights?.CanDeleteAllMessages ?? true,
            CanEditName = rights?.CanEditName ?? false,
            CanEditBio = rights?.CanEditBio ?? false,
            CanEditProfilePhoto = rights?.CanEditProfilePhoto ?? false,
            CanEditUsername = rights?.CanEditUsername ?? false,
            CanViewGiftsAndStars = rights?.CanViewGiftsAndStars ?? false,
            CanSellGifts = rights?.CanSellGifts ?? false,
            CanChangeGiftSettings = rights?.CanChangeGiftSettings ?? false,
            CanTransferAndUpgradeGifts = rights?.CanTransferAndUpgradeGifts ?? false,
            CanTransferStars = rights?.CanTransferStars ?? false,
            CanManageStories = rights?.CanManageStories ?? false
        };

        private void RaiseRights()
        {
            RaisePropertyChanged(nameof(CanReply));
            RaisePropertyChanged(nameof(CanReadMessages));
            RaisePropertyChanged(nameof(CanDeleteSentMessages));
            RaisePropertyChanged(nameof(CanDeleteAllMessages));
            RaisePropertyChanged(nameof(CanEditName));
            RaisePropertyChanged(nameof(CanEditBio));
            RaisePropertyChanged(nameof(CanEditProfilePhoto));
            RaisePropertyChanged(nameof(CanEditUsername));
            RaisePropertyChanged(nameof(CanViewGiftsAndStars));
            RaisePropertyChanged(nameof(CanSellGifts));
            RaisePropertyChanged(nameof(CanChangeGiftSettings));
            RaisePropertyChanged(nameof(CanTransferGifts));
            RaisePropertyChanged(nameof(CanTransferStars));
            RaisePropertyChanged(nameof(CanManageStories));
        }

        #endregion

        protected override async Task LoadAsync(UserFullInfo? fullInfo)
        {
            var response = await ClientService.SendAsync(new GetBusinessConnectedBot());
            var bot = (response as BusinessConnectedBotInfo)?.Bot;

            // The answer always comes from the server, and with no bot connected there is nothing to replace what was
            // chosen meanwhile.
            if (bot == null)
            {
                return;
            }

            _botUserId = bot.BotUserId;
            RaisePropertyChanged(nameof(Bot));

            _rights = CopyRights(bot.Rights);
            RaiseRights();

            ReadRecipients(bot.Recipients);

            _cached = GetSettings();
        }

        protected override bool IsModified => !_cached.AreTheSame(GetSettings());

        protected override Function Save()
        {
            var settings = GetSettings();
            if (settings == null)
            {
                return new DeleteBusinessConnectedBot(_cached!.BotUserId);
            }

            return new SetBusinessConnectedBot(settings);
        }

        private BusinessConnectedBot? GetSettings()
        {
            if (_botUserId == 0)
            {
                return null;
            }

            return new BusinessConnectedBot
            {
                BotUserId = _botUserId,
                Rights = CopyRights(_rights),
                Recipients = GetRecipients()
            };
        }

        // Made on every open, since closing disposes it.
        protected override void OnOpened()
        {
            base.OnOpened();
            _peers = new LoomPeers(ClientService, Aggregator, _results, this);
        }

        protected override void OnClosing()
        {
            _search.Cancel();
            _peers?.Dispose();
            _peers = null;
        }
    }
}
