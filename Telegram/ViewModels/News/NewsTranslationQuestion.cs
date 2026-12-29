//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Threading.Tasks;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.ViewModels.News
{
    public enum NewsTranslationStep
    {
        None,
        Offer,
        Languages
    }

    /// <summary>
    /// What For you asks among its posts: whether to translate them, then the languages not to. It is
    /// asked until it is answered here, in News Settings or on another device, and with Premium only,
    /// which translating is part of.
    /// </summary>
    public partial class NewsTranslationQuestion
    {
        private readonly IClientService _clientService;
        private readonly ISettingsService _settingsService;

        public NewsTranslationQuestion(IClientService clientService, ISettingsService settingsService)
        {
            _clientService = clientService;
            _settingsService = settingsService;

            Languages = new NewsLanguages(settingsService);
        }

        /// <summary>
        /// Raised when the question or the choice changes, or a save starts or ends.
        /// </summary>
        public event EventHandler Changed;

        public NewsTranslationStep Step { get; private set; }

        public NewsLanguages Languages { get; }

        public bool IsSaving { get; private set; }

        public void Update()
        {
            var answers = _settingsService.News;
            var settings = _clientService.NewsfeedSettings;

            if (settings != null && settings.RecommendedNewsfeedTranslationLanguageCode.Length > 0)
            {
                answers.IsTranslationAnswered = true;
            }

            if (settings == null || answers.IsTranslationAnswered || !_clientService.IsPremium)
            {
                Step = NewsTranslationStep.None;
            }
            else if (Step == NewsTranslationStep.None)
            {
                Languages.Load(settings);

                if (Languages.TargetName != null)
                {
                    Step = NewsTranslationStep.Offer;
                }
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Goes on to the languages to leave out, which <see cref="AnswerAsync"/> then saves.
        /// </summary>
        public void Accept()
        {
            if (IsSaving || Step != NewsTranslationStep.Offer)
            {
                return;
            }

            Languages.Load(_clientService.NewsfeedSettings);
            Step = NewsTranslationStep.Languages;

            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void ToggleLanguage(int index)
        {
            if (!IsSaving && Languages.Toggle(index))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public async void ChooseLanguages(INavigationService navigationService)
        {
            if (IsSaving)
            {
                return;
            }

            var chosen = await Languages.ChooseAsync(navigationService);
            if (chosen)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Returns null when there is nothing to answer.
        /// </summary>
        public async Task<Td.Api.Object> AnswerAsync(bool translate)
        {
            if (IsSaving || Step == NewsTranslationStep.None)
            {
                return null;
            }

            IsSaving = true;
            Changed?.Invoke(this, EventArgs.Empty);

            var response = await _clientService.SendAsync(translate
                ? new SetRecommendedNewsfeedTranslationSettings(Languages.Target, Languages.GetSkipped())
                : new SetRecommendedNewsfeedTranslationSettings(string.Empty, _clientService.NewsfeedSettings.RecommendedNewsfeedDoNotTranslateLanguageCodes));

            IsSaving = false;

            if (response is Ok)
            {
                _settingsService.News.IsTranslationAnswered = true;
            }

            Update();
            return response;
        }
    }
}
