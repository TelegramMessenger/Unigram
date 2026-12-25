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
using System.Globalization;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public sealed partial class SupergroupDirectMessagesPage : LoomHostedPage
    {
        private readonly Button _done;

        public SupergroupDirectMessagesPage()
        {
            ShowHeader = false;
            Title = Strings.PostSuggestions;

            _done = new Button
            {
                Content = Strings.Done,
                Style = BootStrapper.Current.Resources["AccentButtonStyle"] as Style,
                Visibility = Visibility.Collapsed
            };

            _done.Click += OnDoneClick;

            // Not UseAction: the header's action stays where it is while the title collapses.
            UseStickyChrome(_done);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SupergroupDirectMessagesView>();

        internal void ShowDone(bool visible)
        {
            _done.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnDoneClick(object sender, RoutedEventArgs e)
        {
            (DataContext as ILoomHosted)?.OnAction();
        }
    }

    [LoomPage("SupergroupDirectMessagesPage.loom")]
    public sealed partial class SupergroupDirectMessagesView : LoomPageBase
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.PostSuggestionsInfo);

        private Chat? _chat;
        private SetChatDirectMessagesGroup? _cached;
        private bool _isEnabled = true;
        private int _stars;
        private bool _completed;
        private bool _saving;
        private NavigatingEventArgs? _leaving;
        private double _scrolled;
        private double _progress;

        public SupergroupDirectMessagesView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        private IReadOnlyList<LoomSpan> Info => _info;

        private double Rest => TitleRest;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame it moves, so the back button follows the same value as the title.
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

        private bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (Set(ref _isEnabled, value))
                {
                    ShowDone();
                }
            }
        }

        private double Price
        {
            get => _stars;
            set
            {
                var stars = (int)Math.Round(value);
                if (_stars != stars)
                {
                    _stars = stars;
                    RaisePrice();
                    ShowDone();
                }
            }
        }

        private string PriceText => Locale.Declension(Strings.R.StarsCount, _stars);

        private string PriceInfo => PriceInfoFor(_stars);

        // What the channel gets of a price, after the commission.
        private string PriceInfoFor(long stars)
        {
            var permille = ClientService.Options.PaidMessageEarningsPerMille;
            var cents = (long)(stars * (permille / 1000d) / 1000d * ClientService.Options.ThousandStarToUsdRate);
            var percent = permille % 10 == 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}%", permille / 10)
                : string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", permille / 10d);

            return string.Format(Strings.PostSuggestionsPriceInfo, percent, Converters.Formatter.FormatAmount(cents, "USD"));
        }

        // TDLib takes the same maximum here as for the fee of a private message.
        private long MaxStars => ClientService.Options.PaidMessageStarCountMax > 0 ? ClientService.Options.PaidMessageStarCountMax : 10000;

        private double PriceMax => MaxStars;

        private string MinPrice => 0.ToString("N0");

        private string MaxPrice => MaxStars.ToString("N0");

        private void RaisePrice()
        {
            RaisePropertyChanged(nameof(Price));
            RaisePropertyChanged(nameof(PriceText));
            RaisePropertyChanged(nameof(PriceInfo));
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is not long chatId || !ClientService.TryGetChat(chatId, out Chat chat))
            {
                return Task.CompletedTask;
            }

            _chat = chat;

            if (ClientService.TryGetSupergroupFull(chat, out SupergroupFullInfo fullInfo) && ClientService.TryGetChat(fullInfo.DirectMessagesChatId, out Chat directMessagesChat))
            {
                _cached = new SetChatDirectMessagesGroup(chat.Id, true, ClientService.PaidMessageStarCount(directMessagesChat));
            }
            else
            {
                _cached = new SetChatDirectMessagesGroup(chat.Id, false, ClientService.Options.DirectChannelMessageStarCountDefault);
            }

            _isEnabled = _cached.IsEnabled;
            _stars = (int)_cached.PaidMessageStarCount;

            RaisePropertyChanged(nameof(IsEnabled));
            RaisePrice();
            ShowDone();

            return Task.CompletedTask;
        }

        private bool HasChanged => _cached != null && !_cached.AreTheSame(GetSettings(_cached.ChatId));

        private void ShowDone()
        {
            (Host as SupergroupDirectMessagesPage)?.ShowDone(HasChanged);
        }

        // Asks to apply or discard unsaved changes, and cancels the navigation meanwhile.
        public override async void NavigatingFrom(NavigatingEventArgs args)
        {
            if (!_completed && HasChanged)
            {
                args.Cancel = true;

                var confirm = await ShowPopupAsync(Strings.MessageSuggestionsUnsavedChanges, Strings.UnsavedChanges, Strings.ChatThemeSaveDialogApply, Strings.ChatThemeSaveDialogDiscard);
                if (confirm == ModalPopupResult.Primary)
                {
                    Continue(args);
                }
                else if (confirm == ModalPopupResult.Secondary)
                {
                    _completed = true;
                    GoBack(args);
                }
            }
        }

        private async void EnterPrice()
        {
            var popup = new InputPopup(InputPopupType.Stars)
            {
                Title = Strings.PostSuggestions,
                Header = Strings.PriceForEachSuggestion,
                Footer = PriceInfoFor(_stars),
                Value = _stars,
                Minimum = 0,
                Maximum = MaxStars,
                PrimaryButtonText = Strings.OK,
                SecondaryButtonText = Strings.Cancel
            };

            popup.ValueChanged += OnPriceTyped;

            var confirm = await ShowPopupAsync(popup);

            popup.ValueChanged -= OnPriceTyped;

            if (confirm == ModalPopupResult.Primary)
            {
                Price = popup.Value;
            }
        }

        private void OnPriceTyped(object? sender, InputPopupValueChangedEventArgs args)
        {
            args.Footer = PriceInfoFor(args.Value);
        }

        protected override void OnAction()
        {
            Continue(null);
        }

        // While it saves, Done does nothing more, and leaving the page only changes where it goes once saved.
        private async void Continue(NavigatingEventArgs? args)
        {
            _leaving = args ?? _leaving;

            if (_saving)
            {
                return;
            }

            _saving = true;

            try
            {
                await SaveAsync();
            }
            finally
            {
                _saving = false;
                _leaving = null;
            }
        }

        private async Task SaveAsync()
        {
            if (_chat == null)
            {
                return;
            }

            if (HasChanged)
            {
                var response = await ClientService.SendAsync(GetSettings(_chat.Id));
                if (response is Error error)
                {
                    ShowToast(error);
                    return;
                }
            }

            _completed = true;
            GoBack(_leaving);
        }

        private SetChatDirectMessagesGroup GetSettings(long chatId)
        {
            return new SetChatDirectMessagesGroup(chatId, _isEnabled, _stars);
        }
    }
}
