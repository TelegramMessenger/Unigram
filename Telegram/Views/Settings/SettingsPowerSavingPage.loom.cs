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
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Views.Host;
using Windows.Foundation.Metadata;
using Windows.System;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsPowerSavingPage : LoomHostedPage
    {
        public SettingsPowerSavingPage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.PowerUsage;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsPowerSavingView>();
    }

    [LoomPage("SettingsPowerSavingPage.loom")]
    public sealed partial class SettingsPowerSavingView : LoomPageBase
    {
        // Kept because NavigationService no longer has it once the window has closed.
        private WindowContext? _window;

        public SettingsPowerSavingView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        public bool IsAutoSupported => PowerSavingPolicy.IsSupported;

        public bool IsAutoDisabled => PowerSavingPolicy.Status == PowerSavingStatus.Off;

        public bool IsAutoEnabled
        {
            get => PowerSavingPolicy.Mode == PowerSavingMode.Auto;
            set => PowerSavingPolicy.Mode = value ? PowerSavingMode.Auto : PowerSavingMode.Off;
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            PowerSavingPolicy.Changed += OnPowerSavingPolicyChanged;

            if (ApiInformation.IsEventPresent("Windows.UI.ViewManagement.UISettings", "AnimationsEnabledChanged"))
            {
                BootStrapper.Current.UISettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            }
            else
            {
                _window = Window;

                if (_window != null)
                {
                    _window.Activated += OnWindowActivated;
                }
            }

            return Task.CompletedTask;
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            PowerSavingPolicy.Changed -= OnPowerSavingPolicyChanged;

            if (ApiInformation.IsEventPresent("Windows.UI.ViewManagement.UISettings", "AnimationsEnabledChanged"))
            {
                BootStrapper.Current.UISettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
            }
            else if (_window != null)
            {
                _window.Activated -= OnWindowActivated;
                _window = null;
            }
        }

        private void OnPowerSavingPolicyChanged(object? sender, EventArgs e)
        {
            BeginOnUIThread(() =>
            {
                RaisePropertyChanged(nameof(IsAutoDisabled));
                RaisePropertyChanged(string.Empty);
            });
        }

        private void OnAnimationsEnabledChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args)
        {
            BeginOnUIThread(RaiseAnimationsEnabled);
        }

        private void OnWindowActivated(object? sender, WindowActivatedEventArgs e)
        {
            RaiseAnimationsEnabled();
        }

        private void RaiseAnimationsEnabled()
        {
            RaisePropertyChanged(nameof(AreAnimationsEnabled));
            RaisePropertyChanged(nameof(AnimationsFooter));
        }

        public bool AutoPlayStickers
        {
            get => PowerSavingPolicy.AutoPlayStickers;
            set
            {
                if (PowerSavingPolicy.Status == PowerSavingStatus.On)
                {
                    return;
                }

                PowerSavingPolicy.AutoPlayStickers = value;
                RaisePropertyChanged();
            }
        }

        public bool AutoPlayStickersInChats
        {
            get => PowerSavingPolicy.AutoPlayStickersInChats;
            set
            {
                if (PowerSavingPolicy.Status == PowerSavingStatus.On)
                {
                    return;
                }

                PowerSavingPolicy.AutoPlayStickersInChats = value;
                RaisePropertyChanged();
            }
        }

        public bool AutoPlayEmoji
        {
            get => PowerSavingPolicy.AutoPlayEmoji;
            set
            {
                if (PowerSavingPolicy.Status == PowerSavingStatus.On)
                {
                    return;
                }

                PowerSavingPolicy.AutoPlayEmoji = value;
                RaisePropertyChanged();
            }
        }

        public bool AutoPlayEmojiInChats
        {
            get => PowerSavingPolicy.AutoPlayEmojiInChats;
            set
            {
                if (PowerSavingPolicy.Status == PowerSavingStatus.On)
                {
                    return;
                }

                PowerSavingPolicy.AutoPlayEmojiInChats = value;
                RaisePropertyChanged();
            }
        }

        public bool AutoPlayAnimations
        {
            get => PowerSavingPolicy.AutoPlayAnimations;
            set
            {
                if (PowerSavingPolicy.Status == PowerSavingStatus.On)
                {
                    return;
                }

                PowerSavingPolicy.AutoPlayAnimations = value;
                RaisePropertyChanged();
            }
        }

        public bool AutoPlayVideos
        {
            get => PowerSavingPolicy.AutoPlayVideos;
            set
            {
                if (PowerSavingPolicy.Status == PowerSavingStatus.On)
                {
                    return;
                }

                PowerSavingPolicy.AutoPlayVideos = value;
                RaisePropertyChanged();
            }
        }

        public bool AreCallsAnimated
        {
            get => PowerSavingPolicy.AreCallsAnimated;
            set
            {
                PowerSavingPolicy.AreCallsAnimated = value;
                RaisePropertyChanged();
            }
        }

        public bool AreMaterialsEnabled
        {
            get => PowerSavingPolicy.AreMaterialsEnabled;
            set
            {
                PowerSavingPolicy.AreMaterialsEnabled = value;
                RaisePropertyChanged();
            }
        }

        public bool AreAnimationsEnabled
        {
            get => BootStrapper.Current.UISettings.AnimationsEnabled;
        }

        private IReadOnlyList<LoomSpan> AnimationsFooter => AreAnimationsEnabled
            ? LoomMarkdown.Spans(Strings.LiteOptionsAnimationEffectsInfo)
            : LoomMarkdown.Spans(Strings.LiteOptionsAnimationEffectsDisabled, "openVisualEffects");

        private async void OpenVisualEffects()
        {
            await Launcher.LaunchUriAsync(new Uri("ms-settings://easeofaccess-visualeffects"));
        }

        public bool AreSmoothTransitionsEnabled
        {
            get => PowerSavingPolicy.AreSmoothTransitionsEnabled;
            set
            {
                PowerSavingPolicy.AreSmoothTransitionsEnabled = value;
                RaisePropertyChanged();
            }
        }
    }
}
