//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.Views.Host;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.Globalization;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsLanguagePage : LoomHostedPage
    {
        public SettingsLanguagePage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.Language;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsLanguageView>();
    }

    [LoomPage("SettingsLanguagePage.loom")]
    public sealed partial class SettingsLanguageView : LoomPageBase, IDiffHandler<LanguagePackInfo>
    {
        private readonly ILocaleService _localeService;
        private readonly List<LanguagePackInfo> _officialLanguages = new();
        private readonly List<LanguagePackInfo> _languages = new();
        private readonly DiffObservableCollection<LanguagePackInfo> _items;

        private LanguagePackInfo _selectedItem;
        private string _query = string.Empty;
        private bool _loadingLanguages = true;

        public SettingsLanguageView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, ILocaleService localeService)
            : base(clientService, settingsService, aggregator)
        {
            _localeService = localeService;
            _items = new DiffObservableCollection<LanguagePackInfo>(this);
        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            var response = await ClientService.SendAsync(new GetLocalizationTargetInfo(false));
            if (response is LocalizationTargetInfo pack)
            {
                var customs = pack.LanguagePacks.Where(x => x.IsInstalled).OrderBy(x => x.IsBeta).ThenBy(k => k.Name).ToList();
                var results = pack.LanguagePacks.Where(x => !x.IsInstalled).OrderBy(k => k.IsBeta).ThenBy(x => x.Name).ToList();

                results.InsertRange(0, customs);

                var english = results.FirstOrDefault(x => x.Id == "en");
                if (english != null)
                {
                    results.Remove(english);
                    results.Insert(0, english);
                }

                var suggested = results.FirstOrDefault(x => x.Id == ClientService.Options.SuggestedLanguagePackId);
                if (suggested != null && suggested != english)
                {
                    results.Remove(suggested);
                    results.Insert(0, suggested);
                }

                var current = results.FirstOrDefault(x => x.Id == ClientService.Options.LanguagePackId);
                if (current != null && current != suggested && current != english)
                {
                    results.Remove(current);
                    results.Insert(0, current);
                }

                _officialLanguages.AddRange(pack.LanguagePacks);
                _languages.AddRange(results);

                _selectedItem = pack.LanguagePacks.FirstOrDefault(x => x.Id == AppSettings.LanguagePackId);
                _items.AddRange(string.IsNullOrWhiteSpace(_query) ? results : results.Where(FilterByQuery));

                RaisePropertyChanged(nameof(SelectedId));
                RaisePropertyChanged(nameof(DoNotTranslate));
            }

            _loadingLanguages = false;
            RaisePropertyChanged(nameof(LoadingLanguages));
        }

        #region States

        private DiffObservableCollection<LanguagePackInfo> Languages => _items;

        private string SelectedId => _selectedItem?.Id ?? string.Empty;

        private bool LoadingLanguages => _loadingLanguages;

        private string Query
        {
            get => _query;
            set => SetQuery(value);
        }

        private void SetQuery(string value)
        {
            if (Set(ref _query, value ?? string.Empty, nameof(Query)))
            {
                if (string.IsNullOrWhiteSpace(_query))
                {
                    _items.ReplaceDiff(_languages);
                }
                else
                {
                    _items.ReplaceDiff(_languages.Where(FilterByQuery));
                }
            }
        }

        private bool FilterByQuery(LanguagePackInfo language)
        {
            if (ClientEx.SearchByPrefix(language.Name, _query))
            {
                return true;
            }

            return ClientEx.SearchByPrefix(language.NativeName, _query);
        }

        private string DoNotTranslate
        {
            get
            {
                var exclude = Settings.Translate.DoNot;
                if (exclude.Count == 1)
                {
                    var first = exclude.First();

                    var item = _officialLanguages.FirstOrDefault(x => x.Id == first);
                    if (item != null)
                    {
                        return item.Name;
                    }

                    return first;
                }
                else if (exclude.Count > 0)
                {
                    return Locale.Declension(Strings.R.Languages, exclude.Count);
                }

                return string.Empty;
            }
        }

        private bool TranslateMessages
        {
            get => Settings.Translate.Messages;
            set
            {
                Settings.Translate.Messages = value;
                RaisePropertyChanged(nameof(TranslateMessages));
            }
        }

        private bool TranslateChats => Settings.Translate.Chats && ClientService.IsPremium;

        #endregion

        #region Events

        private void ChangeTranslateChat()
        {
            if (ClientService.IsPremium)
            {
                Settings.Translate.Chats = !Settings.Translate.Chats;
                RaisePropertyChanged(nameof(TranslateChats));
            }
            else
            {
                ToastPopup.ShowFeaturePromo(NavigationService, new PremiumFeatureRealTimeChatTranslation());
            }
        }

        private async void ChangeDoNotTranslate()
        {
            var exclude = Settings.Translate.DoNot;
            var popup = new DoNotTranslatePopup(_officialLanguages, exclude);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary && popup.SelectedItems != null)
            {
                Settings.Translate.DoNot = popup.SelectedItems;
                RaisePropertyChanged(nameof(DoNotTranslate));
            }
        }

        private void Change(string id)
        {
            var info = LanguageOf(id);
            if (info != null && info != _selectedItem)
            {
                SetLanguage(info);
            }
        }

        private async void SetLanguage(LanguagePackInfo info)
        {
            _selectedItem = info;
            RaisePropertyChanged(nameof(SelectedId));

            IsLoading = true;

            var response = await _localeService.SetLanguageAsync(info, true);
            if (response is Ok)
            {
                WindowContext.ForEach(window =>
                {
                    if (window.Content is FrameworkElement frameworkElement)
                    {
                        frameworkElement.FlowDirection = LocaleService.Current.FlowDirection;
                    }

                    if (window.Content is RootWindow root)
                    {
                        root.UpdateComponent();
                    }
                });
            }

            IsLoading = false;
        }

        // The page can't say what type its pointer's position is. Only a pack added from a link can be deleted.
        private void Menu(string id, LoomValue x, LoomValue y)
        {
            var info = LanguageOf(id);
            if (info == null || !info.IsInstalled)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Delete, info, Strings.Delete, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter.Element, new Point((float)x.ToDouble(), (float)y.ToDouble()));
        }

        private async void Delete(LanguagePackInfo info)
        {
            var confirm = await ShowPopupAsync(Strings.DeleteLocalization, Strings.AppName, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            ClientService.Send(new DeleteLanguagePack(info.Id));
            _languages.Remove(info);
            _items.Remove(info);

            if (info.Id != AppSettings.LanguagePackId)
            {
                return;
            }

            var fallback = _languages.FirstOrDefault(x => x.Id == ApplicationLanguages.Languages[0]);
            if (fallback != null)
            {
                SetLanguage(fallback);
            }
        }

        #endregion

        private LanguagePackInfo LanguageOf(string id)
        {
            foreach (var language in _languages)
            {
                if (language.Id == id)
                {
                    return language;
                }
            }

            return null;
        }

        public bool CompareItems(LanguagePackInfo oldItem, LanguagePackInfo newItem)
        {
            return oldItem.Id == newItem.Id;
        }

        public void UpdateItem(LanguagePackInfo oldItem, LanguagePackInfo newItem)
        {
        }
    }
}
