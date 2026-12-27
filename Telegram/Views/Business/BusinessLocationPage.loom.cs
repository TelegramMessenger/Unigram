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
using Telegram.Controls;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.UI.Xaml;

namespace Telegram.Views.Business
{
    public sealed partial class BusinessLocationPage : LoomBusinessPage
    {
        public BusinessLocationPage()
            : base(Strings.BusinessLocation)
        {
            Loaded += OnLoaded;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<BusinessLocationView>();

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            (DataContext as BusinessLocationView)?.Edit();
        }
    }

    [LoomPage("BusinessLocationPage.loom")]
    public sealed partial class BusinessLocationView : LoomBusinessView
    {
        private const int MapSize = 200;

        // The largest side the server draws.
        private const int MapSizeMax = 1024;

        private BusinessLocation? _cached;
        private bool _isRead;
        private Location? _location;
        private File? _map;
        private string _address = string.Empty;
        private int _shakes;

        public BusinessLocationView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator, Strings.BusinessLocationInfo, Strings.BusinessLocationUnsavedChanges)
        {
        }

        private string Address
        {
            get => _address;
            set
            {
                if (_address != value)
                {
                    _address = value;
                    ShowDone();
                }
            }
        }

        private bool IsLocationValid => _location != null;

        // The picture's file, so the page asks for it again when it is another one.
        private int Map => _map?.Id ?? 0;

        private int Shakes => _shakes;

        // An answer can come after the page was left. A closed page reads every value again if it is opened.
        private void Show(string property)
        {
            if (IsOpen)
            {
                RaisePropertyChanged(property);
            }
        }

        protected override Task LoadAsync(UserFullInfo? fullInfo)
        {
            _isRead = fullInfo != null;
            _cached = fullInfo?.BusinessInfo?.Location;
            _address = _cached?.Address ?? string.Empty;
            Show(nameof(Address));

            SetLocation(_cached?.Location);
            return Task.CompletedTask;
        }

        private void SetLocation(Location? location)
        {
            _location = location;

            if (location == null)
            {
                _map = null;
                Show(nameof(Map));
            }
            else
            {
                LoadMap(location);
            }

            Show(nameof(IsLocationValid));
            ShowDone();
        }

        // The map shown before stays until the new one is downloaded.
        private async void LoadMap(Location location)
        {
            var scale = XamlRoot?.RasterizationScale ?? 1;
            var size = Math.Min((int)(MapSize * scale), MapSizeMax);

            var response = await ClientService.SendAsync(new GetMapThumbnailFile(location, 16, size, size, 1, 0));
            if (response is not File file)
            {
                // No map, rather than the one of the point shown before.
                if (_location == location)
                {
                    _map = null;
                    Show(nameof(Map));
                }

                return;
            }

            if (!file.Local.IsDownloadingCompleted)
            {
                response = await ClientService.SendAsync(new DownloadFile(file.Id, 16, 0, 0, true));
                if (response is File downloaded)
                {
                    file = downloaded;
                }
            }

            if (_location == location)
            {
                _map = file;
                Show(nameof(Map));
            }
        }

        protected override ProfilePictureSource? GetGivenPicture(long key)
        {
            return _map != null && _map.Id == key
                ? new ProfilePictureSourcePhoto(ClientService, _map.Id, _map, null)
                : null;
        }

        private void ToggleMap()
        {
            if (IsLocationValid)
            {
                SetLocation(null);
            }
            else
            {
                ChangeMap();
            }
        }

        private async void ChangeMap()
        {
            var popup = new SendLocationPopup(Session, business: true);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                if (popup.Media is InputMessageLocation location)
                {
                    SetLocation(location.Location);
                }
                else if (popup.Media is InputMessageVenue venue)
                {
                    SetLocation(venue.Venue.Location);
                }
            }
        }

        private async void Clear()
        {
            var confirm = await ShowPopupAsync(Strings.BusinessLocationClearMessage, Strings.BusinessLocationClearTitle, Strings.Remove, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                _address = string.Empty;
                Show(nameof(Address));
                SetLocation(null);
            }
        }

        // Without the saved settings, a save would replace what the page never showed.
        protected override bool IsModified => _isRead && !_cached.AreTheSame(GetSettings());

        // The server takes no location without an address.
        protected override bool Validate()
        {
            if (GetSettings() != null && string.IsNullOrWhiteSpace(_address))
            {
                _shakes++;
                Show(nameof(Shakes));
                return false;
            }

            return true;
        }

        protected override Function Save() => new SetBusinessLocation(GetSettings());

        private BusinessLocation? GetSettings()
        {
            if (_address.Length == 0 && _location == null)
            {
                return null;
            }

            return new BusinessLocation
            {
                Location = _location,
                Address = _address
            };
        }
    }
}
