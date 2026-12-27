//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Chats;
using Telegram.Views.Chats;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels
{
    public partial class RevenueTabItem : BindableBase
    {
        public RevenueTabItem(string text, Type type)
        {
            Text = text;
            Type = type;
        }

        public string Text { get; }

        public Type Type { get; }

        public override string ToString()
        {
            return Text;
        }
    }

    public partial class RevenueViewModel : MultiViewModelBase, IHandle
    {
        protected readonly ChatStatisticsViewModel _statisticsViewModel;
        protected readonly ChatBoostsView _boostsView;
        protected readonly ChatRevenueViewModel _revenueViewModel;

        public RevenueViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _statisticsViewModel = Session.Resolve<ChatStatisticsViewModel>();
            _boostsView = Session.Resolve<ChatBoostsView>();
            _revenueViewModel = Session.Resolve<ChatRevenueViewModel>();

            Children.Add(_statisticsViewModel);
            Children.Add(_revenueViewModel);

            Items = new ObservableCollection<RevenueTabItem>
            {
                new(Strings.Statistics, typeof(ChatStatisticsPage)),
                new(Strings.Boosts, typeof(ChatBoostsPage)),
            };
        }

        public ObservableCollection<RevenueTabItem> Items { get; }

        public ChatStatisticsViewModel Statistics => _statisticsViewModel;
        public ChatBoostsView Boosts => _boostsView;
        public ChatRevenueViewModel Revenue => _revenueViewModel;

        public override Task NavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            var chatId = (long)parameter;

            Chat = ClientService.GetChat(chatId);

            if (ClientService.TryGetSupergroupFull(Chat, out SupergroupFullInfo fullInfo))
            {
                // The app resuming comes here again, with the tab already there.
                if ((fullInfo.CanGetRevenueStatistics || fullInfo.CanGetStarRevenueStatistics) && Items.All(x => x.Type != typeof(ChatRevenuePage)))
                {
                    Items.Add(new RevenueTabItem(Strings.Monetization, typeof(ChatRevenuePage)));
                }
            }

            // The caller asks for the Monetization tab without knowing whether this chat gets one.
            if (state.TryGet("selectedIndex", out int selectedIndex) && selectedIndex < Items.Count)
            {
                SelectedItem = Items[selectedIndex];
            }
            else
            {
                SelectedItem ??= Items.FirstOrDefault();
            }

            RaisePropertyChanged(nameof(SharedCount));

            return Task.WhenAll(base.NavigatedToAsync(parameter, mode, state), _boostsView.NavigatedToAsync(parameter, mode, state));
        }

        #region Boosts

        // A Loom page is its own view model but no ViewModelBase, so it can't be one of the Children.

        public override IDispatcherContext Dispatcher
        {
            get => base.Dispatcher;
            set
            {
                base.Dispatcher = value;
                _boostsView.Dispatcher = value;
            }
        }

        public override INavigationService NavigationService
        {
            get => base.NavigationService;
            set
            {
                base.NavigationService = value;
                _boostsView.NavigationService = value;
            }
        }

        public override void NavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            base.NavigatedFrom(suspensionState, suspending);
            _boostsView.NavigatedFrom(suspensionState, suspending);
        }

        public override void NavigatingFrom(NavigatingEventArgs args)
        {
            base.NavigatingFrom(args);
            _boostsView.NavigatingFrom(args);
        }

        #endregion

        private int[] _sharedCount = new int[] { 0, 0, 0, 0, 0, 0 };
        public int[] SharedCount
        {
            get => _sharedCount;
            set => Set(ref _sharedCount, value);
        }

        private RevenueTabItem _selectedItem;
        public RevenueTabItem SelectedItem
        {
            get => _selectedItem;
            set => Set(ref _selectedItem, value);
        }

        protected Chat _chat;
        public Chat Chat
        {
            get => _chat;
            set => Set(ref _chat, value);
        }

        private int _selectedIndex;
        public int SelectedIndex
        {
            get => _selectedIndex;
            set => Set(ref _selectedIndex, value);
        }

        private double _headerHeight;
        public double HeaderHeight
        {
            get => _headerHeight;
            set
            {
                if (Set(ref _headerHeight, value))
                {
                    //Statistics.HeaderHeight = value;
                    //Boosts.HeaderHeight = value;
                }
            }
        }
    }
}
