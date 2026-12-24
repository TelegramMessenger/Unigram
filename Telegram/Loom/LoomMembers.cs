//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Telegram.Collections;
using Telegram.Services;
using Windows.UI.Xaml.Data;

namespace Telegram.Views
{
    // What a page of members tells its list, by the names of the page's own states.
    public interface ILoomMembersPage : ILoomRows
    {
        void MembersLoading();
    }

    // The members a Loom page lists: loaded as it scrolls, searched, and read again when who a row shows changes.
    public sealed class LoomMembers<T, TSource> where T : class where TSource : class, IList<T>, ISupportIncrementalLoading, INotifyCollectionChanged
    {
        private readonly LoomPageBase _page;
        private readonly ILoomMembersPage _rows;
        private LoomPeers? _peers;
        private bool _hasMore;

        public LoomMembers(LoomPageBase page, ILoomMembersPage rows, Func<object, string, TSource?> load, IDiffHandler<T> handler)
        {
            _page = page;
            _rows = rows;

            Items = new SearchCollection<T, TSource>(load!, handler);
            Items.CollectionChanged += OnCollectionChanged;
        }

        public SearchCollection<T, TSource> Items { get; }

        public bool HasMore => Items.HasMoreItems;

        public bool Loading { get; private set; }

        public string Query
        {
            get => Items.Query;
            set => Items.Query = value;
        }

        public async void Load()
        {
            if (Loading)
            {
                return;
            }

            Loading = true;
            _rows.MembersLoading();

            await Items.LoadMoreItemsAsync(20);

            // The last page's rows arrive before the source knows there are no more.
            _hasMore = HasMore;
            Loading = false;
            _rows.MembersLoading();
        }

        public T? Find(long key)
        {
            foreach (var item in Items)
            {
                if (LoomPeer.OwnerOf(_page.ClientService, item).Key == key)
                {
                    return item;
                }
            }

            return null;
        }

        public void Insert(T item)
        {
            Items.Source?.Insert(0, item);
        }

        // Takes a member off the list at once, and gives back what puts it there again if TDLib refuses.
        public Action? Take(T item)
        {
            var source = Items.Source;
            var index = source?.IndexOf(item) ?? -1;

            if (source == null || index == -1)
            {
                return null;
            }

            source.RemoveAt(index);

            return () =>
            {
                // A list that a search has replaced meanwhile was loaded with the member in it.
                if (ReferenceEquals(source, Items.Source))
                {
                    source.Insert(Math.Min(index, source.Count), item);
                }
            };
        }

        public void Changed(T item)
        {
            var index = Items.IndexOf(item);
            if (index != -1)
            {
                _rows.Changed(index);
            }
        }

        // Closing the page disposes what opening it made, and it may open again.
        public void Open()
        {
            _peers = new LoomPeers(_page.ClientService, _page.Aggregator, Items, _rows);
        }

        public void Close()
        {
            _peers?.Dispose();
            _peers = null;
        }

        // A search replaces the source, and with it whether there is more to load.
        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (_hasMore != HasMore)
            {
                _hasMore = HasMore;
                _rows.MembersLoading();
            }
        }
    }
}
