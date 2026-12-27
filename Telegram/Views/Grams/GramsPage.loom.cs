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
using System.Text;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Grams.Popups;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Grams
{
    public sealed partial class GramsPage : LoomHostedPage
    {
        public GramsPage()
        {
            ShowHeader = false;
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.GramEarningsTitle;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<GramsView>();
    }

    [LoomPage("GramsPage.loom")]
    public sealed partial class GramsView : LoomPageBase, IHandle
    {
        // Where the title rests in the page: the height the figure takes above it.
        private const double TitleRest = 136;

        private const int PageSize = 20;

        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.GramEarningsText);

        // The pictures of transactions with nobody to name, by the number in their name.
        private readonly List<ProfilePictureSource> _pictures = new();

        // Where each tab was left, and NaN for one that hasn't been opened.
        private readonly double[] _positions = { 0, double.NaN, double.NaN };

        private TransactionTabs<TonTransaction> _transactions;

        // Latched, so the tabs stay while an empty one is shown or loaded again.
        private bool _hasTransactions;

        private bool _canWithdraw;
        private bool _started;
        private bool _loading;
        private bool _loadFailed;
        private bool _withdrawing;
        private int _loadedPages;

        // Raised by a reload and by another tab, so what was asked for before it is dropped.
        private int _version;

        private double _scrolled;
        private double _progress;

        public GramsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _transactions = CreateTransactions();
        }

        private IReadOnlyList<LoomSpan> Info => _info;

        private string Balance => Converters.Formatter.GramSummary(Math.Abs(ClientService.OwnedGramCount)).Integer;

        private string BalanceFraction => Converters.Formatter.GramSummary(Math.Abs(ClientService.OwnedGramCount)).Fraction;

        private bool CanWithdraw => _canWithdraw;

        private bool HasTransactions => _hasTransactions;

        private DiffObservableCollection<TonTransaction> Transactions => _transactions.Items;

        private bool HasMore => _transactions.Items.HasMoreItems;

        private bool Loading => _loading;

        // A page may add no row, so the rows can't tell the engine that it has loaded.
        private int LoadedPages => _loadedPages;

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

        // Set by the page when a tab is pressed.
        private int SelectedIndex
        {
            get => _transactions.SelectedIndex;
            set
            {
                var index = _transactions.SelectedIndex;
                if (index == value || value < 0 || value >= _positions.Length)
                {
                    return;
                }

                _positions[index] = _scrolled;
                _transactions.SelectedIndex = value;

                // The tab left may still be loading: it keeps what comes, and this one asks for its own.
                _version++;
                Loaded(_version);

                // A tab opened for the first time stays where the one before it was, as far as its rows go.
                if (double.IsNaN(_positions[value]))
                {
                    _positions[value] = 0;
                    LoadTransactions();
                }
                else
                {
                    Presenter?.ScrollTo(_positions[value]);
                }
            }
        }

        #region Rows

        private void Write(TonTransaction transaction, ref TransactionRow row)
        {
            var info = TransactionInfo.FromTonTransaction(ClientService, transaction);

            // TDLib signs the amount rather than naming a direction: negative is outgoing.
            var sent = transaction.GramAmount < 0;
            var amount = Converters.Formatter.GramSummary(Math.Abs(transaction.GramAmount), true);

            row.Id = GetKey(transaction);
            row.Picture = GetPicture(transaction, info.Photo);
            row.Name = info.Title;
            row.Subtitle = info.Subtitle ?? string.Empty;
            row.Date = GetDate(transaction);
            row.Amount = (sent ? "-" : "+") + amount.Integer;
            row.Fraction = amount.Fraction;
            row.Incoming = !sent;
        }

        // A refund has the id of the transaction it gives back.
        private static string GetKey(TonTransaction transaction)
        {
            return transaction.IsRefund ? transaction.Id + ":refund" : transaction.Id;
        }

        private static string GetDate(TonTransaction transaction)
        {
            var date = Converters.Formatter.DateAt(transaction.Date);

            if (transaction.IsRefund)
            {
                return string.Format("{0} \u2014 {1}", date, Strings.StarsRefunded);
            }
            else if (transaction.Type is TonTransactionTypeFragmentWithdrawal { WithdrawalState: RevenueWithdrawalStateFailed })
            {
                return string.Format("{0} \u2014 {1}", date, Strings.StarsFailed);
            }
            else if (transaction.Type is TonTransactionTypeFragmentWithdrawal { WithdrawalState: RevenueWithdrawalStatePending })
            {
                return string.Format("{0} \u2014 {1}", date, Strings.StarsPending);
            }

            return date;
        }

        private string GetPicture(TonTransaction transaction, ProfilePictureSource photo)
        {
            switch (transaction.Type)
            {
                case TonTransactionTypeSuggestedPostPayment payment when ClientService.TryGetChat(payment.ChatId, out Chat _):
                    return "chat:" + payment.ChatId;
                case TonTransactionTypeUpgradedGiftPurchase purchase when ClientService.TryGetUser(purchase.UserId, out User _):
                    return "user:" + purchase.UserId;
                case TonTransactionTypeUpgradedGiftSale sale when ClientService.TryGetUser(sale.UserId, out User _):
                    return "user:" + sale.UserId;
            }

            var index = _pictures.IndexOf(photo);
            if (index < 0)
            {
                index = _pictures.Count;
                _pictures.Add(photo);
            }

            return "given:" + index;
        }

        protected override ProfilePictureSource? GetGivenPicture(long key)
        {
            return key >= 0 && key < _pictures.Count ? _pictures[(int)key] : null;
        }

        #endregion

        protected override void OnOpened()
        {
            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override bool StaysLoaded => true;

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            RaiseBalance();

            // The app may resume on this same page, which keeps its rows.
            var reload = _started;
            _started = true;

            return reload
                ? Task.WhenAll(LoadStatisticsAsync(), ReloadAsync())
                : LoadStatisticsAsync();
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateOwnedGramCount>(this, Handle)
                .Subscribe<UpdateGramRevenueStatus>(Handle);
        }

        private void Handle(UpdateOwnedGramCount update)
        {
            BeginOnUIThread(RaiseBalance);
        }

        private void Handle(UpdateGramRevenueStatus update)
        {
            BeginOnUIThread(() => UpdateStatus(update.Status));
        }

        private void RaiseBalance()
        {
            if (IsOpen)
            {
                RaisePropertyChanged(nameof(Balance));
                RaisePropertyChanged(nameof(BalanceFraction));
            }
        }

        private async Task LoadStatisticsAsync()
        {
            var response = await ClientService.SendAsync(new GetGramRevenueStatistics(false));
            if (response is GramRevenueStatistics statistics)
            {
                UpdateStatus(statistics.Status);
            }
        }

        private void UpdateStatus(GramRevenueStatus status)
        {
            _canWithdraw = status.WithdrawalEnabled && status.AvailableAmount > 0;

            if (IsOpen)
            {
                RaisePropertyChanged(nameof(CanWithdraw));
            }
        }

        #region Loading

        private TransactionTabs<TonTransaction> CreateTransactions()
        {
            return new TransactionTabs<TonTransaction>(LoadPageAsync, GetId, IsIncoming, OnTransactionsChanged);
        }

        private static string GetId(TonTransaction transaction)
        {
            return transaction.Id;
        }

        private static bool IsIncoming(TonTransaction transaction)
        {
            return transaction.GramAmount >= 0;
        }

        private void OnTransactionsChanged()
        {
            _hasTransactions = true;

            if (IsOpen)
            {
                RaisePropertyChanged(nameof(HasTransactions));
            }
        }

        private async Task<TransactionPage<TonTransaction>> LoadPageAsync(TransactionDirection direction, string offset, int limit)
        {
            var response = await ClientService.GetTonTransactionsAsync(direction, offset, limit);
            if (response is TonTransactions transactions)
            {
                return new TransactionPage<TonTransaction>(transactions.Transactions, transactions.NextOffset);
            }

            _loadFailed = true;
            return default;
        }

        private async void LoadTransactions()
        {
            if (_loading || !HasMore)
            {
                return;
            }

            var version = _version;
            SetLoading(true);

            await _transactions.Items.LoadMoreItemsAsync(PageSize);
            Loaded(version);
        }

        // The tab shown again, down to the row it had reached, with its rows in place meanwhile. The others load when
        // they are opened.
        private async Task ReloadAsync()
        {
            var count = _transactions.Items.Count;
            var version = ++_version;
            _loadFailed = false;
            SetLoading(true);

            var transactions = CreateTransactions();
            transactions.SelectedIndex = _transactions.SelectedIndex;

            do
            {
                await transactions.Items.LoadMoreItemsAsync(PageSize);
            }
            while (IsOpen && version == _version && transactions.Items.Count < count && transactions.Items.HasMoreItems);

            if (version != _version || !IsOpen)
            {
                return;
            }

            // After an error the new list ends there, short of rows that were shown, and asks for no more.
            if (!_loadFailed)
            {
                _transactions = transactions;
                RaisePropertyChanged(nameof(Transactions));

                for (int i = 0; i < _positions.Length; i++)
                {
                    if (i != transactions.SelectedIndex)
                    {
                        _positions[i] = double.NaN;
                    }
                }
            }

            Loaded(version);
        }

        private void SetLoading(bool value)
        {
            _loading = value;
            Update(nameof(Loading));
        }

        private void Loaded(int version)
        {
            // Coming back to the page loads it again, so nothing is lost for one that was left.
            if (version != _version || !IsOpen)
            {
                return;
            }

            _loadedPages++;
            Update(nameof(LoadedPages));
            Update(nameof(HasMore));
            SetLoading(false);
        }

        #endregion

        private void OpenTransaction(string id)
        {
            foreach (var transaction in _transactions.Items)
            {
                if (GetKey(transaction) == id)
                {
                    ShowPopup(new TonReceiptPopup(ClientService, transaction));
                    break;
                }
            }
        }

        private async void Withdraw()
        {
            // The password is asked for only after an answer, and a second click before it would ask twice.
            if (_withdrawing)
            {
                return;
            }

            _withdrawing = true;

            try
            {
                await WithdrawAsync();
            }
            finally
            {
                _withdrawing = false;
            }
        }

        private async Task WithdrawAsync()
        {
            var state = await ClientService.SendAsync(new GetPasswordState());
            if (state is not PasswordState passwordState || !IsOpen)
            {
                return;
            }
            else if (!passwordState.HasPassword)
            {
                ShowSecurityCheck(true);
                return;
            }

            var placeholder = string.IsNullOrEmpty(passwordState.PasswordHint)
                ? Strings.LoginPassword
                : passwordState.PasswordHint;

            var result = await ShowInputAsync(InputPopupType.Password, Strings.PleaseEnterCurrentPasswordWithdraw, Strings.TwoStepVerification, placeholder, Strings.OK, Strings.Cancel);
            if (result.Result != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new GetGramWithdrawalUrl(result.Text));
            if (response is HttpUrl httpUrl)
            {
                MessageHelper.OpenUrl(null, null, httpUrl.Url);
            }
            else if (response is Error error)
            {
                if (error.Message.Equals("PASSWORD_MISSING") || error.Message.StartsWith("PASSWORD_TOO_FRESH_") || error.Message.StartsWith("SESSION_TOO_FRESH_"))
                {
                    ShowSecurityCheck(error.Message.Equals("PASSWORD_MISSING"));
                }
                else
                {
                    ShowToast(error);
                }
            }
        }

        private async void ShowSecurityCheck(bool passwordMissing)
        {
            var builder = new StringBuilder();
            builder.AppendLine(Strings.WithdrawChannelAlertText);
            builder.AppendLine($"\u2022 {Strings.EditAdminTransferAlertText1}");
            builder.AppendLine($"\u2022 {Strings.EditAdminTransferAlertText2}");

            if (passwordMissing)
            {
                var confirm = await ShowPopupAsync(builder.ToString(), Strings.EditAdminTransferAlertTitle, Strings.EditAdminTransferSetPassword, Strings.Cancel);
                if (confirm == ModalPopupResult.Primary)
                {
                    NavigationService.NavigateToPasswordSetup();
                }
            }
            else
            {
                builder.AppendLine();
                builder.AppendLine(Strings.EditAdminTransferAlertText3);

                await ShowPopupAsync(builder.ToString(), Strings.EditAdminTransferAlertTitle, Strings.OK);
            }
        }
    }
}
