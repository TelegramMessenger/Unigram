//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.System.UserProfile;

namespace Telegram.ViewModels.News
{
    /// <summary>
    /// What the posts of For you are translated into, and the languages to leave as they are.
    /// </summary>
    public partial class NewsLanguages
    {
        /// <summary>
        /// Stands for the rest of the languages among the ones to pick from.
        /// </summary>
        public const int More = -1;

        private readonly ISettingsService _settingsService;

        // Normalized codes, apart from the target, which is sent as it was picked. The target is
        // never translated and is not among the skipped ones.
        private readonly HashSet<string> _skipped = new();

        public NewsLanguages(ISettingsService settingsService)
        {
            _settingsService = settingsService;
        }

        public string Target { get; private set; } = string.Empty;

        public string TargetName => NewsTranslator.GetLanguageName(NewsTranslator.Normalize(Target));

        /// <summary>
        /// The languages to pick from as not to translate, the target first.
        /// </summary>
        public IReadOnlyList<string> Items { get; private set; } = Array.Empty<string>();

        public int SkippedCount => _skipped.Count;

        public void Load(NewsfeedSettings settings)
        {
            var languageCode = settings?.RecommendedNewsfeedTranslationLanguageCode ?? string.Empty;
            var skipped = settings?.RecommendedNewsfeedDoNotTranslateLanguageCodes ?? Vector<string>.Empty;

            Target = languageCode.Length > 0
                ? languageCode
                : _settingsService.Translate.To;

            _skipped.Clear();

            foreach (var language in skipped)
            {
                _skipped.Add(NewsTranslator.Normalize(language));
            }

            // Never turned on: whoever types in a language most likely reads it.
            if (languageCode.Length == 0 && skipped.Count == 0)
            {
                foreach (var language in GetSystemLanguages())
                {
                    _skipped.Add(NewsTranslator.Normalize(language));
                }
            }

            UpdateItems();
        }

        public void SetTarget(string language)
        {
            Target = language;
            UpdateItems();
        }

        private static IReadOnlyList<string> GetSystemLanguages()
        {
            try
            {
                return GlobalizationPreferences.Languages;
            }
            catch (UnauthorizedAccessException)
            {
                // Windows can refuse to read the user's language preferences.
                return Array.Empty<string>();
            }
        }

        private void UpdateItems()
        {
            var target = NewsTranslator.Normalize(Target);
            var languages = new List<string>
            {
                target
            };

            void Add(string language)
            {
                language = NewsTranslator.Normalize(language);

                if (language.Length > 0 && !languages.Contains(language) && NewsTranslator.GetLanguageName(language) != null)
                {
                    languages.Add(language);
                }
            }

            _skipped.Remove(target);

            Add(LocaleService.Current.Id);

            foreach (var language in GetSystemLanguages())
            {
                Add(language);
            }

            foreach (var language in _settingsService.Translate.DoNot)
            {
                Add(language);
            }

            foreach (var language in _skipped)
            {
                Add(language);
            }

            Items = languages;
        }

        public bool IsSkipped(int index)
        {
            return index == 0 || _skipped.Contains(Items[index]);
        }

        /// <summary>
        /// Returns whether the language could be changed: the target stays.
        /// </summary>
        public bool Toggle(int index)
        {
            if (index == 0)
            {
                return false;
            }

            if (!_skipped.Remove(Items[index]))
            {
                _skipped.Add(Items[index]);
            }

            return true;
        }

        /// <summary>
        /// Picks among every language. Returns whether the choice was confirmed.
        /// </summary>
        public async Task<bool> ChooseAsync(INavigationService navigationService)
        {
            var target = NewsTranslator.Normalize(Target);
            var items = new List<LanguagePackInfo>();

            void Add(string language)
            {
                if (language == target || items.Any(x => x.Id == language))
                {
                    return;
                }

                items.Add(new LanguagePackInfo
                {
                    Id = language,
                    Name = NewsTranslator.GetLanguageName(language),
                    NativeName = new CultureInfo(language).NativeName
                });
            }

            foreach (var language in TranslateToPopup.Languages)
            {
                Add(NewsTranslator.Normalize(language));
            }

            foreach (var language in _skipped)
            {
                Add(language);
            }

            var popup = new DoNotTranslatePopup(items, _skipped);

            var confirm = await navigationService.ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary || popup.SelectedItems == null)
            {
                return false;
            }

            _skipped.Clear();
            _skipped.UnionWith(popup.SelectedItems);

            UpdateItems();
            return true;
        }

        public bool AreSkipped(IEnumerable<string> languages)
        {
            return _skipped.SetEquals(languages.Select(NewsTranslator.Normalize));
        }

        public string[] GetSkipped()
        {
            return _skipped.ToArray();
        }
    }
}
