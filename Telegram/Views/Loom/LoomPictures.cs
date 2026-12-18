//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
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
        Given
    }

    public readonly record struct LoomPictureKey(LoomPictureOwner Owner, long Id);

    public interface ILoomPictures
    {
        void Add(LoomPictureHost host);

        void Remove(LoomPictureHost host);
    }

    // The account's updates, heard once for every Loom page and passed to those that show what
    // changed. Called on TDLib's thread.
    public sealed partial class LoomPictures : ILoomPictures
    {
        // The id of the chat of a supergroup or a channel, from the supergroup's.
        private const long ZeroChannelId = -1000000000000L;

        private readonly object _lock = new();
        private LoomPictureHost[] _hosts = Array.Empty<LoomPictureHost>();

        public LoomPictures(IEventAggregator aggregator)
        {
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

        private void Handle(UpdateChatPhoto update) => Changed(new LoomPictureKey(LoomPictureOwner.Chat, update.ChatId));

        private void Handle(UpdateChatTitle update) => Changed(new LoomPictureKey(LoomPictureOwner.Chat, update.ChatId));

        private void Handle(UpdateChatAccentColors update) => Changed(new LoomPictureKey(LoomPictureOwner.Chat, update.ChatId));

        // A user's private chat has the user's id.
        private void Handle(UpdateUser update)
        {
            Changed(new LoomPictureKey(LoomPictureOwner.User, update.User.Id));
            Changed(new LoomPictureKey(LoomPictureOwner.Chat, update.User.Id));
        }

        // Whether it is a forum, or a group of direct messages, is its picture's shape.
        private void Handle(UpdateSupergroup update) => Changed(new LoomPictureKey(LoomPictureOwner.Chat, ZeroChannelId - update.Supergroup.Id));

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
