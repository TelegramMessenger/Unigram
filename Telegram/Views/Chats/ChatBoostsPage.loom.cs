//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.UI;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Chats
{
    public sealed partial class ChatBoostsPage : LoomHostedPage
    {
        public ChatBoostsPage()
        {
            ShowHeader = false;
            Transition = PageTransition.Entrance;
            Title = Strings.Boosts;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<ChatBoostsView>();
    }

    [LoomPage("ChatBoostsPage.loom")]
    public sealed partial class ChatBoostsView : LoomPageBase, ILoomRows
    {
        private const long UnclaimedPicture = 1;
        private const long UndistributedPicture = 2;

        // The ends of PremiumLinearGradientBrush: the bubble's arrow takes the color between them at its place.
        private static readonly Color _gradientStart = Color.FromArgb(0xff, 0x6b, 0x93, 0xff);
        private static readonly Color _gradientEnd = Color.FromArgb(0xff, 0xe4, 0x6a, 0xce);

        private readonly RangeObservableCollection<ChatBoost> _boosters = new();
        private LoomPeers? _peers;

        private long _chatId;

        private int _level;
        private int _boostCount;
        private int _currentLevelBoostCount;
        private int _nextLevelBoostCount;
        private int _premiumMemberCount;
        private double _premiumMemberPercentage;
        private string _link = string.Empty;

        private string _nextOffset = string.Empty;
        private int _loadedBoosts;
        private int _remainingBoosts;
        private bool _loaded;
        private bool _answered;
        private bool _loading;

        private double _scrolled;
        private double _collapsed;

        public ChatBoostsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        // Without a next level the bar is full.
        private double Progress => _nextLevelBoostCount > _currentLevelBoostCount
            ? Math.Clamp((_boostCount - _currentLevelBoostCount) / (double)(_nextLevelBoostCount - _currentLevelBoostCount), 0, 1)
            : _level > 0 ? 1 : 0;

        private string Boosts => Telegram.Converters.Formatter.ShortRating(_boostCount, false);

        // At the highest level the full bar ends at the level reached, since there is no next one.
        private bool IsHighestLevel => _level > 0 && _nextLevelBoostCount <= _boostCount;

        private string MinimumLevel => string.Format(Strings.BoostsLevel, IsHighestLevel ? _level - 1 : _level);

        private string MaximumLevel => string.Format(Strings.BoostsLevel, IsHighestLevel ? _level : _level + 1);

        private string ArrowColor
        {
            get
            {
                var color = ColorsHelper.Mix(_gradientStart, _gradientEnd, Progress);
                return string.Format("#{0:x2}{1:x2}{2:x2}", color.R, color.G, color.B);
            }
        }

        private int Level => _level;

        private string PremiumMembers => $"~{_premiumMemberCount}";

        private string PremiumShare => (_premiumMemberPercentage / 100).ToString("P1");

        private int BoostCount => _boostCount;

        private int BoostsToLevel => _nextLevelBoostCount - _boostCount;

        private RangeObservableCollection<ChatBoost> Boosters => _boosters;

        // A refused request counts too: only administrators get the list.
        private bool IsEmpty => _answered && _boosters.Count == 0;

        private bool IsChannel => !ClientService.TryGetSupergroup(ClientService.GetChat(_chatId), out Supergroup supergroup) || supergroup.IsChannel;

        private string Remaining => _remainingBoosts > 0
            ? Locale.Declension(Strings.R.BoostingShowMoreBoosts, _remainingBoosts)
            : string.Empty;

        private string Link => _link;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame it moves, so the back button follows the same value as the title.
        private double Scrolled
        {
            get => _scrolled;
            set
            {
                _scrolled = value;

                var collapsed = Math.Clamp(value / StickyHeader.CollapseRange, 0, 1);
                if (collapsed != _collapsed)
                {
                    _collapsed = collapsed;
                    Host?.Collapse(collapsed);
                }
            }
        }

        #region Rows

        private void Write(ChatBoost boost, ref BoosterRow row)
        {
            var peer = LoomPeer.Of(ClientService, boost);

            row.Id = boost.Id;
            row.Title = peer.Name;
            row.Subtitle = string.Format(Strings.BoostExpireOn, Telegram.Converters.Formatter.Date(boost.ExpirationDate, Strings.formatterBoostExpired));
            row.User = peer.UserId;
            row.Picture = 0;
            row.Count = boost.Count > 1 ? boost.Count.ToString() : string.Empty;

            if (boost.Source is ChatBoostSourceGiveaway giveaway)
            {
                if (giveaway.IsUnclaimed)
                {
                    row.Title = Strings.BoostingUnclaimed;
                    row.User = 0;
                    row.Picture = UnclaimedPicture;
                }
                else if (giveaway.UserId == 0)
                {
                    row.Title = Strings.BoostingToBeDistributed;
                    row.Picture = UndistributedPicture;
                }
            }
        }

        protected override ProfilePictureSource? GetGivenPicture(long key) => key switch
        {
            UnclaimedPicture => ProfilePictureSourceText.GetGlyph(Icons.PersonDeleteFilled),
            UndistributedPicture => ProfilePictureSourceText.GetGlyph(Icons.PersonQuestionMarkFilled),
            _ => null
        };

        bool ILoomRows.Held(int from, out int first, out int count) => BoostersHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => BoostersRowChanged(index);

        #endregion

        protected override bool StaysLoaded => true;

        // Made on every open, since closing disposes it.
        protected override void OnOpened()
        {
            _peers = new LoomPeers(ClientService, Aggregator, _boosters, this);

            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _collapsed = 0;

            LoadFirstBoosters();
        }

        protected override void OnClosing()
        {
            _peers?.Dispose();
            _peers = null;
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is not long chatId)
            {
                return;
            }

            // The app resuming comes here again for the same chat, and only its numbers are asked for again.
            if (_chatId != chatId)
            {
                _chatId = chatId;
                Reset();
            }

            LoadFirstBoosters();

            var response = await ClientService.SendAsync(new GetChatBoostStatus(chatId));
            if (response is ChatBoostStatus status && _chatId == chatId)
            {
                _level = status.Level;
                _currentLevelBoostCount = status.CurrentLevelBoostCount;
                _nextLevelBoostCount = Math.Max(status.BoostCount, status.NextLevelBoostCount);
                _boostCount = status.BoostCount;
                _premiumMemberCount = status.PremiumMemberCount;
                _premiumMemberPercentage = status.PremiumMemberPercentage;
                _link = status.BoostUrl.Replace("https://", string.Empty);

                // Opening reads everything, and a page that isn't shown has nothing to update.
                if (!IsOpen)
                {
                    return;
                }

                RaisePropertyChanged(nameof(Progress));
                RaisePropertyChanged(nameof(Boosts));
                RaisePropertyChanged(nameof(MinimumLevel));
                RaisePropertyChanged(nameof(MaximumLevel));
                RaisePropertyChanged(nameof(ArrowColor));
                RaisePropertyChanged(nameof(Level));
                RaisePropertyChanged(nameof(PremiumMembers));
                RaisePropertyChanged(nameof(PremiumShare));
                RaisePropertyChanged(nameof(BoostCount));
                RaisePropertyChanged(nameof(BoostsToLevel));
                RaisePropertyChanged(nameof(Link));
            }
        }

        private void Reset()
        {
            _boosters.Clear();
            _nextOffset = string.Empty;
            _loadedBoosts = 0;
            _remainingBoosts = 0;
            _loaded = false;
            _answered = false;
            _loading = false;
            _link = string.Empty;

            if (IsOpen)
            {
                RaisePropertyChanged(nameof(Remaining));
                RaisePropertyChanged(nameof(IsEmpty));
                RaisePropertyChanged(nameof(IsChannel));
                RaisePropertyChanged(nameof(Link));
            }
        }

        // As a tab the page is given its chat before it is shown, and the boosters wait until it is.
        private void LoadFirstBoosters()
        {
            if (IsOpen && !_loaded)
            {
                LoadMore();
            }
        }

        private async void LoadMore()
        {
            if (_loading || _chatId == 0)
            {
                return;
            }

            _loading = true;

            var chatId = _chatId;

            // A few at first, then as many as make 50.
            var limit = _boosters.Count > 5 ? 50 : _boosters.Count > 0 ? 45 : 5;

            var response = await ClientService.SendAsync(new GetChatBoosts(chatId, false, _nextOffset, limit));
            if (_chatId != chatId)
            {
                return;
            }

            if (response is FoundChatBoosts boosts)
            {
                foreach (var boost in boosts.Boosts)
                {
                    // The total counts boosts, and a row can stand for several.
                    _loadedBoosts += Math.Max(boost.Count, 1);
                    _boosters.Add(boost);
                }

                _nextOffset = boosts.NextOffset;
                _remainingBoosts = boosts.NextOffset.Length > 0 ? boosts.TotalCount - _loadedBoosts : 0;
                _loaded = true;
            }

            _answered = true;
            _loading = false;

            if (IsOpen)
            {
                RaisePropertyChanged(nameof(Remaining));
                RaisePropertyChanged(nameof(IsEmpty));
            }
        }

        private void Open(long userId)
        {
            // A giveaway without a winner has no one to open.
            if (userId != 0 && userId != ClientService.Options.MyId)
            {
                NavigationService.NavigateToUser(userId);
            }
        }

        private void CopyLink()
        {
            MessageHelper.CopyLink(XamlRoot, "https://" + _link);
        }

        private void ShareLink()
        {
            ShowPopup(new ChooseChatsPopup(), new ChooseChatsConfigurationPostLink(new HttpUrl("https://" + _link)));
        }
    }
}
