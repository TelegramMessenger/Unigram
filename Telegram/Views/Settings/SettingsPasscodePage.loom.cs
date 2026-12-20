//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Updates;
using Telegram.Services.Wallet;
using Telegram.Views.Popups;
using Telegram.Views.Settings.Popups;
using Windows.Security.Credentials.UI;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsPasscodePage : LoomHostedPage
    {
        public SettingsPasscodePage()
        {
            ShowHeader = false;
            Title = Strings.Passcode;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsPasscodeView>();
    }

    [LoomPage("SettingsPasscodePage.loom")]
    public sealed partial class SettingsPasscodeView : LoomPageBase<SettingsPasscodeView>, IHandle
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private static readonly int[] _autolockTimeouts = new[]
        {
            0,
            1 * 60,
            5 * 60,
            1 * 60 * 60,
            5 * 60 * 60
        };

        private readonly IPasscodeService _passcodeService;
        private readonly ILifetimeService _lifetimeService;

        private readonly string[] _autolockTitles;
        private bool _biometricsAvailable;

        private double _scrolled;
        private double _progress;

        public SettingsPasscodeView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IPasscodeService passcodeService, ILifetimeService lifetimeService)
            : base(clientService, settingsService, aggregator)
        {
            _passcodeService = passcodeService;
            _lifetimeService = lifetimeService;

            _autolockTitles = new string[_autolockTimeouts.Length];

            for (int i = 0; i < _autolockTimeouts.Length; i++)
            {
                _autolockTitles[i] = Locale.FormatAutoLock(_autolockTimeouts[i]);
            }
        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            UserConsentVerifierAvailability availability;
            try
            {
                availability = await UserConsentVerifier.CheckAvailabilityAsync();
            }
            catch
            {
                // All the remote procedure calls must be wrapped in a try-catch block
                availability = UserConsentVerifierAvailability.DeviceBusy;
            }

            Set(ref _biometricsAvailable, availability == UserConsentVerifierAvailability.Available, nameof(BiometricsAvailable));
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdatePasscodeLock>(this, Handle);
        }

        public void Handle(UpdatePasscodeLock update)
        {
            BeginOnUIThread(() =>
            {
                RaisePropertyChanged(nameof(IsEnabled));
                RaisePropertyChanged(nameof(AutolockTimeout));
                RaisePropertyChanged(nameof(IsBiometricsEnabled));
            });
        }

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

        private bool IsEnabled => _passcodeService.IsEnabled;

        private bool BiometricsAvailable => _biometricsAvailable;

        private IReadOnlyList<string> AutolockTitles => _autolockTitles;

        private int AutolockTimeout
        {
            get => Array.IndexOf(_autolockTimeouts, _passcodeService.AutolockTimeout);
            set
            {
                if (value >= 0 && value < _autolockTimeouts.Length && _passcodeService.AutolockTimeout != _autolockTimeouts[value])
                {
                    InactivityHelper.Initialize(_passcodeService.AutolockTimeout = _autolockTimeouts[value]);
                }
            }
        }

        private bool IsBiometricsEnabled
        {
            get => _passcodeService.IsBiometricsEnabled;
            set => _passcodeService.IsBiometricsEnabled = value;
        }

        private void Toggle()
        {
            _ = ToggleAsync();
        }

        // Also how navigation turns the passcode on before it opens the page, on an instance no page shows.
        public async Task<bool> ToggleAsync()
        {
            if (_passcodeService.IsEnabled)
            {
                var confirm = await ShowPopupAsync(Strings.DisablePasscodeConfirmMessage, Strings.DisablePasscode, Strings.DisablePasscodeTurnOff, Strings.Cancel, destructive: true);
                if (confirm != ModalPopupResult.Primary)
                {
                    return false;
                }

                // A wallet guarded by this passcode has to be given something else to be guarded
                // by before it goes - and the user may answer that by keeping the passcode, which
                // is a refusal to disable it rather than a failure.
                using var guard = await WalletPasscodeGuard.OpenAsync(NavigationService, _lifetimeService);
                if (guard == null)
                {
                    return false;
                }

                var released = await guard.ReleaseAsync(NavigationService);
                if (!released)
                {
                    return false;
                }

                _passcodeService.Reset();
                NavigationService.GoBack();
            }
            else
            {
                var timeout = _passcodeService.AutolockTimeout + 0;
                var popup = new SettingsPasscodeInputPopup();
                popup.IsSimple = _passcodeService.IsSimple;

                var confirm = await ShowPopupAsync(popup);
                if (confirm == ModalPopupResult.Primary)
                {
                    var passcode = popup.Passcode;
                    var simple = popup.IsSimple;
                    _passcodeService.Set(passcode, simple, timeout);

                    InactivityHelper.Initialize(timeout);
                    return true;
                }
            }

            return false;
        }

        private async void Edit()
        {
            var timeout = _passcodeService.AutolockTimeout + 0;

            // Opened before anything is asked or written, and held until the wallets are on the
            // new passcode: their key can only be rewrapped while the old one still opens it.
            using var guard = await WalletPasscodeGuard.OpenAsync(NavigationService, _lifetimeService);
            if (guard == null)
            {
                return;
            }

            var dialog = new SettingsPasscodeInputPopup();
            dialog.IsSimple = _passcodeService.IsSimple;

            var confirm = await ShowPopupAsync(dialog);
            if (confirm == ModalPopupResult.Primary)
            {
                var passcode = dialog.Passcode;
                var simple = dialog.IsSimple;

                // Before the app's own passcode, so that a vault that cannot be rewrapped stops
                // the change while everything still agrees. The other order leaves the wallet
                // asking for a passcode that no longer exists.
                try
                {
                    await guard.RewrapAsync(passcode);
                }
                catch (Exception ex)
                {
                    // Nothing was committed, so the old passcode still opens everything.
                    Logger.Error("wallet vaults could not be rewrapped: " + ex.Message);
                    NavigationService.ShowToast(Strings.ErrorOccurred, ToastPopupIcon.Error);
                    return;
                }

                _passcodeService.Set(passcode, simple, timeout);

                InactivityHelper.Initialize(timeout);
            }
        }
    }
}
