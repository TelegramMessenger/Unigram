//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Native;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Windows.UI.Xaml;

namespace Telegram.ViewModels.News
{
    public enum NewsTranslationState
    {
        /// <summary>
        /// Shown as it was written.
        /// </summary>
        None,
        Translating,
        Translated,

        /// <summary>
        /// Translated, with the user looking at the original.
        /// </summary>
        Original
    }

    /// <summary>
    /// The translation of one post, whichever rows show it.
    /// </summary>
    public partial class NewsTranslation
    {
        public NewsTranslation(long chatId, long messageId, string source)
        {
            ChatId = chatId;
            MessageId = messageId;
            Source = source;
        }

        public long ChatId { get; }

        public long MessageId { get; }

        public string Source { get; }

        /// <summary>
        /// The language the post is written in: null until it is identified, empty when there is
        /// nothing in it to translate.
        /// </summary>
        public string Language { get; set; }

        /// <summary>
        /// Set when the language comes from the script alone, which was compared with the target's.
        /// </summary>
        public bool IsGuessed { get; set; }

        public bool IsIdentifying { get; set; }

        /// <summary>
        /// Set once the post was on screen: only those are translated.
        /// </summary>
        public bool IsWanted { get; set; }

        public bool IsRequested { get; set; }

        public bool IsFailed { get; set; }

        public bool IsOriginalShown { get; set; }

        public FormattedText Text { get; set; }

        public StyledText StyledText { get; set; }
    }

    /// <summary>
    /// Translates the posts of For you as they come on screen, several to a request. Used on the
    /// UI thread only.
    /// </summary>
    public partial class NewsTranslator
    {
        // What one request takes.
        private const int MaxPosts = 20;
        private const int MaxLength = 32000;

        // Posts below the screen whose language is identified before they are reached, so that
        // their rows come in already saying they are being translated.
        private const int IdentifyAhead = 12;

        private const int MaxKept = 600;

        // A language that could not be told, of a post that is clearly not in the target's.
        private const string UnknownLanguage = "?";

        private readonly IClientService _clientService;

        private readonly Dictionary<(long ChatId, long MessageId), NewsTranslation> _translations = new();

        private readonly List<NewsTranslation> _unidentified = new();
        private readonly List<NewsTranslation> _queue = new();
        private int _queueLength;

        private readonly DispatcherTimer _queueTimer;

        private string _languageCode = string.Empty;
        private string _target = string.Empty;
        private readonly HashSet<string> _doNotTranslate = new();

        // Changes with the target, for the answers still to come for the previous one.
        private int _generation;

        private bool _identifying;

        // Set once the server refuses to translate more.
        private bool _refused;

        public NewsTranslator(IClientService clientService)
        {
            _clientService = clientService;

            _queueTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(80)
            };

            _queueTimer.Tick += OnQueueTimerTick;

            UpdateSettings(clientService.NewsfeedSettings);
        }

        /// <summary>
        /// Raised when the state of any post may have changed.
        /// </summary>
        public event EventHandler Changed;

        /// <summary>
        /// The language posts are translated into, normalized; empty when they are not.
        /// </summary>
        public string Target => _target;

        public bool IsEnabled => _target.Length > 0 && _clientService.IsPremium;

        public void UpdateSettings(NewsfeedSettings settings)
        {
            var languageCode = settings?.RecommendedNewsfeedTranslationLanguageCode ?? string.Empty;
            var doNotTranslate = settings?.RecommendedNewsfeedDoNotTranslateLanguageCodes ?? Vector<string>.Empty;

            if (languageCode != _languageCode)
            {
                _languageCode = languageCode;
                _target = Normalize(languageCode);
                _refused = false;
                _generation++;

                _queue.Clear();
                _queueLength = 0;
                _queueTimer.Stop();

                foreach (var translation in _translations.Values)
                {
                    translation.Text = null;
                    translation.StyledText = null;
                    translation.IsRequested = false;
                    translation.IsFailed = false;
                    translation.IsOriginalShown = false;

                    if (translation.IsGuessed)
                    {
                        translation.Language = null;
                        translation.IsGuessed = false;
                    }
                }
            }

            _doNotTranslate.Clear();

            foreach (var language in doNotTranslate)
            {
                _doNotTranslate.Add(Normalize(language));
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Lets go of the translations of a feed that starts over, once there are many.
        /// </summary>
        public void Trim()
        {
            if (_translations.Count > MaxKept)
            {
                _translations.Clear();
            }
        }

        public NewsTranslationState GetState(NewsFeedEntry entry)
        {
            var translation = entry.Translation;
            if (translation == null || !IsEnabled || !IsForeign(translation))
            {
                return NewsTranslationState.None;
            }
            else if (translation.Text != null)
            {
                return translation.IsOriginalShown
                    ? NewsTranslationState.Original
                    : NewsTranslationState.Translated;
            }

            return _refused || translation.IsFailed
                ? NewsTranslationState.None
                : NewsTranslationState.Translating;
        }

        private bool IsForeign(NewsTranslation translation)
        {
            return !string.IsNullOrEmpty(translation.Language)
                && translation.Language != _target
                && !_doNotTranslate.Contains(translation.Language);
        }

        public void ToggleOriginal(NewsFeedEntry entry)
        {
            if (entry.Translation?.Text != null)
            {
                entry.Translation.IsOriginalShown = !entry.Translation.IsOriginalShown;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Called with the rows on screen, on every view change.
        /// </summary>
        public void Update(NewsFeedCollection items, int firstVisible, int lastVisible)
        {
            if (!IsEnabled || firstVisible < 0)
            {
                return;
            }

            var changed = false;
            var last = Math.Min(lastVisible + IdentifyAhead, items.Count - 1);

            for (int i = firstVisible; i <= last; i++)
            {
                var entry = items[i];
                if (entry.Translation == null)
                {
                    entry.Translation = GetTranslation(entry);

                    // The same post was in the feed before it started over.
                    changed |= GetState(entry) != NewsTranslationState.None;
                }

                var translation = entry.Translation;
                if (translation == null)
                {
                    continue;
                }

                if (translation.Language == null && !translation.IsIdentifying && !_refused)
                {
                    translation.IsIdentifying = true;
                    _unidentified.Add(translation);
                }

                if (i <= lastVisible)
                {
                    translation.IsWanted = true;
                    changed |= Request(translation);
                }
            }

            if (_unidentified.Count > 0 && !_identifying)
            {
                IdentifyLanguages();
            }

            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        private NewsTranslation GetTranslation(NewsFeedEntry entry)
        {
            if (entry.IsInterests || entry.IsSponsored)
            {
                return null;
            }

            var message = entry.Message;
            var source = message.Content is MessageRichMessage rich
                ? rich.Message.ToPlainText()
                : message.Content.GetCaption()?.Text;

            if (string.IsNullOrEmpty(source))
            {
                return null;
            }

            var key = (message.ChatId, message.Id);

            // An edited post is translated again.
            if (!_translations.TryGetValue(key, out NewsTranslation translation) || translation.Source != source)
            {
                translation = new NewsTranslation(message.ChatId, message.Id, source);
                _translations[key] = translation;
            }

            return translation;
        }

        #region Language

        private async void IdentifyLanguages()
        {
            _identifying = true;

            while (_unidentified.Count > 0)
            {
                var batch = _unidentified.ToArray();
                _unidentified.Clear();

                var languages = await Task.Run(() => IdentifyLanguages(batch));
                var changed = false;

                for (int i = 0; i < batch.Length; i++)
                {
                    var translation = batch[i];
                    translation.IsIdentifying = false;
                    translation.IsGuessed = languages[i].Length == 0;
                    translation.Language = translation.IsGuessed
                        ? GuessLanguage(translation.Source, _target)
                        : languages[i];

                    changed |= IsForeign(translation);

                    if (translation.IsWanted)
                    {
                        Request(translation);
                    }
                }

                if (changed)
                {
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }

            _identifying = false;
        }

        // Empty for those it can't tell.
        private static string[] IdentifyLanguages(NewsTranslation[] batch)
        {
            var languages = new string[batch.Length];

            for (int i = 0; i < batch.Length; i++)
            {
                var language = Normalize(LanguageIdentification.IdentifyLanguage(batch[i].Source));
                languages[i] = language == "und" ? string.Empty : language;
            }

            return languages;
        }

        /// <summary>
        /// A language code without its region or script, under the one name it goes by here.
        /// </summary>
        public static string Normalize(string language)
        {
            if (string.IsNullOrEmpty(language))
            {
                return string.Empty;
            }

            var end = language.IndexOfAny(_separators);
            if (end >= 0)
            {
                language = language.Substring(0, end);
            }

            language = language.ToLowerInvariant();

            return language switch
            {
                "iw" => "he",
                "in" => "id",
                "nb" => "no",
                _ => language
            };
        }

        private static readonly char[] _separators = { '-', '_' };

        /// <summary>
        /// The name to show, or null for a language that has none.
        /// </summary>
        public static string GetLanguageName(string language)
        {
            return string.IsNullOrEmpty(language) || language == UnknownLanguage
                ? null
                : TranslateService.LanguageName(language);
        }

        private enum Script
        {
            None,
            Latin,
            Cyrillic,
            Arabic,
            Han,
            Other
        }

        // A few words are often too little to tell a language from, but enough to see that they are
        // not in the reader's script.
        private static string GuessLanguage(string text, string target)
        {
            const int minLetters = 8;

            Span<int> counts = stackalloc int[(int)Script.Other + 1];
            counts.Clear();

            var letters = 0;

            foreach (var c in text)
            {
                var script = GetScript(c);
                if (script != Script.None)
                {
                    counts[(int)script]++;
                    letters++;
                }
            }

            var known = GetLanguageScript(target);
            if (letters < minLetters || known == Script.Other || counts[(int)known] * 2 >= letters)
            {
                return string.Empty;
            }

            if (counts[(int)Script.Cyrillic] * 2 > letters)
            {
                return "ru";
            }
            else if (counts[(int)Script.Arabic] * 2 > letters)
            {
                return "ar";
            }
            else if (counts[(int)Script.Han] * 2 > letters)
            {
                return "zh";
            }

            return UnknownLanguage;
        }

        private static Script GetScript(char c)
        {
            if (!char.IsLetter(c))
            {
                return Script.None;
            }
            else if (c < 0x0250)
            {
                return Script.Latin;
            }
            else if (c >= 0x0400 && c < 0x0530)
            {
                return Script.Cyrillic;
            }
            else if ((c >= 0x0600 && c < 0x0780) || (c >= 0xFB50 && c < 0xFF00))
            {
                return Script.Arabic;
            }
            else if (c >= 0x4E00 && c < 0xA000)
            {
                return Script.Han;
            }

            return Script.Other;
        }

        // Other for a language whose script isn't told apart, where nothing is guessed.
        private static Script GetLanguageScript(string language)
        {
            switch (language)
            {
                case "be":
                case "bg":
                case "kk":
                case "ky":
                case "mk":
                case "mn":
                case "ru":
                case "sr":
                case "tg":
                case "tt":
                case "uk":
                    return Script.Cyrillic;
                case "ar":
                case "ckb":
                case "fa":
                case "ku":
                case "ps":
                case "sd":
                case "ur":
                    return Script.Arabic;
                case "zh":
                    return Script.Han;
                case "am":
                case "bn":
                case "el":
                case "gu":
                case "he":
                case "hi":
                case "hy":
                case "ja":
                case "ka":
                case "km":
                case "kn":
                case "ko":
                case "lo":
                case "ml":
                case "mr":
                case "my":
                case "ne":
                case "pa":
                case "si":
                case "ta":
                case "te":
                case "th":
                case "yi":
                    return Script.Other;
                default:
                    return Script.Latin;
            }
        }

        #endregion

        #region Requests

        private bool Request(NewsTranslation translation)
        {
            if (translation.IsRequested || translation.Text != null || translation.IsFailed || _refused || !IsForeign(translation))
            {
                return false;
            }

            if (_queue.Count > 0 && _queueLength + translation.Source.Length > MaxLength)
            {
                SendQueue();
            }

            translation.IsRequested = true;

            _queue.Add(translation);
            _queueLength += translation.Source.Length;

            if (_queue.Count == MaxPosts)
            {
                SendQueue();
            }
            else if (!_queueTimer.IsEnabled)
            {
                _queueTimer.Start();
            }

            return true;
        }

        private void OnQueueTimerTick(object sender, object e)
        {
            SendQueue();
        }

        private async void SendQueue()
        {
            _queueTimer.Stop();

            if (_queue.Count == 0)
            {
                return;
            }

            var batch = _queue.ToArray();

            _queue.Clear();
            _queueLength = 0;

            var generation = _generation;
            var translated = await TranslateAsync(batch, generation);

            // One post that can't be reached fails all of them.
            if (!translated && batch.Length > 1)
            {
                var single = new NewsTranslation[1];

                foreach (var translation in batch)
                {
                    if (_refused || generation != _generation)
                    {
                        break;
                    }

                    single[0] = translation;
                    translated = await TranslateAsync(single, generation);

                    if (!translated && generation == _generation)
                    {
                        translation.IsFailed = true;
                    }
                }
            }
            else if (!translated)
            {
                batch[0].IsFailed = true;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        // True as well when there is nothing more to do about these: the target changed meanwhile,
        // or the server takes no more.
        private async Task<bool> TranslateAsync(NewsTranslation[] batch, int generation)
        {
            var messageIds = new MessageFullId[batch.Length];

            for (int i = 0; i < batch.Length; i++)
            {
                messageIds[i] = new MessageFullId(batch[i].ChatId, batch[i].MessageId);
            }

            var response = await _clientService.SendAsync(new TranslateNewsfeedMessages(messageIds, _languageCode));
            if (generation != _generation)
            {
                return true;
            }

            if (response is Error error && IsRefusal(error))
            {
                _refused = true;
                return true;
            }
            else if (response is not FormattedTexts texts || texts.Texts.Count != batch.Length)
            {
                return false;
            }
            else
            {
                var results = await Task.Run(() => CreateTexts(texts.Texts));
                if (generation != _generation)
                {
                    return true;
                }

                for (int i = 0; i < batch.Length; i++)
                {
                    // Empty for a post with no text the server translates, or that is gone.
                    if (string.IsNullOrWhiteSpace(results[i].Text) || results[i].Text == batch[i].Source)
                    {
                        batch[i].IsFailed = true;
                    }
                    else
                    {
                        batch[i].Text = results[i];
                        batch[i].StyledText = TextStyleRun.GetText(results[i]);
                    }
                }

                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }
        }

        // The server keeps no links, mentions or hashtags.
        private static FormattedText[] CreateTexts(Vector<FormattedText> texts)
        {
            var results = new FormattedText[texts.Count];

            for (int i = 0; i < results.Length; i++)
            {
                results[i] = ClientEx.MergeEntities(texts[i], ClientEx.GetTextEntities(texts[i].Text));
            }

            return results;
        }

        private static bool IsRefusal(Error error)
        {
            return error.Code is 420 or 429
                || error.Message.Contains("FLOOD")
                || error.Message.Contains("QUOTA")
                || error.Message.Contains("PREMIUM");
        }

        #endregion
    }
}
