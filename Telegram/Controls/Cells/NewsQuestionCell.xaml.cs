//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.ViewModels.News;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// A question in a feed, answered with one of two buttons or with chips, which the floating Save
    /// button then saves.
    /// </summary>
    public sealed partial class NewsQuestionCell : StackPanel
    {
        private NewsViewModel _viewModel;

        // Which of the two questions the cell shows.
        private bool _translation;

        // The list the chips were created for.
        private object _source;

        public NewsQuestionCell()
        {
            InitializeComponent();
        }

        public void UpdateSources(NewsViewModel viewModel)
        {
            _viewModel = viewModel;
            _translation = false;

            var question = viewModel.SourcesQuestion;

            if (question.Step == NewsSourcesStep.Archive)
            {
                var title = Locale.Declension(Strings.R.NewsSourcesArchive, question.ArchivedCount);

                ShowButtons(title, Strings.NewsSourcesYes, Strings.NewsSourcesNo, !question.IsSaving);
            }
            else if (question.Step == NewsSourcesStep.Folders)
            {
                var animated = ShowChips(Strings.NewsSourcesFolders, question.Folders);
                if (!animated)
                {
                    foreach (var folder in question.Folders)
                    {
                        AddChip(folder.Id, folder.Name.Text.Text);
                    }
                }

                foreach (var child in Chips.Children)
                {
                    if (child is NewsChip chip)
                    {
                        chip.SetChecked(question.IsSelected(chip.Id), animated);
                    }
                }
            }
        }

        public void UpdateTranslation(NewsViewModel viewModel)
        {
            _viewModel = viewModel;
            _translation = true;

            var question = viewModel.TranslationQuestion;
            var languages = question.Languages;

            if (question.Step == NewsTranslationStep.Offer)
            {
                var title = string.Format(Strings.NewsTranslatePrompt, languages.TargetName);

                ShowButtons(title, Strings.NewsTranslateYes, Strings.NewsTranslateNotNow, !question.IsSaving);
            }
            else if (question.Step == NewsTranslationStep.Languages)
            {
                var animated = ShowChips(Strings.NewsTranslateSkip, languages.Items);
                if (!animated)
                {
                    for (int i = 0; i < languages.Items.Count; i++)
                    {
                        AddChip(i, NewsTranslator.GetLanguageName(languages.Items[i]));
                    }

                    AddChip(NewsLanguages.More, Strings.NewsTranslateMore);
                }

                foreach (var child in Chips.Children)
                {
                    if (child is NewsChip chip && chip.Id != NewsLanguages.More)
                    {
                        chip.SetChecked(languages.IsSkipped(chip.Id), animated);
                    }
                }
            }
        }

        private void ShowButtons(string title, string accept, string decline, bool enabled)
        {
            TitleLabel.Text = title;

            AcceptButton.Content = accept;
            AcceptButton.IsEnabled = enabled;
            DeclineButton.Content = decline;
            DeclineButton.IsEnabled = enabled;

            Buttons.Visibility = Visibility.Visible;
            Chips.Visibility = Visibility.Collapsed;
        }

        // Returns whether the chips are already the ones of the list.
        private bool ShowChips(string title, object source)
        {
            TitleLabel.Text = title;

            Buttons.Visibility = Visibility.Collapsed;
            Chips.Visibility = Visibility.Visible;

            if (_source == source)
            {
                return true;
            }

            _source = source;

            foreach (var child in Chips.Children)
            {
                if (child is NewsChip chip)
                {
                    chip.Click -= OnChipClick;
                }
            }

            Chips.Children.Clear();
            return false;
        }

        private void AddChip(int id, string title)
        {
            var chip = new NewsChip(id, title);
            chip.Click += OnChipClick;

            Chips.Children.Add(chip);
        }

        private void OnChipClick(object sender, RoutedEventArgs e)
        {
            if (sender is not NewsChip chip)
            {
                return;
            }

            if (!_translation)
            {
                _viewModel.SourcesQuestion.Toggle(chip.Id);
            }
            else if (chip.Id == NewsLanguages.More)
            {
                _viewModel.TranslationQuestion.ChooseLanguages(_viewModel.NavigationService);
            }
            else
            {
                _viewModel.TranslationQuestion.ToggleLanguage(chip.Id);
            }
        }

        private void Accept_Click(object sender, RoutedEventArgs e)
        {
            if (_translation)
            {
                _viewModel.TranslationQuestion.Accept();
            }
            else
            {
                _viewModel.AnswerArchive(true);
            }
        }

        private void Decline_Click(object sender, RoutedEventArgs e)
        {
            if (_translation)
            {
                _viewModel.AnswerTranslation(false);
            }
            else
            {
                _viewModel.AnswerArchive(false);
            }
        }
    }
}
