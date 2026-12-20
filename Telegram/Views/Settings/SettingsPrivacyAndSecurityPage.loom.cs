//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings.Privacy;
using Telegram.Views.Popups;
using Telegram.Views.Settings.LoginEmail;
using Telegram.Views.Settings.Password;
using Telegram.Views.Settings.Popups;
using Telegram.Views.Settings.Privacy;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public enum SettingState
    {
        Unknown,
        On,
        Off
    }

    public sealed class SettingsPrivacyRule
    {
        private readonly Func<string> _badge;
        private readonly Func<bool> _premium;

        public SettingsPrivacyRule(int id, string title, string glyph, INotifyPropertyChanged source, Func<string> badge, Type page, Func<bool> premium = null)
        {
            Id = id;
            Title = title;
            Glyph = glyph;
            Source = source;
            Page = page;
            _badge = badge;
            _premium = premium;
        }

        public int Id { get; }

        public string Title { get; }

        public string Glyph { get; }

        public string Badge => _badge() ?? string.Empty;

        public bool Premium => _premium != null && _premium();

        // Shown only while Premium is available.
        public bool IsPremiumOnly => _premium != null;

        public INotifyPropertyChanged Source { get; }

        public Type Page { get; }
    }

    public sealed partial class SettingsPrivacyAndSecurityPage : LoomHostedPage
    {
        public SettingsPrivacyAndSecurityPage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.PrivacySettings;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsPrivacyAndSecurityView>();
    }

    [LoomPage("SettingsPrivacyAndSecurityPage.loom")]
    public sealed partial class SettingsPrivacyAndSecurityView : LoomPageBase<SettingsPrivacyAndSecurityView>, IHandle
    {
        private static readonly int[] _accountTtlDays = new[] { 30, 90, 180, 365, 548, 730 };
        private static readonly int[] _accountTtlMonths = new[] { 1, 3, 6, 12, 18, 24 };

        private readonly IPasscodeService _passcodeService;

        private readonly string[] _accountTtlTitles;

        // The privacy pages' own view models, which give each rule its badge.
        private readonly ViewModelBase[] _children;

        // Every rule, indexed by its id, and the rules without the Premium ones.
        private readonly SettingsPrivacyRule[] _rules;
        private readonly SettingsPrivacyRule[] _basicRules;

        public SettingsPrivacyAndSecurityView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IPasscodeService passcodeService)
            : base(clientService, settingsService, aggregator)
        {
            _passcodeService = passcodeService;

            _accountTtlTitles = new string[_accountTtlDays.Length];

            for (int i = 0; i < _accountTtlDays.Length; i++)
            {
                _accountTtlTitles[i] = Locale.Declension(Strings.R.Months, _accountTtlMonths[i]);
            }

            var session = clientService.Session;
            var showPhone = session.Resolve<SettingsPrivacyShowPhoneViewModel>();
            var showStatus = session.Resolve<SettingsPrivacyShowStatusViewModel>();
            var showPhoto = session.Resolve<SettingsPrivacyShowPhotoViewModel>();
            var showBio = session.Resolve<SettingsPrivacyShowBioViewModel>();
            var autosaveGifts = session.Resolve<SettingsPrivacyAutosaveGiftsViewModel>();
            var showBirthdate = session.Resolve<SettingsPrivacyShowBirthdateViewModel>();
            var showProfileAudio = session.Resolve<SettingsPrivacyShowProfileAudioViewModel>();
            var showForwarded = session.Resolve<SettingsPrivacyShowForwardedViewModel>();
            var allowCalls = session.Resolve<SettingsPrivacyAllowCallsViewModel>();
            var allowVoice = session.Resolve<SettingsPrivacyAllowPrivateVoiceAndVideoNoteMessagesViewModel>();
            var newChat = session.Resolve<SettingsPrivacyNewChatViewModel>();
            var allowChatInvites = session.Resolve<SettingsPrivacyAllowChatInvitesViewModel>();

            _children = new ViewModelBase[] { showPhone, showStatus, showPhoto, showBio, autosaveGifts, showBirthdate, showProfileAudio, showForwarded, allowCalls, allowVoice, newChat, allowChatInvites };

            Func<bool> premium = () => IsPremium;

            _rules = new SettingsPrivacyRule[]
            {
                new(0, Strings.PrivacyPhone, Icons.Sim, showPhone, () => showPhone.Badge, typeof(SettingsPrivacyPhonePage)),
                new(1, Strings.PrivacyLastSeen, Icons.PersonAvailable, showStatus, () => showStatus.Badge, typeof(SettingsPrivacyShowStatusPage)),
                new(2, Strings.PrivacyProfilePhoto, Icons.PersonCircle, showPhoto, () => showPhoto.Badge, typeof(SettingsPrivacyShowPhotoPage)),
                new(3, Strings.PrivacyBio, Icons.SlideText, showBio, () => showBio.Badge, typeof(SettingsPrivacyShowBioPage)),
                new(4, Strings.PrivacyGifts, Icons.GiftPremium, autosaveGifts, () => autosaveGifts.Badge, typeof(SettingsPrivacyAutosaveGiftsPage)),
                new(5, Strings.PrivacyBirthday, Icons.FoodCake, showBirthdate, () => showBirthdate.Badge, typeof(SettingsPrivacyShowBirthdatePage)),
                new(6, Strings.PrivacyMusic, Icons.MusicNote2, showProfileAudio, () => showProfileAudio.Badge, typeof(SettingsPrivacyShowProfileAudioPage)),
                new(7, Strings.PrivacyForwards, Icons.Share, showForwarded, () => showForwarded.Badge, typeof(SettingsPrivacyShowForwardedPage)),
                new(8, Strings.Calls, Icons.Call, allowCalls, () => allowCalls.Badge, typeof(SettingsPrivacyAllowCallsPage)),
                new(9, Strings.PrivacyVoiceMessages, Icons.MicOn, allowVoice, () => allowVoice.Badge, typeof(SettingsPrivacyAllowPrivateVoiceAndVideoNoteMessagesPage), premium),
                new(10, Strings.PrivacyMessages, Icons.ChatEmpty, newChat, () => newChat.Badge, typeof(SettingsPrivacyNewChatPage), premium),
                new(11, Strings.PrivacyInvites, Icons.People, allowChatInvites, () => allowChatInvites.Badge, typeof(SettingsPrivacyAllowChatInvitesPage))
            };

            var basic = new List<SettingsPrivacyRule>(_rules.Length);

            foreach (var rule in _rules)
            {
                if (!rule.IsPremiumOnly)
                {
                    basic.Add(rule);
                }
            }

            _basicRules = basic.ToArray();
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            ClientService.Send(new GetAccountTtl(), result =>
            {
                if (result is AccountTtl ttl)
                {
                    BeginOnUIThread(() => SetAccountTtl(ttl.Days));
                }
            });

            ClientService.Send(new GetBlockedMessageSenders(new BlockListMain(), 0, 1), result =>
            {
                if (result is MessageSenders senders)
                {
                    BeginOnUIThread(() => SetBlockedUsers(senders.TotalCount));
                }
            });

            ClientService.Send(new GetPasswordState(), result =>
            {
                if (result is PasswordState passwordState)
                {
                    BeginOnUIThread(() =>
                    {
                        SetHasPassword(passwordState.HasPassword ? SettingState.On : SettingState.Off);
                        SetEmailAddress(passwordState.LoginEmailAddressPattern);
                    });
                }
            });

            ClientService.Send(new GetLoginPasskeys(), result =>
            {
                if (result is Passkeys passkeys)
                {
                    BeginOnUIThread(() => SetHasPasskeys(passkeys.PasskeysValue.Count > 0 ? SettingState.On : SettingState.Off));
                }
            });

            ClientService.Send(new GetDefaultMessageAutoDeleteTime(), result =>
            {
                if (result is MessageAutoDeleteTime messageTtl)
                {
                    BeginOnUIThread(() => SetDefaultTtl(messageTtl.Time));
                }
            });

            if (ApiInfo.IsPackagedRelease && ClientService.Options.CanIgnoreSensitiveContentRestrictions)
            {
                ClientService.Send(new GetOption("ignore_sensitive_content_restrictions"), result =>
                {
                    BeginOnUIThread(() => RaisePropertyChanged(nameof(IgnoreSensitiveContentRestrictions)));
                });
            }

            _hasPasscode = _passcodeService.IsEnabled ? SettingState.On : SettingState.Off;
            RaisePropertyChanged(nameof(HasPasscode));

            var children = new Task[_children.Length];

            for (int i = 0; i < _children.Length; i++)
            {
                _children[i].NavigationService = NavigationService;
                _children[i].Dispatcher = Dispatcher;
                children[i] = _children[i].NavigatedToAsync(parameter, mode, state);
            }

            return Task.WhenAll(children);
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            foreach (var child in _children)
            {
                child.NavigatedFrom(suspensionState, suspending);
            }
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateOption>(this, Handle);
        }

        // From TDLib's thread.
        private void Handle(UpdateOption update)
        {
            if (update.Name == OptionsService.R.DisableTopChats)
            {
                BeginOnUIThread(() => RaisePropertyChanged(nameof(IsContactsSuggestEnabled)));
            }
            else if (update.Name == OptionsService.R.IgnoreSensitiveContentRestrictions)
            {
                BeginOnUIThread(() => RaisePropertyChanged(nameof(IgnoreSensitiveContentRestrictions)));
            }
            else if (update.Name == OptionsService.R.IsPremium || update.Name == OptionsService.R.IsPremiumAvailable)
            {
                BeginOnUIThread(() => RaisePropertyChanged(nameof(Rules)));
            }
        }

        #region States

        private int _blockedUsers = -1;
        private string BlockedUsers => _blockedUsers < 0 ? string.Empty : _blockedUsers.ToString("N0");

        private void SetBlockedUsers(int value)
        {
            _blockedUsers = value;
            RaisePropertyChanged(nameof(BlockedUsers));
        }

        private SettingState _hasPasscode;
        private string HasPasscode => OnOff(_hasPasscode);

        private SettingState _hasPasskeys;
        private string HasPasskeys => OnOff(_hasPasskeys);

        private void SetHasPasskeys(SettingState value)
        {
            _hasPasskeys = value;
            RaisePropertyChanged(nameof(HasPasskeys));
        }

        private SettingState _hasPassword;
        private string HasPassword => OnOff(_hasPassword);

        private void SetHasPassword(SettingState value)
        {
            _hasPassword = value;
            RaisePropertyChanged(nameof(HasPassword));
        }

        private int _defaultTtl = -1;
        private string DefaultTtl => _defaultTtl switch
        {
            < 0 => string.Empty,
            0 => Strings.NotificationsOff,
            var days => Locale.FormatTtl(days)
        };

        private void SetDefaultTtl(int value)
        {
            _defaultTtl = value;
            RaisePropertyChanged(nameof(DefaultTtl));
        }

        private bool _hasEmailAddress;
        private bool HasEmailAddress => _hasEmailAddress;

        private FormattedText _emailAddress;
        private IReadOnlyList<LoomSpan> EmailAddressPattern => _emailAddress == null
            ? Array.Empty<LoomSpan>()
            : LoomMarkdown.Spans(_emailAddress);

        // The address is shown with its hidden part as a spoiler.
        private void SetEmailAddress(string pattern)
        {
            pattern ??= string.Empty;

            var first = pattern.IndexOf('*');
            var last = pattern.LastIndexOf('*');

            _hasEmailAddress = pattern.Length > 0;
            _emailAddress = first != -1 && last != -1
                ? new FormattedText(pattern, new[] { new TextEntity(first, last - first + 1, new TextEntityTypeSpoiler()) })
                : pattern.AsFormattedText();

            RaisePropertyChanged(nameof(HasEmailAddress));
            RaisePropertyChanged(nameof(EmailAddressPattern));
        }

        private IReadOnlyList<SettingsPrivacyRule> Rules => IsPremiumAvailable ? _rules : _basicRules;

        private IReadOnlyList<string> AccountTtlTitles => _accountTtlTitles;

        private int _accountTtl = _accountTtlDays[2];
        private int AccountTtl
        {
            get => Array.IndexOf(_accountTtlDays, _accountTtl);
            set
            {
                if (value >= 0 && value < _accountTtlDays.Length && _accountTtl != _accountTtlDays[value])
                {
                    ClientService.Send(new SetAccountTtl(new AccountTtl(_accountTtl = _accountTtlDays[value])));
                    RaisePropertyChanged();
                }
            }
        }

        // TDLib may answer any number of days, which shows as the nearest choice.
        private void SetAccountTtl(int days)
        {
            var nearest = _accountTtlDays[2];

            if (days != 0)
            {
                var distance = int.MaxValue;

                foreach (var choice in _accountTtlDays)
                {
                    var abs = Math.Abs(days - choice);
                    if (abs < distance)
                    {
                        distance = abs;
                        nearest = choice;
                    }
                }
            }

            _accountTtl = nearest;
            RaisePropertyChanged(nameof(AccountTtl));
        }

        private bool IsContactsSuggestEnabled
        {
            get => !ClientService.Options.DisableTopChats;
            set => SetSuggestContacts(value);
        }

        private bool IsSecretPreviewsEnabled
        {
            get => Settings.IsSecretPreviewsEnabled;
            set
            {
                Settings.IsSecretPreviewsEnabled = value;
                RaisePropertyChanged();
            }
        }

        private bool ShowsSensitiveContent => ClientService.Options.IgnoreSensitiveContentRestrictions
            || ClientService.Options.CanIgnoreSensitiveContentRestrictions;

        private bool IgnoreSensitiveContentRestrictions
        {
            get => ClientService.Options.IgnoreSensitiveContentRestrictions;
            set
            {
                if (ClientService.Options.CanIgnoreSensitiveContentRestrictions)
                {
                    ClientService.Options.IgnoreSensitiveContentRestrictions = value;
                    RaisePropertyChanged();
                }
            }
        }

        private static string OnOff(SettingState value) => value switch
        {
            SettingState.On => Strings.NotificationsOn,
            SettingState.Off => Strings.NotificationsOff,
            _ => string.Empty
        };

        #endregion

        #region Events

        private void OpenRule(int id)
        {
            NavigationService.Navigate(_rules[id].Page);
        }

        private async void SetSuggestContacts(bool value)
        {
            if (!value)
            {
                var confirm = await ShowPopupAsync(Strings.SuggestContactsAlert, Strings.AppName, Strings.MuteDisable, Strings.Cancel);
                if (confirm != ModalPopupResult.Primary)
                {
                    RaisePropertyChanged(nameof(IsContactsSuggestEnabled));
                    return;
                }
            }

            ClientService.Options.DisableTopChats = !value;
        }

        private void Passcode()
        {
            NavigationService.NavigateToPasscode();
        }

        private async void Passkeys()
        {
            if (_hasPasskeys is SettingState.On)
            {
                NavigationService.Navigate(typeof(SettingsPasskeysPage));
                return;
            }

            if (!PasskeyManager.IsSupported())
            {
                ShowPopup(Strings.PasskeyNotSupportedText, Strings.AppName, Strings.OK);
                return;
            }

            var confirm = await ShowPopupAsync(new SettingsPasskeysIntroPopup());
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await PasskeyManager.AddLoginAsync(Window, ClientService);
            if (response is Passkey passkey)
            {
                SetHasPasskeys(SettingState.On);
                NavigationService.Navigate(typeof(SettingsPasskeysPage));
                ShowToast(string.Format("**{0}**\n{1}", Strings.PasskeyAddedTitle, string.Format(Strings.PasskeyAddedText, passkey.Name)));
            }
            else if (response is Error { Code: not -2147023673 and not -2146893770 } error)
            {
                ShowToast(error);
            }
        }

        private async void Password()
        {
            var response = await ClientService.SendAsync(new GetPasswordState());
            if (response is not PasswordState passwordState)
            {
                return;
            }

            if (passwordState.HasPassword)
            {
                var popup = new SettingsPasswordConfirmPopup(ClientService, passwordState);

                var confirm = await ShowPopupAsync(popup);
                if (confirm == ModalPopupResult.Primary && !string.IsNullOrEmpty(popup.Password))
                {
                    NavigationService.Navigate(typeof(SettingsPasswordPage), popup.Password);
                }
                else if (popup.RecoveryEmailAddressCodeInfo != null)
                {
                    var emailCode = new SettingsPasswordEmailCodePopup(ClientService, popup.RecoveryEmailAddressCodeInfo, SettingsPasswordEmailCodeType.Recovery);

                    var result = await ShowPopupAsync(emailCode);
                    if (result == ModalPopupResult.Primary)
                    {
                        ShowPopup(new SettingsPasswordDonePopup());
                    }
                }
            }
            else if (passwordState.RecoveryEmailAddressCodeInfo != null)
            {
                var emailCode = new SettingsPasswordEmailCodePopup(ClientService, passwordState.RecoveryEmailAddressCodeInfo, SettingsPasswordEmailCodeType.Continue);

                var result = await ShowPopupAsync(emailCode);
                if (result == ModalPopupResult.Primary)
                {
                    ShowPopup(new SettingsPasswordDonePopup());
                }
            }
            else
            {
                passwordState = await NavigationService.NavigateToPasswordSetupAsync();
            }

            SetHasPassword(passwordState == null
                ? SettingState.Unknown
                : passwordState.HasPassword ? SettingState.On : SettingState.Off);
        }

        private void OpenAutoDelete()
        {
            NavigationService.Navigate(typeof(SettingsAutoDeletePage));
        }

        private async void ChangeEmail()
        {
            var response = await ClientService.SendAsync(new GetPasswordState());
            if (response is not PasswordState passwordState || passwordState.LoginEmailAddressPattern.Length == 0)
            {
                SetEmailAddress(string.Empty);
                return;
            }

            var block = new FormattedTextBlock
            {
                IsTextSelectionEnabled = false,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                FontSize = 20,
                AutoFontSize = false
            };

            block.SetText(ClientService, _emailAddress);

            var popup = new MessagePopup
            {
                Title = block,
                Message = Strings.EmailLoginChangeMessage,
                PrimaryButtonText = Strings.ChangeEmail,
                SecondaryButtonText = Strings.Cancel
            };

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var address = new SettingsLoginEmailAddressPopup(ClientService);

            var coconfirm = await ShowPopupAsync(address);
            if (coconfirm == ModalPopupResult.Primary)
            {
                ShowPopup(new SettingsLoginEmailCodePopup(ClientService, address.CodeInfo));
            }
        }

        private void ArchiveSettings()
        {
            ShowPopup(new SettingsArchivePopup(ClientService));
        }

        private async void ClearPayments()
        {
            var popup = new ClearPaymentsPopup();

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            if (popup.Shipping)
            {
                ClientService.Send(new DeleteSavedOrderInfo());
            }

            if (popup.Payment)
            {
                ClientService.Send(new DeleteSavedCredentials());
            }
        }

        private void OpenWebSessions()
        {
            NavigationService.Navigate(typeof(SettingsWebSessionsPage));
        }

        private void OpenBlockedUsers()
        {
            NavigationService.Navigate(typeof(SettingsBlockedChatsPage));
        }

        #endregion

        protected override void OnOpened()
        {
            foreach (var rule in _rules)
            {
                rule.Source.PropertyChanged += OnRuleChanged;
            }
        }

        protected override void OnClosing()
        {
            foreach (var rule in _rules)
            {
                rule.Source.PropertyChanged -= OnRuleChanged;
            }
        }

        // The rules' badges arrive after the page has opened.
        private void OnRuleChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingsPrivacyRule.Badge))
            {
                Update(nameof(Rules));
            }
        }

        // What to clear, both chosen at first; clearing needs one.
        private sealed partial class ClearPaymentsPopup : ModalPopup
        {
            private readonly CheckBox _shipping = new() { Content = Strings.PrivacyClearShipping, IsChecked = true };
            private readonly CheckBox _payment = new() { Content = Strings.PrivacyClearPayment, IsChecked = true };

            public ClearPaymentsPopup()
            {
                var stack = new StackPanel();
                stack.Children.Add(_shipping);
                stack.Children.Add(_payment);

                _shipping.Checked += OnToggled;
                _shipping.Unchecked += OnToggled;
                _payment.Checked += OnToggled;
                _payment.Unchecked += OnToggled;

                Title = Strings.PrivacyPayments;
                Content = stack;
                Padding = new Thickness(24, 24, 24, 18);
                PrimaryButtonText = Strings.ClearButton;
                SecondaryButtonText = Strings.Cancel;
            }

            public bool Shipping => _shipping.IsChecked == true;

            public bool Payment => _payment.IsChecked == true;

            private void OnToggled(object sender, RoutedEventArgs e)
            {
                IsPrimaryButtonEnabled = Shipping || Payment;
            }
        }
    }
}
