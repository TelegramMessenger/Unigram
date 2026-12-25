//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsWebSessionsPage : LoomHostedPage
    {
        public SettingsWebSessionsPage()
        {
            Title = Strings.WebSessionsTitle;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsWebSessionsView>();
    }

    [LoomPage("SettingsWebSessionsPage.loom")]
    public sealed partial class SettingsWebSessionsView : LoomPageBase
    {
        private readonly SortedObservableCollection<ConnectedWebsite> _items = new(new WebsiteComparer());

        private bool _loaded;

        public SettingsWebSessionsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            var response = await ClientService.SendAsync(new GetConnectedWebsites());
            if (response is ConnectedWebsites websites)
            {
                _items.Clear();

                foreach (var item in websites.Websites)
                {
                    _items.Add(item);
                }

                _loaded = true;
                RaisePropertyChanged(nameof(Loaded));
            }
        }

        private SortedObservableCollection<ConnectedWebsite> Websites => _items;

        private bool Loaded => _loaded;

        private void Write(ConnectedWebsite website, ref WebsiteRow row)
        {
            row.Id = website.Id;
            row.UserId = website.BotUserId;
            row.Name = ClientService.GetUser(website.BotUserId)?.FullName() ?? string.Empty;
            row.App = string.Format("{0}, {1}, {2}", website.DomainName, website.Browser, website.Platform);
            row.Place = string.Format("{0} \u2022 {1}", website.Location, Converters.Formatter.DateExtended(website.LastActiveDate));
        }

        private async void Terminate(long id)
        {
            ConnectedWebsite? website = null;

            foreach (var item in _items)
            {
                if (item.Id == id)
                {
                    website = item;
                    break;
                }
            }

            var bot = website != null ? ClientService.GetUser(website.BotUserId) : null;
            if (website == null || bot == null)
            {
                return;
            }

            var popup = new MessagePopup(true)
            {
                Title = Strings.TerminateWebSessionTitle,
                Message = string.Format(Strings.TerminateWebSessionText, website.DomainName),
                PrimaryButtonText = Strings.Disconnect,
                SecondaryButtonText = Strings.Cancel,
                CheckBoxLabel = string.Format(Strings.TerminateWebSessionStop, bot.FullName())
            };

            var terminate = await ShowPopupAsync(popup);
            if (terminate == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(new DisconnectWebsite(website.Id));
                if (response is Ok)
                {
                    _items.Remove(website);

                    if (popup.IsChecked is true)
                    {
                        ClientService.Send(new SetMessageSenderBlockList(new MessageSenderUser(website.BotUserId), new BlockListMain()));
                    }
                }
                else if (response is Error error)
                {
                    Logger.Error(error.Message);
                }
            }
        }

        private async void TerminateOthers()
        {
            var terminate = await ShowPopupAsync(Strings.AreYouSureWebSessions, Strings.TerminateWebSessionsTitle, Strings.Disconnect, Strings.Cancel, destructive: true);
            if (terminate == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(new DisconnectAllWebsites());
                if (response is Ok)
                {
                    _items.Clear();
                }
                else if (response is Error error)
                {
                    Logger.Error(error.Message);
                }
            }
        }

        private sealed class WebsiteComparer : IComparer<ConnectedWebsite>
        {
            public int Compare(ConnectedWebsite? x, ConnectedWebsite? y)
            {
                if (x == null || y == null)
                {
                    return x == y ? 0 : x == null ? -1 : 1;
                }

                var epoch = y.LastActiveDate.CompareTo(x.LastActiveDate);
                if (epoch == 0)
                {
                    var domain = x.DomainName.CompareTo(y.DomainName);
                    if (domain == 0)
                    {
                        return x.Id.CompareTo(y.Id);
                    }

                    return domain;
                }

                return epoch;
            }
        }
    }
}
