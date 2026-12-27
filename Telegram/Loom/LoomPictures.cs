//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Threading;
using Telegram.Td.Api;
using Telegram.Views;

namespace Telegram.Services
{
    public enum LoomPictureOwner
    {
        Chat,
        User,
        Community,
        Given,
        Emoji,

        // The id is the color, 0xAARRGGBB, which is all there is to them.
        Particles,

        // An animation in the package, by LoomPictureHost.AssetOf.
        Asset,

        // A set the page has at hand, by its id.
        StickerSet,

        // A sticker the page has at hand, by its file's id.
        Sticker,

        // Not a picture: what a supergroup's chat looks like follows the supergroup, which its updates name.
        Supergroup
    }

    public readonly record struct LoomPictureKey(LoomPictureOwner Owner, long Id);

    // Replaced rather than changed, so a reader on another thread sees all of one or the other.
    public sealed record LoomEmoji(Sticker Sticker, string Outline);

    public interface ILoomPictures
    {
        void Add(LoomPictureHost host);

        void Remove(LoomPictureHost host);

        // Null until TDLib has answered. The ids asked for while the queue is busy go in one
        // request, which is the ids of a frame when the queue is the page's.
        LoomEmoji GetEmoji(long id, DispatcherQueue queue);

        void RequestOutline(long id);
    }

    // The account's updates, heard once for every Loom page and passed to those that show what
    // changed. Called on TDLib's thread.
    public sealed partial class LoomPictures : ILoomPictures
    {
        // What one GetCustomEmojiStickers takes.
        private const int EmojiPerRequest = 200;

        private readonly IClientService _clientService;

        private readonly object _lock = new();
        private LoomPictureHost[] _hosts = Array.Empty<LoomPictureHost>();

        // From here on under _emojiLock.
        private readonly object _emojiLock = new();
        private readonly Dictionary<long, LoomEmoji> _emoji = new();
        private readonly HashSet<long> _asked = new();
        private readonly HashSet<long> _outlined = new();
        private readonly List<long> _pending = new();
        private bool _sending;

        public LoomPictures(IClientService clientService, IEventAggregator aggregator)
        {
            _clientService = clientService;

            aggregator.Subscribe<UpdateChatPhoto>(this, Handle)
                .Subscribe<UpdateChatTitle>(Handle)
                .Subscribe<UpdateChatAccentColors>(Handle)
                .Subscribe<UpdateUser>(Handle)
                .Subscribe<UpdateSupergroup>(Handle)
                .Subscribe<UpdateCommunity>(Handle);
        }

        public void Add(LoomPictureHost host)
        {
            lock (_lock)
            {
                var hosts = new LoomPictureHost[_hosts.Length + 1];
                _hosts.CopyTo(hosts, 0);
                hosts[^1] = host;
                Volatile.Write(ref _hosts, hosts);
            }
        }

        public void Remove(LoomPictureHost host)
        {
            lock (_lock)
            {
                var index = Array.IndexOf(_hosts, host);
                if (index < 0)
                {
                    return;
                }

                var hosts = new LoomPictureHost[_hosts.Length - 1];
                Array.Copy(_hosts, 0, hosts, 0, index);
                Array.Copy(_hosts, index + 1, hosts, index, hosts.Length - index);
                Volatile.Write(ref _hosts, hosts);
            }
        }

        public LoomEmoji GetEmoji(long id, DispatcherQueue queue)
        {
            lock (_emojiLock)
            {
                if (_emoji.TryGetValue(id, out var emoji))
                {
                    return emoji;
                }

                if (!_asked.Add(id))
                {
                    return null;
                }

                _pending.Add(id);

                if (_sending)
                {
                    return null;
                }

                _sending = true;
            }

            if (queue == null || !queue.TryEnqueue(SendEmoji))
            {
                SendEmoji();
            }

            return null;
        }

        private void SendEmoji()
        {
            long[] ids;

            lock (_emojiLock)
            {
                ids = _pending.ToArray();
                _pending.Clear();
                _sending = false;
            }

            for (int i = 0; i < ids.Length; i += EmojiPerRequest)
            {
                var part = ids.AsSpan(i, Math.Min(EmojiPerRequest, ids.Length - i)).ToArray();
                _clientService.Send(new GetCustomEmojiStickers(part), response => OnEmoji(part, response));
            }
        }

        private void OnEmoji(long[] ids, Td.Api.Object response)
        {
            if (response is not Stickers stickers)
            {
                // Asked again by the next page that shows one.
                lock (_emojiLock)
                {
                    foreach (var id in ids)
                    {
                        _asked.Remove(id);
                    }
                }

                return;
            }

            foreach (var sticker in stickers.StickersValue)
            {
                if (sticker.FullType is not StickerFullTypeCustomEmoji customEmoji)
                {
                    continue;
                }

                lock (_emojiLock)
                {
                    _emoji[customEmoji.CustomEmojiId] = new LoomEmoji(sticker, null);
                }

                Changed(new LoomPictureKey(LoomPictureOwner.Emoji, customEmoji.CustomEmojiId));
            }
        }

        public void RequestOutline(long id)
        {
            LoomEmoji emoji;

            lock (_emojiLock)
            {
                if (!_emoji.TryGetValue(id, out emoji) || emoji.Outline != null || !_outlined.Add(id))
                {
                    return;
                }
            }

            _clientService.Send(new GetStickerOutlineSvgPath(emoji.Sticker.StickerValue.Id, false, false), response => OnOutline(id, response));
        }

        private void OnOutline(long id, Td.Api.Object response)
        {
            if (response is not Text text || string.IsNullOrEmpty(text.TextValue))
            {
                return;
            }

            lock (_emojiLock)
            {
                if (_emoji.TryGetValue(id, out var emoji))
                {
                    _emoji[id] = emoji with { Outline = text.TextValue };
                }
            }

            Changed(new LoomPictureKey(LoomPictureOwner.Emoji, id));
        }

        private void Handle(UpdateChatPhoto update) => Changed(new LoomPictureKey(LoomPictureOwner.Chat, update.ChatId));

        private void Handle(UpdateChatTitle update) => Changed(new LoomPictureKey(LoomPictureOwner.Chat, update.ChatId));

        private void Handle(UpdateChatAccentColors update) => Changed(new LoomPictureKey(LoomPictureOwner.Chat, update.ChatId));

        // A private chat's picture changes with UpdateChatTitle and UpdateChatAccentColors, which a change to its user brings.
        private void Handle(UpdateUser update) => Changed(new LoomPictureKey(LoomPictureOwner.User, update.User.Id));

        // Whether it is a forum, or a group of direct messages, is its picture's shape.
        private void Handle(UpdateSupergroup update) => Changed(new LoomPictureKey(LoomPictureOwner.Supergroup, update.Supergroup.Id));

        private void Handle(UpdateCommunity update) => Changed(new LoomPictureKey(LoomPictureOwner.Community, update.Community.Id));

        private void Changed(LoomPictureKey key)
        {
            var hosts = Volatile.Read(ref _hosts);

            for (int i = 0; i < hosts.Length; i++)
            {
                hosts[i].Changed(key);
            }
        }
    }
}
