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
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Chats;
using Telegram.Views.Users.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Users
{
    public sealed partial class UserAffiliatePage : LoomHostedPage
    {
        public UserAffiliatePage()
        {
            ShowHeader = false;
            Transition = PageTransition.Entrance;
            Title = Strings.BotAffiliateProgramTitle;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<UserAffiliateView>();
    }

    [LoomPage("UserAffiliatePage.loom")]
    public sealed partial class UserAffiliateView : LoomPageBase
    {
        // Where the title rests in the page: the height the figure takes above it.
        private const double TitleRest = 136;

        private const int LowestCommission = 1;

        private long _userId;
        private bool _loaded;
        private bool _saving;

        // The bot's program, running or ended and not yet closed. Null when one can be started.
        private AffiliateProgramInfo? _program;

        private int _minimumCommission = LowestCommission;
        private int _commission = LowestCommission;
        private int _minimumDuration;
        private int _duration;

        // Runs only while an ended program keeps a new one from starting, and the page is shown.
        private DispatcherTimer? _countdown;
        private bool _active;

        private double _scrolled;
        private double _progress;

        public UserAffiliateView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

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

        private double MinimumCommission => _minimumCommission;

        private double Commission
        {
            get => _commission;
            set
            {
                var commission = Math.Max((int)Math.Round(value), _minimumCommission);
                if (commission != _commission)
                {
                    _commission = commission;
                    RaisePropertyChanged(nameof(Commission));
                    RaisePropertyChanged(nameof(CommissionText));
                    RaisePropertyChanged(nameof(CanBeSaved));
                }
            }
        }

        private string CommissionText => string.Format("{0:P1}", _commission / 1000d);

        private double MinimumDuration => _minimumDuration;

        // The step of the slider, not the months.
        private double Duration
        {
            get => _duration;
            set
            {
                var duration = Math.Max((int)Math.Round(value), _minimumDuration);
                if (duration != _duration)
                {
                    _duration = duration;
                    RaisePropertyChanged(nameof(Duration));
                    RaisePropertyChanged(nameof(DurationText));
                    RaisePropertyChanged(nameof(CanBeSaved));
                }
            }
        }

        // What a screen reader says for the step, since the labels over the slider are abbreviations.
        private string DurationText => new AffiliateProgramParameters(_commission, ConvertDurationBack(_duration)).Duration();

        private bool IsEnding => _program?.EndDate > DateTime.Now.ToUnixTimeSeconds();

        private bool CanStop => _program != null && !IsEnding;

        private bool CanBeSaved
        {
            get
            {
                if (!_loaded || IsEnding)
                {
                    return false;
                }

                return _program == null
                    || _program.Parameters.CommissionPerMille != _commission
                    || _program.Parameters.MonthCount != ConvertDurationBack(_duration);
            }
        }

        private string Action
        {
            get
            {
                if (_program == null)
                {
                    return Strings.AffiliateProgramStart;
                }

                var left = Converters.Formatter.ToLocalTime(_program.EndDate) - DateTime.Now;
                return _program.EndDate > 0 && left > TimeSpan.Zero
                    ? string.Format(Strings.AffiliateProgramStartAvailableIn, left.ToDuration())
                    : Strings.AffiliateProgramUpdate;
            }
        }

        private IReadOnlyList<LoomSpan> ActionInfo => CanStop
            ? LoomMarkdown.Spans(Strings.AffiliateProgramUpdateInfo, Strings.AffiliateProgramUpdateInfoLink)
            : LoomMarkdown.Spans(Strings.AffiliateProgramStartInfo, Strings.AffiliateProgramStartInfoLink);

        // What was chosen on the sliders is still there after a look at the existing programs.
        protected override bool StaysLoaded => true;

        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _active = true;
            UpdateCountdown();

            return Task.CompletedTask;
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _active = true;

            // The app may resume on this same page, which keeps what was chosen.
            if (parameter is not long userId || userId == _userId)
            {
                UpdateCountdown();
                return;
            }

            _userId = userId;

            if (!ClientService.TryGetUserFull(userId, out UserFullInfo? fullInfo))
            {
                var response = await ClientService.SendAsync(new GetUserFullInfo(userId));
                fullInfo = response as UserFullInfo;
            }

            if (fullInfo != null && userId == _userId)
            {
                SetProgram(fullInfo.BotInfo?.AffiliateProgram);
            }
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _active = false;
            _countdown?.Stop();
        }

        private void SetProgram(AffiliateProgramInfo? program)
        {
            // One that has already closed, which TDLib's cache may still have.
            if (program?.EndDate > 0 && program.EndDate <= DateTime.Now.ToUnixTimeSeconds())
            {
                program = null;
            }

            _loaded = true;
            _program = program;
            _minimumCommission = _commission = Math.Max(program?.Parameters.CommissionPerMille ?? LowestCommission, LowestCommission);
            _minimumDuration = _duration = ConvertDuration(program?.Parameters.MonthCount ?? 1);

            RaiseAll();
            UpdateCountdown();
        }

        // Once the ended program has closed. The sliders stay where they are, without their floors.
        private void Reset()
        {
            _program = null;
            _minimumCommission = LowestCommission;
            _minimumDuration = 0;

            RaiseAll();
        }

        private void RaiseAll()
        {
            // Opening the page again gives it every value.
            if (!IsOpen)
            {
                return;
            }

            RaisePropertyChanged(nameof(MinimumCommission));
            RaisePropertyChanged(nameof(Commission));
            RaisePropertyChanged(nameof(CommissionText));
            RaisePropertyChanged(nameof(MinimumDuration));
            RaisePropertyChanged(nameof(Duration));
            RaisePropertyChanged(nameof(DurationText));
            RaisePropertyChanged(nameof(CanStop));
            RaisePropertyChanged(nameof(CanBeSaved));
            RaisePropertyChanged(nameof(Action));
            RaisePropertyChanged(nameof(ActionInfo));
        }

        #region Countdown

        private void UpdateCountdown()
        {
            if (!_active || !(_program?.EndDate > 0))
            {
                return;
            }

            if (!IsEnding)
            {
                Reset();
                return;
            }

            if (_countdown == null)
            {
                _countdown = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(500)
                };

                _countdown.Tick += OnTick;
            }

            _countdown.Start();
            RaisePropertyChanged(nameof(Action));
        }

        private void OnTick(object? sender, object e)
        {
            if (IsEnding)
            {
                RaisePropertyChanged(nameof(Action));
            }
            else
            {
                _countdown?.Stop();
                Reset();
            }
        }

        #endregion

        protected override void OnOpened()
        {
            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override void OnClosing()
        {
            if (_countdown != null)
            {
                _countdown.Tick -= OnTick;
                _countdown.Stop();
                _countdown = null;
            }
        }

        // 0 months is a program with no end, the last step.
        private static int ConvertDuration(int monthCount) => monthCount switch
        {
            <= 0 or > 36 => 6,
            > 24 => 5,
            > 12 => 4,
            > 6 => 3,
            > 3 => 2,
            > 1 => 1,
            _ => 0
        };

        private static int ConvertDurationBack(int duration) => duration switch
        {
            0 => 1,
            1 => 3,
            2 => 6,
            3 => 12,
            4 => 24,
            5 => 36,
            _ => 0
        };

        private async void Continue()
        {
            if (_saving || !CanBeSaved)
            {
                return;
            }

            _saving = true;

            var parameters = new AffiliateProgramParameters(_commission, ConvertDurationBack(_duration));

            var confirm = await ShowPopupAsync(new UserAffiliatePopup(_program == null, parameters));
            if (confirm == ModalPopupResult.Primary)
            {
                await SetProgramAsync(parameters, Strings.AffiliateProgramStartedTitle, Strings.AffiliateProgramStartedText);
            }

            _saving = false;
        }

        private async void Stop()
        {
            if (_saving || !CanStop)
            {
                return;
            }

            _saving = true;

            var message = Strings.AffiliateProgramStopText
                + "\n\n" + Icons.BulletSpace + Strings.AffiliateProgramStopText1
                + "\n" + Icons.BulletSpace + Strings.AffiliateProgramStopText2
                + "\n" + Icons.BulletSpace + Strings.AffiliateProgramStopText3;

            var confirm = await ShowPopupAsync(message, Strings.AffiliateProgramAlert, Strings.AffiliateProgramStopButton, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                await SetProgramAsync(null, Strings.AffiliateProgramEndedTitle, Strings.AffiliateProgramEndedText);
            }

            _saving = false;
        }

        private async Task SetProgramAsync(AffiliateProgramParameters? parameters, string title, string text)
        {
            var response = await ClientService.SendAsync(new SetChatAffiliateProgram(_userId, parameters));
            if (response is Ok)
            {
                ShowToast(string.Format("**{0}**\n{1}", title, text), ToastPopupIcon.Success);
                GoBack();
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }
        }

        private void Existing()
        {
            NavigationService.Navigate(typeof(ChatAffiliatePage), new AffiliateTypeBot(_userId));
        }

        private void OpenTerms(string url)
        {
            MessageHelper.OpenUrl(ClientService, NavigationService, url);
        }
    }
}
