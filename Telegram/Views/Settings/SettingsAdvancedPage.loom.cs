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
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Updates;
using Telegram.Td.Api;
using Windows.ApplicationModel;
using Windows.Foundation.Metadata;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsAdvancedPage : LoomHostedPage
    {
        public SettingsAdvancedPage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.PrivacyAdvanced;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsAdvancedView>();
    }

    [LoomPage("SettingsAdvancedPage.loom")]
    public sealed partial class SettingsAdvancedView : LoomPageBase, IHandle
    {
        private readonly ICloudUpdateService _cloudUpdateService;
        private CloudUpdate? _update;

        private long _fileToken;

        // What this device can integrate with, found once.
        private readonly bool _showTray;
        private readonly bool _showStartup;
        private readonly bool _canLaunchMinimized;

        public SettingsAdvancedView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, ICloudUpdateService cloudUpdateService)
            : base(clientService, settingsService, aggregator)
        {
            _cloudUpdateService = cloudUpdateService;
            _updateFooter = string.Format(Strings.VersionNumber, VersionLabel.GetVersion());

            _showTray = ApiInformation.IsTypePresent("Windows.ApplicationModel.FullTrustProcessLauncher");

            if (ApiInfo.HasPackageIdentity && ApiInformation.IsApiContractPresent("Windows.ApplicationModel.StartupTaskContract", 2))
            {
                _showStartup = true;
#if WINUI3
                _canLaunchMinimized = true;
#endif
            }
#if UNPACKAGED
            else if (!ApiInfo.HasPackageIdentity)
            {
                _showStartup = true;
                _canLaunchMinimized = true;
            }
#endif
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _update = _cloudUpdateService.NextUpdate;
            UpdateImpl(false);

            if (_showStartup)
            {
                LoadStartup();
            }

            return Task.CompletedTask;
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateAppVersion>(this, Handle);
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            UpdateManager.Unsubscribe(this, ref _fileToken);
        }

        private void Shortcuts()
        {
            NavigationService.Navigate(typeof(SettingsShortcutsPage));
        }

        private bool ShowIds
        {
            get => AppSettings.Diagnostics.ShowIds;
            set => AppSettings.Diagnostics.ShowIds = value;
        }

        #region System integration

        private bool ShowIntegration => _showTray || _showStartup;

        private bool ShowTray => _showTray;

        private bool ShowStartup => _showStartup;

        private bool _isStartupEnabled;
        private bool IsStartupEnabled
        {
            get => _isStartupEnabled;
            set => SetStartupEnabled(value);
        }

        private bool _canChangeStartup = true;
        private bool CanChangeStartup => _canChangeStartup;

        private bool _showLaunchMinimized;
        private bool ShowLaunchMinimized => _showLaunchMinimized;

        private bool IsLaunchMinimized
        {
            get => AppSettings.IsLaunchMinimized;
            set => AppSettings.IsLaunchMinimized = value;
        }

        private string _startupFooter = string.Empty;
        private string StartupFooter => _startupFooter;

        private bool IsTrayVisible
        {
            get => AppSettings.IsTrayVisible;
            set => SetTrayVisible(value);
        }

        private async void SetTrayVisible(bool value)
        {
            if (AppSettings.IsTrayVisible == value)
            {
                return;
            }

            AppSettings.IsTrayVisible = value;
            RaisePropertyChanged(nameof(IsTrayVisible));

            // Launch minimized starts the app behind the notification area icon, so without the icon it has nothing to do.
            SetLaunchMinimizedShown(_isStartupEnabled && value);

            if (value)
            {
                await SystemTray.ShowAsync();
            }
            else
            {
                await SystemTray.HideAsync();
            }
        }

        private async void SetStartupEnabled(bool enabled)
        {
            _isStartupEnabled = enabled;
            await SetStartupAsync(enabled);
            LoadStartup();
        }

        private void SetLaunchMinimizedShown(bool shown)
        {
            Set(ref _showLaunchMinimized, _canLaunchMinimized && shown, nameof(ShowLaunchMinimized));
        }

        private async void LoadStartup()
        {
            var state = await GetStartupStateAsync();
            if (state is null or StartupTaskState.DisabledByUser or StartupTaskState.DisabledByPolicy)
            {
                ShowStartupState(false, false, false, state == StartupTaskState.DisabledByPolicy
                    ? Strings.AutoStartDisabledByPolicyInfo
                    : Strings.AutoStartDisabledInfo);
            }
            else if (state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy)
            {
                ShowStartupState(true, state == StartupTaskState.Enabled, AppSettings.IsTrayVisible, state == StartupTaskState.EnabledByPolicy
                    ? Strings.AutoStartEnabledByPolicyInfo
                    : string.Empty);
            }
            else if (state == StartupTaskState.Disabled)
            {
                ShowStartupState(false, true, false, string.Empty);
            }
            else
            {
                // An unknown future state: disabled rather than hidden, since the tray icon shares the section.
                ShowStartupState(false, false, false, string.Empty);
            }
        }

        private void ShowStartupState(bool enabled, bool canChange, bool launchMinimized, string footer)
        {
            Set(ref _isStartupEnabled, enabled, nameof(IsStartupEnabled));
            Set(ref _canChangeStartup, canChange, nameof(CanChangeStartup));
            Set(ref _startupFooter, footer, nameof(StartupFooter));
            SetLaunchMinimizedShown(launchMinimized);
            RaisePropertyChanged(nameof(IsLaunchMinimized));
        }

        private async Task<StartupTaskState?> GetStartupStateAsync()
        {
#if UNPACKAGED
            if (!ApiInfo.HasPackageIdentity)
            {
                return UnpackagedStartup.GetState();
            }
#endif

            try
            {
                var task = await GetStartupTaskAsync();
                return task?.State;
            }
            catch
            {
                return StartupTaskState.DisabledByPolicy;
            }
        }

        private async Task SetStartupAsync(bool enabled)
        {
#if UNPACKAGED
            if (!ApiInfo.HasPackageIdentity)
            {
                UnpackagedStartup.SetEnabled(enabled);
                return;
            }
#endif

            var task = await GetStartupTaskAsync();
            if (task == null)
            {
                return;
            }

            try
            {
                if (enabled)
                {
                    await task.RequestEnableAsync();
                }
                else
                {
                    task.Disable();
                }
            }
            catch (Exception ex)
            {
                // Windows can fail to find its own registration of the task. The state is read back
                // after, so the check box goes to where it really is.
                Logger.Error(ex);
            }
        }

        private static async Task<StartupTask?> GetStartupTaskAsync()
        {
            try
            {
                return await StartupTask.GetAsync("Telegram");
            }
            catch
            {
                return null;
            }
        }

        #endregion

        #region Updates

        // The Store serves a single channel: the app channel's beta builds are only reachable by a sideloaded package.
        private bool ShowBetaUpdates => ApiInfo.IsPackagedRelease;

        private bool InstallBetaUpdates
        {
            get => AppSettings.InstallBetaUpdates;
            set
            {
                AppSettings.InstallBetaUpdates = value;
                UpdateImpl(false);
            }
        }

        private bool _canUpdate = true;
        private bool CanUpdate => _canUpdate;

        private string _updateText = string.Empty;
        private string UpdateText => _updateText;

        private string _updateFooter;
        private string UpdateFooter => _updateFooter;

        private void ShowUpdate(bool enabled, string text, string? footer)
        {
            Set(ref _canUpdate, enabled, nameof(CanUpdate));
            Set(ref _updateText, text, nameof(UpdateText));

            if (footer != null)
            {
                Set(ref _updateFooter, footer, nameof(UpdateFooter));
            }
        }

        public void Handle(UpdateAppVersion update)
        {
            BeginOnUIThread(() => UpdateFile(_update = update.Update, update.Update.Document, true));
        }

        private void UpdateFile(File file)
        {
            BeginOnUIThread(() => UpdateFile(_update, file, false));
        }

        private void UpdateFile(CloudUpdate? update, File? file, bool download)
        {
            if (update == null)
            {
                ShowUpdate(true, Strings.CheckForUpdates, Strings.CheckForUpdatesInfo);
            }
            else if (update.IsReady)
            {
                ShowUpdate(true, Strings.UpdateTelegram, Strings.UpdateTelegramInfo);
            }
            else if (file!.Local.IsDownloadingActive || update.IsStaging)
            {
                var progress = update.IsStaging
                    ? update.StagingProgress
                    : update.Document.Size > 0 ? (int)(update.Document.Local.DownloadedSize * 100 / update.Document.Size) : 0;

                ShowUpdate(false, string.Format("{0}... {1}%", Strings.Downloading, progress), Strings.UpdateTelegramInfo);
            }
            else if (file.Local.CanBeDownloaded)
            {
                ClientService.DownloadFile(update.Document.Id, 32);
            }

            if (download && file != null)
            {
                UpdateManager.Subscribe(this, ClientService, file, ref _fileToken, UpdateFile);
            }
        }

        private void CheckForUpdates()
        {
            UpdateImpl(true);
        }

        private async void UpdateImpl(bool launch)
        {
            var update = _update;
            if (update == null)
            {
                ShowUpdate(false, Strings.RetrievingInformation, null);

                var ticks = Logger.TickCount;

                await _cloudUpdateService.UpdateAsync(true);
                update = _update = _cloudUpdateService.NextUpdate;

                var diff = (int)(Logger.TickCount - ticks);
                if (diff < 2000)
                {
                    await Task.Delay(2000 - diff);
                }
            }
            else if (update.IsReady && launch && Constants.RELEASE)
            {
                await _cloudUpdateService.LaunchAsync();
            }

            UpdateFile(update, update?.Document, true);
        }

        #endregion
    }
}
