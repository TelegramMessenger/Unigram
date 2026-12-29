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
using Telegram.Views.Popups;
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
        private bool _translationChanged;

        public NewsSettingsViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _languages = new NewsLanguages(settingsService);
        }

        public event EventHandler InterestsChanged;

        public event EventHandler FoldersChanged;

        public event EventHandler TranslationChanged;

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
            UpdateTranslation();

            return Task.WhenAll(LoadInterestsAsync(), LoadFoldersAsync(), LoadHiddenCountAsync());
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateNewsfeedSettings>(this, Handle);
        }

        public void Handle(UpdateNewsfeedSettings update)
        {
            BeginOnUIThread(() =>
            {
                UpdateSources();
                UpdateTranslation();
            });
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

        #region Translation

        private readonly NewsLanguages _languages;

        /// <summary>
        /// Translating is part of Premium, and is not offered without it.
        /// </summary>
        public bool CanTranslate => ClientService.IsPremium;

        private bool _isTranslationEnabled;
        public bool IsTranslationEnabled
        {
            get => _isTranslationEnabled;
            set
            {
                if (Set(ref _isTranslationEnabled, value))
                {
                    _translationChanged = true;
                }
            }
        }

        private string _translationTargetName;
        public string TranslationTargetName
        {
            get => _translationTargetName;
            set => Set(ref _translationTargetName, value);
        }

        /// <summary>
        /// The languages to pick from as not to translate, the target first.
        /// </summary>
        public IReadOnlyList<string> Languages => _languages.Items;

        private void UpdateTranslation()
        {
            if (_translationChanged)
            {
                return;
            }

            var settings = ClientService.NewsfeedSettings;

            _languages.Load(settings);

            Set(ref _isTranslationEnabled, settings?.RecommendedNewsfeedTranslationLanguageCode.Length > 0, nameof(IsTranslationEnabled));
            UpdateLanguages();
        }

        private void UpdateLanguages()
        {
            TranslationTargetName = _languages.TargetName;
            TranslationChanged?.Invoke(this, EventArgs.Empty);
        }

        public bool IsLanguageSkipped(int index)
        {
            return _languages.IsSkipped(index);
        }

        public void ToggleLanguage(int index)
        {
            if (_languages.Toggle(index))
            {
                _translationChanged = true;
                TranslationChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public async void ChooseTranslationTarget()
        {
            var popup = new TranslateToPopup();

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary && popup.SelectedItem != null && popup.SelectedItem != _languages.Target)
            {
                _languages.SetTarget(popup.SelectedItem);
                _translationChanged = true;

                UpdateLanguages();
            }
        }

        public async void ChooseLanguages()
        {
            var chosen = await _languages.ChooseAsync(NavigationService);
            if (chosen)
            {
                _translationChanged = true;
                UpdateLanguages();
            }
        }

        #endregion

        #region Folders

        private async Task LoadFoldersAsync()
        {
            Folders = await NewsSourcesQuestion.GetFoldersAsync(ClientService, true);
            UpdateSources();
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
            var translation = await SaveTranslationAsync();

            // What was chosen here is not asked again in the feed.
            if (_archiveChanged && sources is not Error)
            {
                Settings.News.IsArchiveAnswered = true;
            }

            if (_foldersChanged && sources is not Error)
            {
                Settings.News.AreFoldersAnswered = true;
            }

            if (_translationChanged && translation is not Error)
            {
                Settings.News.IsTranslationAnswered = true;
            }

            if (interests is Error)
            {
                ShowToast(Strings.NewsInterestsError, ToastPopupIcon.Error);
            }
            else if (sources is Error error)
            {
                ShowToast(error);
            }
            else if (translation is Error translationError)
            {
                ShowToast(translationError);
            }
            else if (interests != null || sources != null || translation != null)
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

        private async Task<Td.Api.Object> SaveTranslationAsync()
        {
            if (!_translationChanged)
            {
                return null;
            }

            var settings = ClientService.NewsfeedSettings;

            var languageCode = settings?.RecommendedNewsfeedTranslationLanguageCode ?? string.Empty;
            var skipped = settings?.RecommendedNewsfeedDoNotTranslateLanguageCodes ?? Vector<string>.Empty;

            var newLanguageCode = _isTranslationEnabled ? _languages.Target : string.Empty;

            if (newLanguageCode == languageCode && _languages.AreSkipped(skipped))
            {
                return null;
            }

            return await ClientService.SendAsync(new SetRecommendedNewsfeedTranslationSettings(newLanguageCode, _languages.GetSkipped()));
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
