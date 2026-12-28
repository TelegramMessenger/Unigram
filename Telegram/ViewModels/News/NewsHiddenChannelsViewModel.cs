//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.News
{
    /// <summary>
    /// The channels hidden from For you, in the order the server lists them.
    /// </summary>
    public partial class NewsHiddenChannelsViewModel : ViewModelBase, IIncrementalCollectionOwner
    {
        private const int PageSize = 50;
        private const int SearchFrom = 7;

        // An unhidden channel stays in it, since a page asked for earlier can still have it.
        private readonly HashSet<long> _listed = new();

        private readonly DebouncedProperty<string> _search;

        private string _query = string.Empty;
        private string _nextOffset = string.Empty;

        private int _version;

        public NewsHiddenChannelsViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _search = new DebouncedProperty<string>(Constants.TypingTimeout, UpdateQuery);

            Items = new IncrementalCollection<Chat>(this);
        }

        /// <summary>
        /// Raised once the last hidden channel is unhidden.
        /// </summary>
        public event EventHandler Emptied;

        public IncrementalCollection<Chat> Items { get; }

        /// <summary>
        /// All the hidden channels, not only the found ones.
        /// </summary>
        public int TotalCount { get; private set; }

        private bool _isSearchVisible;
        public bool IsSearchVisible
        {
            get => _isSearchVisible;
            set => Set(ref _isSearchVisible, value);
        }

        private bool _isEmpty;
        public bool IsEmpty
        {
            get => _isEmpty;
            set => Set(ref _isEmpty, value);
        }

        public string EmptyText => _query.Length > 0
            ? Strings.NoResult
            : Strings.NewsSettingsHiddenEmpty;

        // The parameter is the count News Settings shows.
        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is int totalCount)
            {
                UpdateTotalCount(totalCount);
            }

            return Task.CompletedTask;
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _search.Cancel();
        }

        // Once there it stays, or unhiding a few channels would move the rows under the pointer.
        private void UpdateTotalCount(int totalCount)
        {
            TotalCount = totalCount;
            IsSearchVisible |= totalCount >= SearchFrom;
        }

        public void Search(string query)
        {
            if (query.Length > 0)
            {
                _search.Set(query);
            }
            else
            {
                _search.Cancel();
                UpdateQuery(query);
            }
        }

        private void UpdateQuery(string query)
        {
            if (_query == query)
            {
                return;
            }

            _version++;
            _query = query;
            _nextOffset = string.Empty;
            _listed.Clear();

            IsEmpty = false;
            RaisePropertyChanged(nameof(EmptyText));

            // A list that was empty already doesn't ask by itself.
            Items.Restart();
            _ = Items.LoadMoreItemsAsync(PageSize);
        }

        public async Task<IncrementalLoadResult> LoadMoreItemsAsync(uint count)
        {
            var version = _version;
            var initial = _nextOffset.Length == 0;

            var response = await ClientService.SendAsync(new GetNewsfeedHiddenChats(_query, _nextOffset, PageSize));
            if (version != _version)
            {
                return new IncrementalLoadResult(0, false);
            }

            if (response is not NewsfeedHiddenChats hidden)
            {
                if (response is Error error)
                {
                    ShowToast(error);
                }

                return new IncrementalLoadResult(0, false);
            }

            if (initial && _query.Length == 0)
            {
                UpdateTotalCount(hidden.TotalCount);
            }

            var added = 0u;

            foreach (var item in hidden.Chats)
            {
                if (_listed.Add(item.ChatId) && ClientService.TryGetChat(item.ChatId, out Chat chat))
                {
                    Items.Add(chat);
                    added++;
                }
            }

            _nextOffset = hidden.NextOffset;

            var hasMoreItems = hidden.NextOffset.Length > 0;

            IsEmpty = Items.Count == 0 && !hasMoreItems;

            return new IncrementalLoadResult(added, hasMoreItems);
        }

        public async void Unhide(Chat chat)
        {
            var index = Items.IndexOf(chat);
            if (index < 0)
            {
                return;
            }

            var version = _version;

            Items.RemoveAt(index);
            UpdateTotalCount(TotalCount - 1);

            var response = await ClientService.SendAsync(new SetNewsfeedChatIsHidden(chat.Id, false));
            if (response is Error error)
            {
                UpdateTotalCount(TotalCount + 1);

                // Another search lists it by itself.
                if (version == _version)
                {
                    Items.Insert(Math.Min(index, Items.Count), chat);
                    IsEmpty = false;
                }

                ShowToast(error);
                return;
            }

            ShowToast(string.Format(Strings.NewsSettingsUnhidden, chat.Title), ToastPopupIcon.ThumbUp);

            if (Items.Count > 0 || Items.HasMoreItems)
            {
                return;
            }

            if (TotalCount > 0)
            {
                IsEmpty = true;
            }
            else
            {
                Emptied?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
