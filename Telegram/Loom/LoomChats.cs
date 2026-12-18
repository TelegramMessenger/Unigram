//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using Telegram.Collections;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.Views
{
    // A row of LoomChats. TDLib's types are made by a source generator, which Loom's generator can't
    // see, so a page's rows are these and not the chats themselves.
    public sealed class LoomChat
    {
        public LoomChat(IClientService clientService, Chat chat)
        {
            Id = chat.Id;
            Find(chat);
            Read(clientService);
        }

        // A user with no chat of their own, as a message sender can be.
        private LoomChat(IClientService clientService, long chatId, long userId)
        {
            Id = chatId;
            UserId = userId;
            Read(clientService);
        }

        // A chat, or a message sender.
        public static LoomChat Of(IClientService clientService, object item) => item switch
        {
            Chat chat => new LoomChat(clientService, chat),
            MessageSenderChat sender => new LoomChat(clientService, sender.ChatId, 0),
            MessageSenderUser sender => new LoomChat(clientService, 0, sender.UserId),
            _ => throw new ArgumentException("Not a chat or a message sender", nameof(item))
        };

        // Null while TDLib hasn't given it, and for a user alone.
        public Chat Chat { get; private set; }

        // The chat's id, and 0 for a user alone.
        public long Id { get; }

        // Unique in a list of chats or of message senders: a user's id is their private chat's.
        public long Key => Id != 0 ? Id : UserId;

        // The user its badges follow, and the user alone.
        public long UserId { get; private set; }

        internal long SupergroupId { get; private set; }

        // A chat's type never changes, so the user or supergroup its badges follow is found once.
        private void Find(Chat chat)
        {
            Chat = chat;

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

        public string Name { get; private set; }

        public bool Fake { get; private set; }

        public bool Scam { get; private set; }

        public bool Verified { get; private set; }

        public bool Premium { get; private set; }

        public long EmojiStatus { get; private set; }

        // The symbol's color of an emoji status that is a gift, 0xFFRRGGBB, and 0 for any other.
        public long EmojiStatusColor { get; private set; }

        public long BotVerification { get; private set; }

        internal void Read(IClientService clientService)
        {
            if (Chat == null && Id != 0 && clientService.TryGetChat(Id, out Chat chat))
            {
                Find(chat);
            }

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

    // The chats or message senders of a list a view model keeps, as a Loom page's rows: it follows the list, and when
    // what a row shows changes, it replaces that row and no other. Their pictures follow their own
    // updates through LoomPictures.
    public sealed partial class LoomChats : RangeObservableCollection<LoomChat>, IDisposable
    {
        private readonly IClientService _clientService;
        private readonly IEventAggregator _aggregator;
        private readonly IList _source;
        private readonly DispatcherQueue _dispatcherQueue;

        // Read on TDLib's thread, so the ids are kept apart from the rows, which change on the UI one.
        private readonly object _lock = new();
        private const int ChatKey = 0;
        private const int UserKey = 1;
        private const int SupergroupKey = 2;

        // A user's id may equal a chat's, so the kind of owner is part of the key.
        private readonly HashSet<(int, long)> _ids = new();
        private HashSet<(int, long)> _changed = new();
        private HashSet<(int, long)> _changing = new();
        private bool _posted;
        private bool _disposed;

        public LoomChats(IClientService clientService, IEventAggregator aggregator, IList source)
        {
            _clientService = clientService;
            _aggregator = aggregator;
            _source = source;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            AddRange(Make(source));
            Collect();

            if (source is INotifyCollectionChanged changes)
            {
                changes.CollectionChanged += OnSourceChanged;
            }

            aggregator.Subscribe<UpdateChatTitle>(this, Handle)
                .Subscribe<UpdateChatEmojiStatus>(Handle)
                .Subscribe<UpdateUser>(Handle)
                .Subscribe<UpdateSupergroup>(Handle);
        }

        // From any thread. For what only the page knows a row shows.
        public void Refresh(long chatId) => Mark((ChatKey, chatId));

        private void Mark((int, long) key)
        {
            lock (_lock)
            {
                if (_disposed || !_ids.Contains(key) || !_changed.Add(key) || _posted)
                {
                    return;
                }

                _posted = true;
            }

            _dispatcherQueue.TryEnqueue(Flush);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                _ids.Clear();
                _changed.Clear();
            }

            _aggregator.Unsubscribe(this);

            if (_source is INotifyCollectionChanged changes)
            {
                changes.CollectionChanged -= OnSourceChanged;
            }
        }

        private void Handle(UpdateChatTitle update) => Refresh(update.ChatId);

        private void Handle(UpdateChatEmojiStatus update) => Refresh(update.ChatId);

        private void Handle(UpdateUser update) => Mark((UserKey, update.User.Id));

        private void Handle(UpdateSupergroup update) => Mark((SupergroupKey, update.Supergroup.Id));

        private void OnSourceChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add when e.NewStartingIndex >= 0:
                    InsertRange(e.NewStartingIndex, Make(e.NewItems));
                    break;
                case NotifyCollectionChangedAction.Remove when e.OldStartingIndex >= 0:
                    RemoveRange(e.OldStartingIndex, e.OldItems.Count);
                    break;
                case NotifyCollectionChangedAction.Replace when e.NewStartingIndex >= 0:
                    for (int i = 0; i < e.NewItems.Count; i++)
                    {
                        this[e.NewStartingIndex + i] = LoomChat.Of(_clientService, e.NewItems[i]);
                    }
                    break;
                default:
                    ReplaceWith(Make(_source));
                    break;
            }

            Collect();
        }

        private List<LoomChat> Make(IList items)
        {
            var rows = new List<LoomChat>(items.Count);

            for (int i = 0; i < items.Count; i++)
            {
                rows.Add(LoomChat.Of(_clientService, items[i]));
            }

            return rows;
        }

        private void Collect()
        {
            lock (_lock)
            {
                _ids.Clear();

                for (int i = 0; i < Count; i++)
                {
                    var row = this[i];
                    if (row.Id != 0)
                    {
                        _ids.Add((ChatKey, row.Id));
                    }

                    if (row.UserId != 0)
                    {
                        _ids.Add((UserKey, row.UserId));
                    }
                    else if (row.SupergroupId != 0)
                    {
                        _ids.Add((SupergroupKey, row.SupergroupId));
                    }
                }
            }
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
            for (int i = 0; i < Count; i++)
            {
                var row = this[i];
                if (changed.Contains((ChatKey, row.Id)) || (row.UserId != 0 && changed.Contains((UserKey, row.UserId))) || (row.SupergroupId != 0 && changed.Contains((SupergroupKey, row.SupergroupId))))
                {
                    row.Read(_clientService);
                    Change(i);
                }
            }

            changed.Clear();
        }
    }
}
