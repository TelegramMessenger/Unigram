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
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Settings.Password;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsPasswordPage : LoomHostedPage
    {
        public SettingsPasswordPage()
        {
            ShowHeader = false;
            Title = Strings.TwoStepVerification;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsPasswordView>();
    }

    [LoomPage("SettingsPasswordPage.loom")]
    public sealed partial class SettingsPasswordView : LoomPageBase
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private PasswordState? _passwordState;
        private string _password = string.Empty;

        private double _scrolled;
        private double _progress;

        public SettingsPasswordView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is string password)
            {
                _password = password;
            }

            var response = await ClientService.SendAsync(new GetPasswordState());
            _passwordState = response as PasswordState;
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

        private async void Change()
        {
            var password = new SettingsPasswordCreatePopup();

            var created = await ShowPopupAsync(password);
            if (created != ModalPopupResult.Primary)
            {
                return;
            }

            var hint = new SettingsPasswordHintPopup(ClientService, _password, password.Password);

            var hinted = await ShowPopupAsync(hint);
            if (hinted != ModalPopupResult.Primary)
            {
                return;
            }

            _password = password.Password;
        }

        private async void ChangeEmail()
        {
            var popup = new SettingsPasswordEmailAddressPopup(ClientService, new SetRecoveryEmailAddress(_password, string.Empty));

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary && popup.PasswordState?.RecoveryEmailAddressCodeInfo != null)
            {
                await ShowPopupAsync(new SettingsPasswordEmailCodePopup(ClientService, popup.PasswordState?.RecoveryEmailAddressCodeInfo, SettingsPasswordEmailCodeType.New));
            }
        }

        private async void Disable()
        {
            var state = _passwordState;
            if (state == null)
            {
                return;
            }

            var message = Strings.TurnPasswordOffQuestion;

            if (state.HasPassportData)
            {
                message += Environment.NewLine + Environment.NewLine + Strings.TurnPasswordOffPassport;
            }

            var confirm = await ShowPopupAsync(message, Strings.TurnPasswordOffQuestionTitle, Strings.OK, Strings.Cancel);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new SetPassword(_password, string.Empty, string.Empty, false, string.Empty));
            if (response is PasswordState { HasPassword: false })
            {
                GoBack(clearForward: true);
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }
        }
    }
}
