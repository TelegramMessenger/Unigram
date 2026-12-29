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
using Telegram.Common;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.ViewModels.News
{
    public enum NewsSourcesStep
    {
        None,
        Archive,
        Folders
    }

    /// <summary>
    /// What Added asks over its posts: whether archived channels belong there, when there are any,
    /// then which folders' channels do. Each is asked until it is answered here, in News Settings or
    /// on another device.
    /// </summary>
    public partial class NewsSourcesQuestion
    {
        private const int ArchiveLimit = 1000;

        private readonly IClientService _clientService;
        private readonly ISettingsService _settingsService;

        private readonly HashSet<int> _selected = new();

        private bool _loading;
        private bool _loaded;

        public NewsSourcesQuestion(IClientService clientService, ISettingsService settingsService)
        {
            _clientService = clientService;
            _settingsService = settingsService;
        }

        /// <summary>
        /// Raised when the question loads or changes, the choice does, or a save starts or ends.
        /// </summary>
        public event EventHandler Changed;

        /// <summary>
        /// Whether it is not known yet if there is anything to ask.
        /// </summary>
        public bool IsLoading => _loading && !_loaded;

        public NewsSourcesStep Step { get; private set; }

        public int ArchivedCount { get; private set; }

        public IReadOnlyList<ChatFolderInfo> Folders { get; private set; } = Array.Empty<ChatFolderInfo>();

        public int SelectedCount => _selected.Count;

        public bool IsSaving { get; private set; }

        public async Task LoadAsync()
        {
            Update();

            var settings = _settingsService.News;
            if (_loading || (settings.IsArchiveAnswered && settings.AreFoldersAnswered))
            {
                return;
            }

            _loading = true;

            var archivedTask = settings.IsArchiveAnswered ? Task.FromResult(0) : GetArchivedCountAsync();
            var foldersTask = GetFoldersAsync(_clientService, false);

            var archived = await archivedTask;
            var folders = await foldersTask;

            _loading = false;
            _loaded = true;

            ArchivedCount = archived;

            // The same list stays, or the card would create its chips again.
            if (!Folders.Select(x => x.Id).SequenceEqual(folders.Select(x => x.Id)))
            {
                Folders = folders;
                _selected.IntersectWith(folders.Select(x => x.Id));
            }

            Update();
        }

        // The archive has to be loaded to its end to know what is in it.
        private async Task<int> GetArchivedCountAsync()
        {
            var response = await _clientService.SendAsync(new GetChats(new ChatListArchive(), ArchiveLimit));
            if (response is not Td.Api.Chats chats)
            {
                return 0;
            }

            var count = 0;

            foreach (var chatId in chats.ChatIds)
            {
                if (_clientService.TryGetChat(chatId, out Chat chat)
                    && chat.Type is ChatTypeSupergroup { IsChannel: true }
                    && _clientService.TryGetSupergroup(chat, out Supergroup supergroup)
                    && supergroup.IsMember())
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// Returns the folders that can be a source and hold a channel. When none holds one,
        /// <paramref name="orEmpty"/> returns the others instead of nothing.
        /// </summary>
        public static async Task<IReadOnlyList<ChatFolderInfo>> GetFoldersAsync(IClientService clientService, bool orEmpty)
        {
            var folders = new List<ChatFolderInfo>();
            var withChannels = new List<ChatFolderInfo>();

            foreach (var info in clientService.ChatFolders)
            {
                var response = await clientService.SendAsync(new GetChatFolder(info.Id));
                if (response is ChatFolder folder && IsSource(folder))
                {
                    folders.Add(info);

                    if (HasChannel(clientService, folder.PinnedChatIds) || HasChannel(clientService, folder.IncludedChatIds))
                    {
                        withChannels.Add(info);
                    }
                }
            }

            return withChannels.Count > 0 || !orEmpty ? withChannels : folders;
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

        private static bool HasChannel(IClientService clientService, IReadOnlyList<long> chatIds)
        {
            foreach (var chatId in chatIds)
            {
                if (clientService.TryGetChat(chatId, out Chat chat) && chat.Type is ChatTypeSupergroup { IsChannel: true })
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Moves to what is left to ask. A choice found in the account's settings was made on
        /// another device, or in News Settings.
        /// </summary>
        public void Update()
        {
            var answers = _settingsService.News;
            var settings = _clientService.NewsfeedSettings;

            if (settings is { ExcludeArchivedChats: true })
            {
                answers.IsArchiveAnswered = true;
            }

            if (settings is { ChatFolderIds.Count: > 0 })
            {
                answers.AreFoldersAnswered = true;
            }

            if (settings == null)
            {
                Step = NewsSourcesStep.None;
            }
            else if (ArchivedCount > 0 && !answers.IsArchiveAnswered)
            {
                Step = NewsSourcesStep.Archive;
            }
            else if (Folders.Count > 0 && !answers.AreFoldersAnswered)
            {
                Step = NewsSourcesStep.Folders;
            }
            else
            {
                Step = NewsSourcesStep.None;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        public bool IsSelected(int folderId)
        {
            return _selected.Contains(folderId);
        }

        public void Toggle(int folderId)
        {
            if (IsSaving)
            {
                return;
            }

            if (!_selected.Remove(folderId))
            {
                _selected.Add(folderId);
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Returns null when there is nothing to answer.
        /// </summary>
        public async Task<Td.Api.Object> AnswerArchiveAsync(bool include)
        {
            if (IsSaving || Step != NewsSourcesStep.Archive)
            {
                return null;
            }

            var response = await SaveAsync(!include, _clientService.NewsfeedSettings.ChatFolderIds);
            if (response is Ok)
            {
                _settingsService.News.IsArchiveAnswered = true;
            }

            Update();
            return response;
        }

        /// <summary>
        /// Returns null when there is nothing to answer.
        /// </summary>
        public async Task<Td.Api.Object> SaveFoldersAsync()
        {
            if (IsSaving || Step != NewsSourcesStep.Folders || _selected.Count == 0)
            {
                return null;
            }

            // Every folder is every channel, also the ones in none.
            var folderIds = _selected.Count == Folders.Count
                ? Vector<int>.Empty
                : _selected.ToArray();

            var response = await SaveAsync(_clientService.NewsfeedSettings.ExcludeArchivedChats, folderIds);
            if (response is Ok)
            {
                _settingsService.News.AreFoldersAnswered = true;
            }

            Update();
            return response;
        }

        private async Task<Td.Api.Object> SaveAsync(bool excludeArchived, Vector<int> folderIds)
        {
            IsSaving = true;
            Changed?.Invoke(this, EventArgs.Empty);

            var response = await _clientService.SendAsync(new SetNewsfeedSources(excludeArchived, folderIds));

            IsSaving = false;
            return response;
        }
    }
}
