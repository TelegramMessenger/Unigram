//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.News.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.News
{
    /// <summary>
    /// The choices in News Settings. Nothing is sent before <see cref="SaveAsync"/>, since every
    /// change of the sources loads Added again.
    /// </summary>
    public partial class NewsSettingsViewModel : ViewModelBase, IHandle
    {
        private readonly HashSet<int> _selectedInterests = new();
        private readonly HashSet<int> _savedInterests = new();

        private readonly HashSet<int> _selectedFolders = new();

        // Changed here: what another device sets no longer replaces it.
        private bool _archiveChanged;
        private bool _foldersChanged;

        public NewsSettingsViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        public event EventHandler InterestsChanged;

        public event EventHandler FoldersChanged;

        public IReadOnlyList<NewsfeedInterestCategory> InterestCategories { get; private set; } = Array.Empty<NewsfeedInterestCategory>();

        public IReadOnlyList<ChatFolderInfo> Folders { get; private set; } = Array.Empty<ChatFolderInfo>();

        private bool _includeArchivedChats;
        public bool IncludeArchivedChats
        {
            get => _includeArchivedChats;
            set
            {
                if (Set(ref _includeArchivedChats, value))
                {
                    _archiveChanged = true;
                }
            }
        }

        // The parameter is the interests News already knows, to show until the server's come.
        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is NewsfeedInterestCategories interests)
            {
                UpdateInterests(interests);
            }

            UpdateSources();

            return Task.WhenAll(LoadInterestsAsync(), LoadFoldersAsync(), LoadHiddenCountAsync());
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateNewsfeedSettings>(this, Handle);
        }

        public void Handle(UpdateNewsfeedSettings update)
        {
            BeginOnUIThread(UpdateSources);
        }

        private void UpdateSources()
        {
            var settings = ClientService.NewsfeedSettings;

            if (!_archiveChanged)
            {
                Set(ref _includeArchivedChats, settings is not { ExcludeArchivedChats: true }, nameof(IncludeArchivedChats));
            }

            if (!_foldersChanged)
            {
                _selectedFolders.Clear();

                foreach (var folder in Folders)
                {
                    // None chosen is every channel.
                    if (settings == null || settings.ChatFolderIds.Count == 0 || settings.ChatFolderIds.Contains(folder.Id))
                    {
                        _selectedFolders.Add(folder.Id);
                    }
                }

                FoldersChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        #region Interests

        private async Task LoadInterestsAsync()
        {
            var response = await ClientService.SendAsync(new GetNewsfeedInterestCategories());
            if (response is NewsfeedInterestCategories interests)
            {
                UpdateInterests(interests);
            }
        }

        private void UpdateInterests(NewsfeedInterestCategories interests)
        {
            // The same list stays, or the popup would create its chips again.
            if (!AreTheSame(InterestCategories, interests.Categories))
            {
                InterestCategories = interests.Categories;
            }

            if (_selectedInterests.SetEquals(_savedInterests))
            {
                _selectedInterests.Clear();
                _selectedInterests.UnionWith(interests.SelectedCategoryIds);
            }

            _savedInterests.Clear();
            _savedInterests.UnionWith(interests.SelectedCategoryIds);

            InterestsChanged?.Invoke(this, EventArgs.Empty);
        }

        private static bool AreTheSame(IReadOnlyList<NewsfeedInterestCategory> x, IReadOnlyList<NewsfeedInterestCategory> y)
        {
            if (x.Count != y.Count)
            {
                return false;
            }

            for (int i = 0; i < x.Count; i++)
            {
                if (x[i].Id != y[i].Id || x[i].Title != y[i].Title || x[i].Emoji != y[i].Emoji || x[i].CustomEmojiId != y[i].CustomEmojiId)
                {
                    return false;
                }
            }

            return true;
        }

        public bool IsInterestSelected(int id)
        {
            return _selectedInterests.Contains(id);
        }

        public void ToggleInterest(int id)
        {
            if (!_selectedInterests.Remove(id))
            {
                _selectedInterests.Add(id);
            }

            InterestsChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        #region Folders

        private async Task LoadFoldersAsync()
        {
            var folders = new List<ChatFolderInfo>();
            var withChannels = new List<ChatFolderInfo>();

            foreach (var info in ClientService.ChatFolders)
            {
                var response = await ClientService.SendAsync(new GetChatFolder(info.Id));
                if (response is ChatFolder folder && IsSource(folder))
                {
                    folders.Add(info);

                    if (HasChannel(folder.PinnedChatIds) || HasChannel(folder.IncludedChatIds))
                    {
                        withChannels.Add(info);
                    }
                }
            }

            Folders = withChannels.Count > 0 ? withChannels : folders;
            UpdateSources();
        }

        // Only the folders made of picked chats: the others change on their own, with what is read
        // or muted.
        private static bool IsSource(ChatFolder folder)
        {
            return !folder.IncludeContacts
                && !folder.IncludeNonContacts
                && !folder.IncludeBots
                && !folder.IncludeGroups
                && !folder.IncludeChannels
                && !folder.ExcludeMuted
                && !folder.ExcludeRead;
        }

        private bool HasChannel(IReadOnlyList<long> chatIds)
        {
            foreach (var chatId in chatIds)
            {
                if (ClientService.TryGetChat(chatId, out Chat chat) && chat.Type is ChatTypeSupergroup { IsChannel: true })
                {
                    return true;
                }
            }

            return false;
        }

        public bool IsFolderSelected(int id)
        {
            return _selectedFolders.Contains(id);
        }

        public void ToggleFolder(int id)
        {
            if (_selectedFolders.Contains(id))
            {
                // The last one stays: none chosen would be every channel.
                if (_selectedFolders.Count == 1)
                {
                    return;
                }

                _selectedFolders.Remove(id);
            }
            else
            {
                _selectedFolders.Add(id);
            }

            _foldersChanged = true;
            FoldersChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        #region Hidden channels

        private int _hiddenCount;
        public int HiddenCount
        {
            get => _hiddenCount;
            set => Set(ref _hiddenCount, value);
        }

        private async Task LoadHiddenCountAsync()
        {
            var response = await ClientService.SendAsync(new GetNewsfeedHiddenChats(string.Empty, string.Empty, 1));
            if (response is NewsfeedHiddenChats hidden)
            {
                HiddenCount = hidden.TotalCount;
            }
        }

        /// <summary>
        /// Returns the channel to open, or null.
        /// </summary>
        public async Task<Chat> ShowHiddenChannelsAsync()
        {
            var popup = new NewsHiddenChannelsPopup();
            await ShowPopupAsync(popup, HiddenCount);

            HiddenCount = popup.ViewModel.TotalCount;

            return popup.SelectedChat;
        }

        #endregion

        /// <summary>
        /// Sends what was changed. Returns the interests if they were among it and are saved, or null.
        /// </summary>
        public async Task<IReadOnlyCollection<int>> SaveAsync()
        {
            var interests = await SaveInterestsAsync();
            var sources = await SaveSourcesAsync();

            if (interests is Error)
            {
                ShowToast(Strings.NewsInterestsError, ToastPopupIcon.Error);
            }
            else if (sources is Error error)
            {
                ShowToast(error);
            }
            else if (interests != null || sources != null)
            {
                ShowToast(Strings.NewsSettingsSaved, ToastPopupIcon.Success);
            }

            return interests is Ok ? _selectedInterests : null;
        }

        // Null when there is nothing to save.
        private async Task<Td.Api.Object> SaveInterestsAsync()
        {
            if (_selectedInterests.Count == 0 || _selectedInterests.SetEquals(_savedInterests))
            {
                return null;
            }

            return await ClientService.SendAsync(new SetNewsfeedInterestCategories(_selectedInterests.ToArray()));
        }

        private async Task<Td.Api.Object> SaveSourcesAsync()
        {
            var settings = ClientService.NewsfeedSettings;

            var excludeArchived = settings is { ExcludeArchivedChats: true };
            var folderIds = settings?.ChatFolderIds ?? Vector<int>.Empty;

            var newExcludeArchived = _archiveChanged ? !_includeArchivedChats : excludeArchived;
            var newFolderIds = folderIds;

            if (_foldersChanged)
            {
                newFolderIds = _selectedFolders.Count == Folders.Count
                    ? Vector<int>.Empty
                    : _selectedFolders.ToArray();
            }

            if (newExcludeArchived == excludeArchived && newFolderIds.ToHashSet().SetEquals(folderIds))
            {
                return null;
            }

            return await ClientService.SendAsync(new SetNewsfeedSources(newExcludeArchived, newFolderIds));
        }
    }
}
