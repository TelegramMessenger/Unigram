//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections;
using System.Collections.Generic;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.Views
{
    // A long list of a Loom page, as its generated methods for that list answer.
    public interface ILoomRows
    {
        bool Held(int from, out int first, out int count);

        void Changed(int index);
    }

    // What a row shows of a chat or a message sender, read from the client's cache when the engine reads the row.
    public struct LoomPeer
    {
        // Null while TDLib hasn't given it, and for a user alone.
        public Chat Chat;

        // The chat's id, and 0 for a user alone.
        public long ChatId;

        // The user its badges follow, and the user alone.
        public long UserId;

        public long SupergroupId;

        public string Name;

        public bool Fake;

        public bool Scam;

        public bool Verified;

        public bool Premium;

        public long EmojiStatus;

        // The symbol's color of an emoji status that is a gift, 0xFFRRGGBB, and 0 for any other.
        public long EmojiStatusColor;

        public long BotVerification;

        // Unique in a list of chats or of message senders: a user's id is their private chat's.
        public readonly long Key => ChatId != 0 ? ChatId : UserId;

        // Only who the row follows, for matching an update against it.
        public static LoomPeer OwnerOf(IClientService clientService, object item)
        {
            var peer = default(LoomPeer);

            item = item switch
            {
                ChatMember member => member.MemberId,
                CommunityBannedMember member => member.MemberId,
                CommunityAdministrator administrator => new MessageSenderUser(administrator.UserId),
                CommunityChat communityChat => new MessageSenderChat(communityChat.ChatId),
                FoundAffiliateProgram program => new MessageSenderUser(program.BotUserId),
                ConnectedAffiliateProgram program => new MessageSenderUser(program.BotUserId),
                ChatBoost boost => new MessageSenderUser(boost.UserId()),
                _ => item
            };

            if (item is Chat chat)
            {
                peer.Find(chat);
            }
            else if (item is MessageSenderChat senderChat)
            {
                peer.ChatId = senderChat.ChatId;

                if (clientService.TryGetChat(senderChat.ChatId, out chat))
                {
                    peer.Find(chat);
                }
            }
            else if (item is MessageSenderUser senderUser)
            {
                peer.UserId = senderUser.UserId;
            }

            return peer;
        }

        public static LoomPeer Of(IClientService clientService, object item)
        {
            var peer = OwnerOf(clientService, item);
            peer.Read(clientService);
            return peer;
        }

        private void Find(Chat chat)
        {
            Chat = chat;
            ChatId = chat.Id;

            if (chat.Type is ChatTypePrivate privateChat)
            {
                UserId = privateChat.UserId;
            }
            else if (chat.Type is ChatTypeSecret secret)
            {
                UserId = secret.UserId;
            }
            else if (chat.Type is ChatTypeSupergroup supergroup)
            {
                SupergroupId = supergroup.SupergroupId;
            }
        }

        private void Read(IClientService clientService)
        {
            var known = clientService.TryGetUser(UserId, out User user);

            Name = Chat != null
                ? clientService.GetTitle(Chat)
                : known ? user.FullName() : string.Empty;

            VerificationStatus status = null;
            EmojiStatus emojiStatus = null;
            var premium = false;

            if (known)
            {
                status = user.VerificationStatus;

                // Named by GetTitle, your own chat is Saved Messages, not you, so it has no premium or emoji status.
                if (Chat == null || !clientService.IsSavedMessages(Chat))
                {
                    emojiStatus = user.EmojiStatus;
                    premium = user.IsPremium;
                }
            }
            else if (clientService.TryGetSupergroup(SupergroupId, out Supergroup supergroup))
            {
                status = supergroup.VerificationStatus;
                emojiStatus = Chat.EmojiStatus;
            }

            Fake = status?.IsFake is true;
            Scam = status?.IsScam is true;
            Verified = status?.IsVerified is true;
            BotVerification = status?.BotVerificationIconCustomEmojiId ?? 0;

            var available = clientService.IsPremiumAvailable;
            Premium = available && premium;
            EmojiStatus = available ? CustomEmojiOf(emojiStatus) : 0;
            EmojiStatusColor = available && emojiStatus?.Type is EmojiStatusTypeUpgradedGift upgraded
                ? 0xFF000000 | (upgraded.BackdropColors.SymbolColor & 0xFFFFFF)
                : 0;
        }

        private static long CustomEmojiOf(EmojiStatus status) => status?.Type switch
        {
            EmojiStatusTypeCustomEmoji custom => custom.CustomEmojiId,
            EmojiStatusTypeUpgradedGift gift => gift.ModelCustomEmojiId,
            _ => 0
        };
    }

    // Tells a page's list which of its rows of chats or message senders show something that changed. Only the rows the
    // engine holds are looked at: it reads any other one afresh when it next needs it. Their pictures follow their own
    // updates through LoomPictures.
    public sealed class LoomPeers : IDisposable
    {
        private readonly IClientService _clientService;
        private readonly IEventAggregator _aggregator;
        private readonly IList _items;
        private readonly ILoomRows _rows;
        private readonly DispatcherQueue _dispatcherQueue;

        // Filled on TDLib's thread and read on the UI one.
        private readonly object _lock = new();
        private const int ChatKey = 0;
        private const int UserKey = 1;
        private const int SupergroupKey = 2;

        // A user's id may equal a chat's, so the kind of owner is part of the key.
        private HashSet<(int, long)> _changed = new();
        private HashSet<(int, long)> _changing = new();
        private bool _posted;
        private bool _disposed;

        public LoomPeers(IClientService clientService, IEventAggregator aggregator, IList items, ILoomRows rows)
        {
            _clientService = clientService;
            _aggregator = aggregator;
            _items = items;
            _rows = rows;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            aggregator.Subscribe<UpdateChatTitle>(this, Handle)
                .Subscribe<UpdateChatEmojiStatus>(Handle)
                .Subscribe<UpdateUser>(Handle)
                .Subscribe<UpdateSupergroup>(Handle);
        }

        // From any thread. For what only the page knows a row shows.
        public void Refresh(long chatId) => Mark((ChatKey, chatId));

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                _changed.Clear();
            }

            _aggregator.Unsubscribe(this);
        }

        private void Handle(UpdateChatTitle update) => Refresh(update.ChatId);

        private void Handle(UpdateChatEmojiStatus update) => Refresh(update.ChatId);

        private void Handle(UpdateUser update) => Mark((UserKey, update.User.Id));

        private void Handle(UpdateSupergroup update) => Mark((SupergroupKey, update.Supergroup.Id));

        private void Mark((int, long) key)
        {
            lock (_lock)
            {
                if (_disposed || !_changed.Add(key) || _posted)
                {
                    return;
                }

                _posted = true;
            }

            _dispatcherQueue.TryEnqueue(Flush);
        }

        private void Flush()
        {
            HashSet<(int, long)> changed;

            lock (_lock)
            {
                _posted = false;

                if (_disposed)
                {
                    return;
                }

                changed = _changed;
                _changed = _changing;
                _changing = changed;
            }

            // One user may be behind several rows, a private chat and a secret one, so no key is removed on its first match.
            var from = 0;

            while (_rows.Held(from, out int first, out int count))
            {
                var last = Math.Min(first + count, _items.Count);

                for (int i = first; i < last; i++)
                {
                    var row = LoomPeer.OwnerOf(_clientService, _items[i]);
                    if (changed.Contains((ChatKey, row.ChatId)) || (row.UserId != 0 && changed.Contains((UserKey, row.UserId))) || (row.SupergroupId != 0 && changed.Contains((SupergroupKey, row.SupergroupId))))
                    {
                        _rows.Changed(i);
                    }
                }

                from = first + count;
            }

            changed.Clear();
        }
    }
}
