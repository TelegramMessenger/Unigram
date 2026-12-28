//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Td.Api;
using Telegram.ViewModels.News;
using Windows.UI.Xaml;

namespace Telegram.Views.News.Popups
{
    /// <summary>
    /// What News shows. The primary button only closes it: whoever opened it saves.
    /// </summary>
    public sealed partial class NewsSettingsPopup : ModalPopup
    {
        public NewsSettingsViewModel ViewModel => DataContext as NewsSettingsViewModel;

        // What the chips were created for.
        private IReadOnlyList<NewsfeedInterestCategory> _categories;
        private IReadOnlyList<ChatFolderInfo> _folders;
        private IReadOnlyList<string> _languages;

        // The chip after the languages, which opens the list of them all.
        private const int MoreLanguages = -1;

        public NewsSettingsPopup()
        {
            InitializeComponent();

            Title = Strings.NewsSettings;

            PrimaryButtonText = Strings.Done;
            SecondaryButtonText = Strings.Cancel;
        }

        public override void OnNavigatedTo(object parameter)
        {
            ViewModel.InterestsChanged += OnInterestsChanged;
            ViewModel.FoldersChanged += OnFoldersChanged;
            ViewModel.TranslationChanged += OnTranslationChanged;

            UpdateInterests();
            UpdateFolders();
            UpdateLanguages();
        }

        public override void OnNavigatedFrom()
        {
            ViewModel.InterestsChanged -= OnInterestsChanged;
            ViewModel.FoldersChanged -= OnFoldersChanged;
            ViewModel.TranslationChanged -= OnTranslationChanged;
        }

        private void OnInterestsChanged(object sender, EventArgs e)
        {
            UpdateInterests();
        }

        private void OnFoldersChanged(object sender, EventArgs e)
        {
            UpdateFolders();
        }

        private void OnTranslationChanged(object sender, EventArgs e)
        {
            UpdateLanguages();
        }

        private void UpdateInterests()
        {
            var animated = _categories == ViewModel.InterestCategories;
            if (!animated)
            {
                _categories = ViewModel.InterestCategories;
                Interests.Children.Clear();

                foreach (var category in _categories)
                {
                    var chip = new NewsChip(ViewModel.ClientService, category);
                    chip.Click += Interest_Click;

                    Interests.Children.Add(chip);
                }

                InterestsPanel.Visibility = _categories.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            foreach (var child in Interests.Children)
            {
                if (child is NewsChip chip)
                {
                    chip.SetChecked(ViewModel.IsInterestSelected(chip.Id), animated);
                }
            }
        }

        private void UpdateFolders()
        {
            var animated = _folders == ViewModel.Folders;
            if (!animated)
            {
                _folders = ViewModel.Folders;
                Folders.Children.Clear();

                foreach (var folder in _folders)
                {
                    var chip = new NewsChip(folder.Id, folder.Name.Text.Text);
                    chip.Click += Folder_Click;

                    Folders.Children.Add(chip);
                }

                FoldersPanel.Visibility = _folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            foreach (var child in Folders.Children)
            {
                if (child is NewsChip chip)
                {
                    chip.SetChecked(ViewModel.IsFolderSelected(chip.Id), animated);
                }
            }
        }

        private void UpdateLanguages()
        {
            var animated = _languages == ViewModel.Languages;
            if (!animated)
            {
                _languages = ViewModel.Languages;
                Languages.Children.Clear();

                for (int i = 0; i < _languages.Count; i++)
                {
                    AddLanguage(i, NewsTranslator.GetLanguageName(_languages[i]));
                }

                AddLanguage(MoreLanguages, Strings.NewsTranslateMore);
            }

            foreach (var child in Languages.Children)
            {
                if (child is NewsChip chip && chip.Id != MoreLanguages)
                {
                    chip.SetChecked(ViewModel.IsLanguageSkipped(chip.Id), animated);
                }
            }
        }

        private void AddLanguage(int id, string title)
        {
            var chip = new NewsChip(id, title);
            chip.Click += Language_Click;

            Languages.Children.Add(chip);
        }

        private void Language_Click(object sender, RoutedEventArgs e)
        {
            if (sender is NewsChip { Id: MoreLanguages })
            {
                ViewModel.ChooseLanguages();
            }
            else if (sender is NewsChip chip)
            {
                ViewModel.ToggleLanguage(chip.Id);
            }
        }

        private void Interest_Click(object sender, RoutedEventArgs e)
        {
            if (sender is NewsChip chip)
            {
                ViewModel.ToggleInterest(chip.Id);
            }
        }

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is NewsChip chip)
            {
                ViewModel.ToggleFolder(chip.Id);
            }
        }

        private Visibility ConvertHidden(int count)
        {
            return count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private string ConvertHiddenCount(int count)
        {
            return count.ToString("N0");
        }

        private async void HiddenChannels_Click(object sender, RoutedEventArgs e)
        {
            var chat = await ViewModel.ShowHiddenChannelsAsync();
            if (chat != null)
            {
                // Saves what was changed here, as Done does.
                Hide(ModalPopupResult.Primary);
                ViewModel.NavigationService.NavigateToChat(chat);
            }
        }
    }
}
