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
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.Devices.Geolocation;
using Windows.Foundation;
using Windows.Services.Maps;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsNightModePage : LoomHostedPage
    {
        public SettingsNightModePage()
        {
            Title = Strings.AutoNightTheme;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsNightModeView>();
    }

    [LoomPage("SettingsNightModePage.loom")]
    public sealed partial class SettingsNightModeView : LoomPageBase
    {
        private readonly IThemeService _themeService;
        private readonly ILocationService _locationService;
        private readonly LoomThemeActions _actions;

        private readonly List<ThemeInfoBase> _infos = new();

        // Kept because NavigationService no longer has it once the window has closed.
        private WindowContext? _window;

        private int _refresh;
        private bool _isShown;

        public SettingsNightModeView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IThemeService themeService, ILocationService locationService)
            : base(clientService, settingsService, aggregator)
        {
            _themeService = themeService;
            _locationService = locationService;
            _actions = new LoomThemeActions(this, themeService, RefreshAsync);
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _isShown = true;

            if (_window == null && Window is WindowContext window)
            {
                _window = window;
                _window.ChatThemeChanged += OnChatThemeChanged;
            }

            RaiseSchedule();

            return RefreshAsync();
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _isShown = false;

            if (_window != null)
            {
                _window.ChatThemeChanged -= OnChatThemeChanged;
                _window = null;
            }
        }

        // Raised whenever the app's theme is applied: the title bar's switch, and the editor on a
        // light window, turn automatic night mode off behind this page.
        private void OnChatThemeChanged(object? sender, EventArgs e)
        {
            RaiseSchedule();
            ShowThemes(_infos);
        }

        #region Schedule

        private NightMode Mode
        {
            get => AppSettings.Appearance.NightMode;
            set
            {
                if (AppSettings.Appearance.NightMode != value)
                {
                    if (value == NightMode.Disabled)
                    {
                        AppSettings.Appearance.IsLocationBased = false;
                        ResetSchedule();
                    }
                    else if (AppSettings.Appearance.ForceNightMode)
                    {
                        AppSettings.Appearance.ForceNightMode = false;
                        AppSettings.Appearance.RequestedTheme = TelegramTheme.Light;
                    }

                    AppSettings.Appearance.NightMode = value;
                    RaiseSchedule();
                }

                AfterNextFrame(() => NightModeService.Current.Update());
            }
        }

        private bool IsLocationBased
        {
            get => AppSettings.Appearance.IsLocationBased;
            set
            {
                if (AppSettings.Appearance.IsLocationBased != value)
                {
                    AppSettings.Appearance.IsLocationBased = value;

                    if (!value)
                    {
                        ResetSchedule();
                    }
                    else if (!HasLocation)
                    {
                        UpdateLocation();
                    }

                    RaiseSchedule();
                }

                AfterNextFrame(() => NightModeService.Current.Update());
            }
        }

        private string FromTime => FormatTime(AppSettings.Appearance.From);

        private string ToTime => FormatTime(AppSettings.Appearance.To);

        private string Town => AppSettings.Appearance.Town ?? string.Empty;

        private string SunTimes
        {
            get
            {
                if (!HasLocation || !IsLocationBased)
                {
                    return string.Empty;
                }

                var location = AppSettings.Appearance.Location;
                var minutes = SunDate.CalculateSunriseSunset(location.Latitude, location.Longitude);

                return string.Format(Strings.AutoNightUpdateLocationInfo,
                    FormatTime(TimeSpan.FromMinutes(minutes[1])),
                    FormatTime(TimeSpan.FromMinutes(minutes[0])));
            }
        }

        private static bool HasLocation
        {
            get
            {
                var location = AppSettings.Appearance.Location;
                return location != null && (location.Latitude != 0 || location.Longitude != 0);
            }
        }

        private static string FormatTime(TimeSpan time)
        {
            return Converters.Formatter.Time(new DateTime(2020, 1, 1) + time);
        }

        private static void ResetSchedule()
        {
            AppSettings.Appearance.From = new TimeSpan(22, 0, 0);
            AppSettings.Appearance.To = new TimeSpan(9, 0, 0);
            AppSettings.Appearance.Location = new Location();
            AppSettings.Appearance.Town = null;
        }

        private void RaiseSchedule()
        {
            RaisePropertyChanged(nameof(Mode));
            RaisePropertyChanged(nameof(IsLocationBased));
            RaisePropertyChanged(nameof(FromTime));
            RaisePropertyChanged(nameof(ToTime));
            RaisePropertyChanged(nameof(Town));
            RaisePropertyChanged(nameof(SunTimes));
        }

        private async void PickFrom()
        {
            var popup = new ChooseTimePopup(Strings.AutoNightFrom, AppSettings.Appearance.From);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                AppSettings.Appearance.From = popup.Value;
                RaisePropertyChanged(nameof(FromTime));

                NightModeService.Current.Update();
            }
        }

        private async void PickTo()
        {
            var popup = new ChooseTimePopup(Strings.AutoNightTo, AppSettings.Appearance.To);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                AppSettings.Appearance.To = popup.Value;
                RaisePropertyChanged(nameof(ToTime));

                NightModeService.Current.Update();
            }
        }

        private async void UpdateLocation()
        {
            var location = await _locationService.GetPositionAsync(NavigationService);
            if (location == null)
            {
                if (!_isShown)
                {
                    return;
                }

                var confirm = await ShowPopupAsync(Strings.GpsDisabledAlert, Strings.AppName, Strings.ConnectingToProxyEnable, Strings.Cancel);
                if (confirm == ModalPopupResult.Primary)
                {
                    await Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-location"));
                }

                return;
            }

            // Turned off while the position was on its way.
            if (!IsLocationBased)
            {
                return;
            }

            AppSettings.Appearance.Location = location;

            if (_isShown)
            {
                RaisePropertyChanged(nameof(SunTimes));
            }

            NightModeService.Current.Update();

            try
            {
                var geopoint = new Geopoint(new BasicGeoposition { Latitude = location.Latitude, Longitude = location.Longitude });
                var result = await MapLocationFinder.FindLocationsAtAsync(geopoint, MapLocationDesiredAccuracy.Low);

                if (result.Status == MapLocationFinderStatus.Success && IsLocationBased)
                {
                    AppSettings.Appearance.Town = result.Locations[0].Address.Town;

                    if (_isShown)
                    {
                        RaisePropertyChanged(nameof(Town));
                    }
                }
            }
            catch
            {
                // The schedule needs only the position: the town is what the row shows.
            }
        }

        #endregion

        #region Themes

        private IReadOnlyList<LoomThemeCard> Themes { get; set; } = Array.Empty<LoomThemeCard>();

        private async Task RefreshAsync()
        {
            var refresh = ++_refresh;
            var infos = _themeService.GetThemes().Where(IsDark).ToList();

            // Already there when the page opens; the files join them once read.
            if (_infos.Count == 0)
            {
                ShowThemes(infos);
            }

            var files = await _themeService.GetCustomThemesAsync();
            if (refresh != _refresh || !_isShown)
            {
                return;
            }

            infos.AddRange(files.Where(IsDark));
            ShowThemes(infos);
        }

        private static bool IsDark(ThemeInfoBase theme)
        {
            return theme.Parent == TelegramTheme.Dark;
        }

        private void ShowThemes(IReadOnlyList<ThemeInfoBase> infos)
        {
            if (infos != _infos)
            {
                _infos.Clear();
                _infos.AddRange(infos);
            }

            Themes = _infos.Select(x => new LoomThemeCard(x, LoomThemeActions.IsWorn(x))).ToList();
            RaisePropertyChanged(nameof(Themes));
        }

        private ThemeInfoBase? FindTheme(string id)
        {
            return _infos.FirstOrDefault(x => LoomThemeCard.GetId(x) == id);
        }

        private void SetTheme(string id)
        {
            if (FindTheme(id) is ThemeInfoBase theme)
            {
                _themeService.SetTheme(theme, false, XamlRoot);
                ShowThemes(_infos);
            }
        }

        private void Menu(string id, double x, double y)
        {
            if (FindTheme(id) is ThemeInfoBase theme)
            {
                _actions.CreateMenu(theme).ShowAt(Presenter!.Element, new Point((float)x, (float)y));
            }
        }

        #endregion
    }
}
