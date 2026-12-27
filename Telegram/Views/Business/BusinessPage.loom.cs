//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Business.Popups;
using Telegram.Views.Premium.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Business
{
    public sealed partial class BusinessPage : LoomHostedPage
    {
        public BusinessPage()
        {
            ShowHeader = false;
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.TelegramBusiness;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<BusinessView>();
    }

    [LoomPage("BusinessPage.loom")]
    public sealed partial class BusinessView : LoomPageBase, IHandle
    {
        private const int Monthly = 1;
        private const int Annual = 12;

        // Where the title rests in the page: the coin's 156 less the 20 the title moves up under it.
        private const double TitleRest = 136;

        private readonly IReadOnlyList<LoomSpan> _adsInfo = LoomMarkdown.Spans(Strings.ShowAdsInfo, "ads");
        private readonly List<BusinessFeature> _shown = new();
        private List<BusinessFeature>? _available;
        private IReadOnlyList<Feature> _features = Array.Empty<Feature>();

        // Never null, since the popup looks a feature up in it and may open before the answer.
        private Dictionary<Type, Animation> _animations = new();

        private PremiumPaymentOption? _monthly;
        private PremiumPaymentOption? _annual;
        private bool _isMonthlySelected;
        private bool _hasSponsoredMessagesEnabled;
        private int _savingAds;
        private double _scrolled;
        private double _progress;

        public BusinessView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override bool StaysLoaded => true;

        protected override void OnOpened()
        {
            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            RaisePremium();
            ReadAds();

            if (_available == null)
            {
                var response = await ClientService.SendAsync(new GetBusinessFeatures(null));
                if (response is BusinessFeatures features)
                {
                    ReadFeatures(features.Features);
                }
            }

            await ReadPlansAsync();
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdatePremiumState>(this, Handle)
                .Subscribe<UpdateUserFullInfo>(Handle);
        }

        // From TDLib's thread.
        private void Handle(UpdatePremiumState update)
        {
            BeginOnUIThread(ReadPremium);
        }

        // From TDLib's thread.
        private void Handle(UpdateUserFullInfo update)
        {
            if (update.UserId == ClientService.Options.MyId)
            {
                BeginOnUIThread(() => ShowAds(update.UserFullInfo));
            }
        }

        private async void ReadPremium()
        {
            RaisePremium();
            await ReadPlansAsync();
        }

        private void RaisePremium()
        {
            RaisePropertyChanged(nameof(Info));
            RaisePropertyChanged(nameof(IsPremium));
            RaisePropertyChanged(nameof(CanPurchase));
        }

        private IReadOnlyList<LoomSpan> Info => LoomMarkdown.Spans(IsPremium
            ? Strings.TelegramBusinessSubscribedSubtitleTemp
            : Strings.TelegramBusinessSubtitleTemp);

        #region Title

        private double Rest => TitleRest;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame the list moves, so the back button follows the same value as the title.
        private double Scrolled
        {
            get => _scrolled;
            set
            {
                _scrolled = value;

                var progress = Math.Clamp((value - TitleRest) / StickyHeader.CollapseRange, 0, 1);
                if (progress != _progress)
                {
                    _progress = progress;
                    Host?.Collapse(progress);
                }
            }
        }

        #endregion

        #region Plans

        private sealed record Plan(int Id, string Title, string Discount, string Full, string Total, string Price, bool Selected);

        private PremiumPaymentOption? SelectedOption => _isMonthlySelected
            ? _monthly ?? _annual
            : _annual ?? _monthly;

        private bool CanPurchase => !IsPremium && IsPremiumAvailable && SelectedOption != null;

        private IReadOnlyList<Plan> Plans
        {
            get
            {
                var plans = new List<Plan>(2);

                if (_annual != null)
                {
                    plans.Add(PlanOf(_annual));
                }

                if (_monthly != null)
                {
                    plans.Add(PlanOf(_monthly));
                }

                return plans;
            }
        }

        private string PurchaseText
        {
            get
            {
                var option = SelectedOption;
                if (option == null)
                {
                    return string.Empty;
                }

                return string.Format(Strings.SubscribeToPremium, Locale.FormatCurrency(option.Amount / option.MonthCount, option.Currency));
            }
        }

        private async Task ReadPlansAsync()
        {
            var response = await ClientService.SendAsync(new GetPremiumState());
            if (response is not PremiumState state)
            {
                return;
            }

            _monthly = OptionOf(state, Monthly);
            _annual = OptionOf(state, Annual);

            _animations = state.BusinessAnimations
                .DistinctBy(x => x.Feature.GetType())
                .ToDictionary(x => x.Feature.GetType(), y => y.Animation);

            RaisePlans();
        }

        private void RaisePlans()
        {
            RaisePropertyChanged(nameof(Plans));
            RaisePropertyChanged(nameof(PurchaseText));
            RaisePropertyChanged(nameof(CanPurchase));
        }

        // An option without a link can't be paid for here.
        private static PremiumPaymentOption? OptionOf(PremiumState state, int months)
        {
            foreach (var option in state.PaymentOptions)
            {
                if (option.PaymentOption.MonthCount == months && option.PaymentOption.PaymentLink != null)
                {
                    return option.PaymentOption;
                }
            }

            return null;
        }

        private Plan PlanOf(PremiumPaymentOption option)
        {
            var discount = string.Empty;
            var full = string.Empty;
            var total = string.Empty;

            if (option.DiscountPercentage > 0)
            {
                discount = string.Format(Strings.GiftPremiumOptionDiscount, option.DiscountPercentage);
                total = string.Format(Strings.PricePerYear, Converters.Formatter.FormatAmount(option.Amount, option.Currency));

                if (_monthly != null)
                {
                    full = string.Format(Strings.PricePerYear, Converters.Formatter.FormatAmount(_monthly.Amount * 12, _monthly.Currency));
                    total = Icons.Spacing + total;
                }
            }

            return new Plan(
                option.MonthCount,
                option.MonthCount == Annual ? Strings.PremiumTierAnnual : Strings.PremiumTierMonthly,
                discount,
                full,
                total,
                string.Format(Strings.PricePerMonthMe, Converters.Formatter.FormatAmount(option.Amount / option.MonthCount, option.Currency)),
                option == SelectedOption);
        }

        private void Choose(int months)
        {
            _isMonthlySelected = months == Monthly;
            RaisePlans();
        }

        private void Purchase()
        {
            if (CanPurchase && SelectedOption is PremiumPaymentOption option)
            {
                Purchase(option);
            }
        }

        private void Purchase(PremiumPaymentOption option)
        {
            ClientService.Send(new ClickPremiumSubscriptionButton());
            MessageHelper.OpenTelegramUrl(ClientService, NavigationService, option.PaymentLink);
        }

        #endregion

        #region Features

        private sealed record Feature(int Id, string Icon, string Tint, string Title, string Description);

        private IReadOnlyList<Feature> Features => _features;

        private void ReadFeatures(IReadOnlyList<BusinessFeature> features)
        {
            _available = features.ToList();
            _shown.Clear();

            foreach (var feature in features)
            {
                if (IsShown(feature))
                {
                    _shown.Add(feature);
                }
            }

            var rows = new Feature[_shown.Count];

            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = FeatureOf(i, _shown[i]);
            }

            _features = rows;
            RaisePropertyChanged(nameof(Features));
        }

        // The others have no page of their own, and are only told about in the popup.
        private static bool IsShown(BusinessFeature feature)
        {
            return feature is BusinessFeatureGreetingMessage
                or BusinessFeatureAwayMessage
                or BusinessFeatureQuickReplies
                or BusinessFeatureOpeningHours
                or BusinessFeatureLocation
                or BusinessFeatureBots
                or BusinessFeatureStartPage
                or BusinessFeatureAccountLinks;
        }

        private Feature FeatureOf(int index, BusinessFeature feature)
        {
            var (icon, title, description) = feature switch
            {
                BusinessFeatureGreetingMessage => (nameof(Icons.HandWaveFilled), Strings.PremiumBusinessGreetingMessages, Strings.PremiumBusinessGreetingMessagesDescription),
                BusinessFeatureAwayMessage => (nameof(Icons.ChatSnoozeFilled), Strings.PremiumBusinessAwayMessages, Strings.PremiumBusinessAwayMessagesDescription),
                BusinessFeatureQuickReplies => (nameof(Icons.ArrowReplyFilled), Strings.PremiumBusinessQuickReplies, Strings.PremiumBusinessQuickRepliesDescription),
                BusinessFeatureOpeningHours => (nameof(Icons.ClockFilled), Strings.PremiumBusinessOpeningHours, Strings.PremiumBusinessOpeningHoursDescription),
                BusinessFeatureLocation => (nameof(Icons.LocationFilled), Strings.PremiumBusinessLocation, Strings.PremiumBusinessLocationDescription),
                BusinessFeatureBots => (nameof(Icons.BotFilled), Strings.PremiumBusinessChatbots2, Strings.PremiumBusinessChatbotsDescription),
                BusinessFeatureStartPage => (nameof(Icons.ChatInfoFilled), Strings.PremiumBusinessIntro, Strings.PremiumBusinessIntroDescription),
                _ => (nameof(Icons.ChatLinkFilled), Strings.PremiumBusinessChatLinks, Strings.PremiumBusinessChatLinksDescription)
            };

            var color = ColorsHelper.CalculateColor(PromoPopup.Gradient, _shown.Count > 1 ? (float)index / (_shown.Count - 1) : 0);
            var tint = string.Format("#{0:x2}{1:x2}{2:x2}", color.R, color.G, color.B);

            return new Feature(index, icon, tint, title, description);
        }

        private async void Open(int index)
        {
            if (_available == null || index < 0 || index >= _shown.Count)
            {
                return;
            }

            var feature = _shown[index];

            if (!IsPremium)
            {
                var option = CanPurchase ? SelectedOption : null;

                var confirm = await ShowPopupAsync(new BusinessFeaturesPopup(ClientService, option, _available, _animations, feature));
                if (confirm == ModalPopupResult.Primary && option != null && !IsPremium)
                {
                    Purchase(option);
                }

                return;
            }

            switch (feature)
            {
                case BusinessFeatureGreetingMessage:
                    NavigationService.Navigate(typeof(BusinessGreetPage));
                    break;
                case BusinessFeatureAwayMessage:
                    NavigationService.Navigate(typeof(BusinessAwayPage));
                    break;
                case BusinessFeatureQuickReplies:
                    NavigationService.Navigate(typeof(BusinessRepliesPage));
                    break;
                case BusinessFeatureOpeningHours:
                    NavigationService.Navigate(typeof(BusinessHoursPage));
                    break;
                case BusinessFeatureLocation:
                    NavigationService.Navigate(typeof(BusinessLocationPage));
                    break;
                case BusinessFeatureBots:
                    NavigationService.Navigate(typeof(BusinessBotsPage));
                    break;
                case BusinessFeatureStartPage:
                    NavigationService.Navigate(typeof(BusinessIntroPage));
                    break;
                case BusinessFeatureAccountLinks:
                    NavigationService.Navigate(typeof(BusinessChatLinksPage));
                    break;
            }
        }

        #endregion

        #region Ads

        private IReadOnlyList<LoomSpan> AdsInfo => _adsInfo;

        private bool HasSponsoredMessagesEnabled
        {
            get => _hasSponsoredMessagesEnabled;
            set
            {
                if (_hasSponsoredMessagesEnabled != value)
                {
                    _hasSponsoredMessagesEnabled = value;
                    SaveAds(value);
                }
            }
        }

        private async void SaveAds(bool value)
        {
            _savingAds++;
            var response = await ClientService.SendAsync(new ToggleHasSponsoredMessagesEnabled(value));
            _savingAds--;

            if (response is Error && ClientService.TryGetUserFull(ClientService.Options.MyId, out UserFullInfo cached))
            {
                ShowAds(cached);
            }
        }

        private async void ReadAds()
        {
            if (ClientService.TryGetUserFull(ClientService.Options.MyId, out UserFullInfo cached))
            {
                ShowAds(cached);
            }

            var before = _hasSponsoredMessagesEnabled;

            // TDLib answers from its cache even when that is old, and the server's value then comes as an update.
            var response = await ClientService.SendAsync(new GetUserFullInfo(ClientService.Options.MyId));

            // Not over what was chosen here while it was being asked.
            if (response is UserFullInfo fullInfo && before == _hasSponsoredMessagesEnabled)
            {
                ShowAds(fullInfo);
            }
        }

        private void ShowAds(UserFullInfo fullInfo)
        {
            // TDLib still has the old value until the server answers.
            if (_savingAds == 0)
            {
                Set(ref _hasSponsoredMessagesEnabled, fullInfo.HasSponsoredMessagesEnabled, nameof(HasSponsoredMessagesEnabled));
            }
        }

        private void OpenAdPlatform()
        {
            MessageHelper.OpenUrl(ClientService, NavigationService, Strings.PromoteUrl);
        }

        #endregion
    }
}
