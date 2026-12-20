//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings;
using Telegram.Views.Popups;
using Telegram.Views.Settings.Privacy;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings.Privacy
{
    // One host per rule, because navigation, settings search and the profile open each rule by its page type.
    public abstract partial class SettingsPrivacyRulesPage : LoomHostedPage
    {
        private readonly UserPrivacySetting _setting;

        protected SettingsPrivacyRulesPage(string title, UserPrivacySetting setting)
        {
            _setting = setting;

            Title = title;
            UseAction(Strings.Done);
        }

        protected sealed override LoomView CreateView(ISession session) => session.Resolve<SettingsPrivacyRulesView>().Use(_setting);
    }

    public sealed partial class SettingsPrivacyShowBioPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyShowBioPage()
            : base(Strings.PrivacyBio, new UserPrivacySettingShowBio())
        {
        }
    }

    public sealed partial class SettingsPrivacyShowProfileAudioPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyShowProfileAudioPage()
            : base(Strings.PrivacyMusic, new UserPrivacySettingShowProfileAudio())
        {
        }
    }

    public sealed partial class SettingsPrivacyAllowChatInvitesPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyAllowChatInvitesPage()
            : base(Strings.PrivacyInvites, new UserPrivacySettingAllowChatInvites())
        {
        }
    }

    public sealed partial class SettingsPrivacyAllowCallsPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyAllowCallsPage()
            : base(Strings.Calls, new UserPrivacySettingAllowCalls())
        {
        }
    }

    public sealed partial class SettingsPrivacyAllowP2PCallsPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyAllowP2PCallsPage()
            : base(Strings.PrivacyP2P, new UserPrivacySettingAllowPeerToPeerCalls())
        {
        }
    }

    [LoomPage("SettingsPrivacyRulesPage.loom")]
    public sealed partial class SettingsPrivacyRulesView : LoomPageBase<SettingsPrivacyRulesView>, IHandle
    {
        private UserPrivacySetting _setting;

        // The rules as TDLib last gave them, to tell whether there is anything to save.
        private UserPrivacySettingRules _cached;
        private PrivacyRules _rules = new();

        private string _allowedBadge = string.Empty;
        private string _restrictedBadge = string.Empty;
        private string _peerToPeerBadge = string.Empty;

        private bool _completed;

        public SettingsPrivacyRulesView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        internal SettingsPrivacyRulesView Use(UserPrivacySetting setting)
        {
            _setting = setting;
            return this;
        }

        #region States

        private string Header => _setting switch
        {
            UserPrivacySettingShowBio => "PrivacyBioTitle",
            UserPrivacySettingShowProfileAudio => "PrivacyMusicTitle",
            UserPrivacySettingAllowChatInvites => "WhoCanAddMe",
            UserPrivacySettingAllowCalls => "WhoCanCallMe",
            UserPrivacySettingAllowPeerToPeerCalls => "P2PEnabledWith",
            _ => string.Empty
        };

        private string Footer => _setting switch
        {
            UserPrivacySettingShowBio => "PrivacyBioInfo",
            UserPrivacySettingShowProfileAudio => "PrivacyMusicInfo",
            UserPrivacySettingAllowChatInvites => "WhoCanAddMeInfo",
            UserPrivacySettingAllowCalls => "WhoCanCallMeInfo",
            UserPrivacySettingAllowPeerToPeerCalls => "PrivacyCallsP2PHelp",
            _ => string.Empty
        };

        private string ExceptionsFooter => _setting switch
        {
            UserPrivacySettingShowBio => "PrivacyBioInfo3",
            UserPrivacySettingShowProfileAudio => "PrivacyMusicInfo3",
            UserPrivacySettingAllowChatInvites => "CustomShareInfo",
            UserPrivacySettingAllowCalls => "CustomCallInfo",
            UserPrivacySettingAllowPeerToPeerCalls => "CustomP2PInfo",
            _ => string.Empty
        };

        // What the profile shows is shared with people; what they do to you is allowed.
        private bool IsShared => _setting is UserPrivacySettingShowBio or UserPrivacySettingShowProfileAudio;

        private string AlwaysTitle => IsShared ? "AlwaysShareWith" : "AlwaysAllow";

        private string NeverTitle => IsShared ? "NeverShareWith" : "NeverAllow";

        private PrivacyValue SelectedItem
        {
            get => _rules.Value;
            set
            {
                if (_rules.Value != value)
                {
                    _rules.Value = value;
                    RaisePropertyChanged();
                    ShowDone();
                }
            }
        }

        private string AllowedBadge => _allowedBadge;

        private string RestrictedBadge => _restrictedBadge;

        private bool HasPeerToPeer => _setting is UserPrivacySettingAllowCalls;

        private string PeerToPeerBadge => _peerToPeerBadge;

        #endregion

        private bool HasChanged => _cached != null && !_cached.AreTheSame(_rules.Write(_setting));

        private void ShowDone()
        {
            Host?.ShowAction(HasChanged);
        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            var response = await ClientService.SendAsync(new GetUserPrivacySettingRules(_setting));
            if (response is UserPrivacySettingRules rules)
            {
                var read = PrivacyRules.Read(ClientService, rules);
                BeginOnUIThread(() => SetRules(rules, read));
            }

            if (HasPeerToPeer)
            {
                var peerToPeer = await ClientService.SendAsync(new GetUserPrivacySettingRules(new UserPrivacySettingAllowPeerToPeerCalls()));
                if (peerToPeer is UserPrivacySettingRules peerToPeerRules)
                {
                    var badge = PrivacyRules.Read(ClientService, peerToPeerRules).Badge;
                    BeginOnUIThread(() => SetPeerToPeerBadge(badge));
                }
            }
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateUserPrivacySettingRules>(this, Handle);
        }

        // From TDLib's thread.
        private void Handle(UpdateUserPrivacySettingRules update)
        {
            if (update.Setting.TypeEquals(_setting))
            {
                var read = PrivacyRules.Read(ClientService, update.Rules);
                BeginOnUIThread(() => SetRules(update.Rules, read));
            }
            else if (HasPeerToPeer && update.Setting is UserPrivacySettingAllowPeerToPeerCalls)
            {
                var badge = PrivacyRules.Read(ClientService, update.Rules).Badge;
                BeginOnUIThread(() => SetPeerToPeerBadge(badge));
            }
        }

        private void SetRules(UserPrivacySettingRules rules, PrivacyRules read)
        {
            _cached = rules;
            _rules = read;
            _allowedBadge = read.AllowedBadge(ClientService);
            _restrictedBadge = read.RestrictedBadge(ClientService);

            RaisePropertyChanged(nameof(SelectedItem));
            RaisePropertyChanged(nameof(AllowedBadge));
            RaisePropertyChanged(nameof(RestrictedBadge));
            ShowDone();
        }

        private void SetPeerToPeerBadge(string badge)
        {
            _peerToPeerBadge = badge;
            RaisePropertyChanged(nameof(PeerToPeerBadge));
        }

        // Asks to apply or discard unsaved changes, and cancels the navigation meanwhile.
        public override async void NavigatingFrom(NavigatingEventArgs args)
        {
            if (!_completed && HasChanged)
            {
                args.Cancel = true;

                var confirm = await ShowPopupAsync(Strings.PrivacySettingsChangedAlert, Strings.UnsavedChanges, Strings.ApplyTheme, Strings.PassportDiscard);
                if (confirm == ModalPopupResult.Primary)
                {
                    Continue(args);
                }
                else if (confirm == ModalPopupResult.Secondary)
                {
                    _completed = true;
                    NavigationService.GoBack(args);
                }
            }
        }

        protected override void OnAction()
        {
            Continue(null);
        }

        private async void Continue(NavigatingEventArgs args)
        {
            var response = await ClientService.SendAsync(new SetUserPrivacySettingRules(_setting, _rules.Write(_setting)));
            if (response is Ok)
            {
                _completed = true;
                NavigationService.GoBack(args);
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }
        }

        #region Events

        private async void Always()
        {
            var picked = await PickExceptionsAsync(Session, NavigationService, XamlRoot, ClientService, _setting, _rules, true);
            if (picked)
            {
                _allowedBadge = _rules.AllowedBadge(ClientService);
                RaisePropertyChanged(nameof(AllowedBadge));
                ShowDone();
            }
        }

        private async void Never()
        {
            var picked = await PickExceptionsAsync(Session, NavigationService, XamlRoot, ClientService, _setting, _rules, false);
            if (picked)
            {
                _restrictedBadge = _rules.RestrictedBadge(ClientService);
                RaisePropertyChanged(nameof(RestrictedBadge));
                ShowDone();
            }
        }

        private void Unlock()
        {
            if (IsPremiumAvailable && !IsPremium)
            {
                ToastPopup.ShowOptionPromo(NavigationService);
            }
        }

        private void OpenPeerToPeer()
        {
            NavigationService.Navigate(typeof(SettingsPrivacyAllowP2PCallsPage));
        }

        #endregion

        // Picks who the rule always or never applies to, into rules; false when cancelled.
        internal static async Task<bool> PickExceptionsAsync(ISession session, INavigationService navigationService, XamlRoot xamlRoot, IClientService clientService, UserPrivacySetting setting, PrivacyRules rules, bool allowed)
        {
            var userIds = allowed ? rules.AllowedUsers?.UserIds : rules.RestrictedUsers?.UserIds;
            var chatIds = allowed ? rules.AllowedChatMembers?.ChatIds : rules.RestrictedChatMembers?.ChatIds;

            if (userIds == null || chatIds == null)
            {
                return false;
            }

            var chats = new MutableVector<long>();
            var users = new MutableVector<long>();

            foreach (var id in userIds)
            {
                var response = await clientService.SendAsync(new CreatePrivateChat(id, true));
                if (response is Chat chat)
                {
                    chats.Add(chat.Id);
                }
            }

            foreach (var id in chatIds)
            {
                chats.Add(id);
            }

            var popup = new ChooseChatsPopup();
            popup.Legacy(session);
            popup.PrimaryButtonText = Strings.OK;
            popup.ViewModel.NavigationService = navigationService;
            popup.ViewModel.AllowEmptySelection = true;

            // Premium users can be invited even where nobody else can; gifts can come from bots or not.
            var premium = allowed && setting is UserPrivacySettingAllowChatInvites && rules.Value != PrivacyValue.AllowAll;
            var bots = setting is UserPrivacySettingAutosaveGifts && rules.Value == (allowed ? PrivacyValue.DisallowAll : PrivacyValue.AllowAll);

            KindToggle toggle = null;

            if (premium)
            {
                toggle = new KindToggle(new ProfilePictureSourceText(Icons.Premium16, true, Color.FromArgb(0xFF, 0x97, 0x6F, 0xFF), Color.FromArgb(0xFF, 0xE4, 0x6A, 0xCE), ProfilePictureShape.Superellipse), Strings.PrivacyPremium, rules.AllowedPremium);
            }
            else if (bots)
            {
                toggle = new KindToggle(ProfilePictureSourceText.GetGlyph(Icons.BotFilled, shape: ProfilePictureShape.Superellipse), Strings.PrivacyMiniapps, allowed ? rules.AllowedBots : rules.RestrictedBots);
            }

            if (toggle != null)
            {
                popup.Header = toggle.Button;
            }

            popup.ViewModel.Title = setting switch
            {
                UserPrivacySettingShowStatus => allowed ? Strings.AlwaysShareWithTitle : Strings.NeverShareWithTitle,
                UserPrivacySettingAllowUnpaidMessages when allowed => Strings.PrivateMessagesExceptions,
                _ => allowed ? Strings.AlwaysAllow : Strings.NeverAllow
            };

            var confirm = await popup.PickAsync(xamlRoot, chats, ChooseChatsOptions.Privacy);
            if (confirm != ModalPopupResult.Primary)
            {
                return false;
            }

            chats.Clear();
            users.Clear();

            foreach (var chat in popup.ViewModel.SelectedItems)
            {
                if (chat.Type is ChatTypePrivate privata)
                {
                    users.Add(privata.UserId);
                }
                else
                {
                    chats.Add(chat.Id);
                }
            }

            if (allowed)
            {
                rules.AllowedPremium = premium && toggle.Value;
                rules.AllowedBots = bots && toggle.Value;
                rules.AllowedUsers = new UserPrivacySettingRuleAllowUsers(users);
                rules.AllowedChatMembers = new UserPrivacySettingRuleAllowChatMembers(chats);
            }
            else
            {
                rules.RestrictedBots = bots && toggle.Value;
                rules.RestrictedUsers = new UserPrivacySettingRuleRestrictUsers(users);
                rules.RestrictedChatMembers = new UserPrivacySettingRuleRestrictChatMembers(chats);
            }

            return true;
        }

        // The row above the chats that adds a whole kind of user, Premium users or bots, rather than chosen ones.
        private sealed class KindToggle
        {
            private readonly ChatShareCell _cell;

            public KindToggle(ProfilePictureSource photo, string title, bool value)
            {
                Value = value;

                _cell = new ChatShareCell
                {
                    PhotoSource = photo,
                    Title = title,
                    SelectionStroke = BootStrapper.Current.Resources["ContentDialogTopOverlaySolid"] as SolidColorBrush,
                    Stroke = BootStrapper.Current.Resources["ChatLastMessageStateBrush"] as SolidColorBrush,
                    Padding = new Thickness(12, 6, 12, 6),
                    CornerRadius = new CornerRadius(4)
                };

                _cell.UpdateState(value, false, false);

                Button = new Button
                {
                    Style = BootStrapper.Current.Resources["ListEmptyButtonStyle"] as Style,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(12, 0, 12, 0),
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Colors.Transparent),
                    Content = _cell
                };

                Button.Click += OnClick;
            }

            public Button Button { get; }

            public bool Value { get; private set; }

            private void OnClick(object sender, RoutedEventArgs e)
            {
                Value = !Value;
                _cell.UpdateState(Value, true, false);
            }
        }
    }
}

namespace Telegram.ViewModels.Settings
{
    public partial class SettingsPrivacyViewModelBase : MultiViewModelBase, IHandle
    {
        private readonly UserPrivacySetting _inputKey;

        private UserPrivacySettingRules _cached;

        public SettingsPrivacyViewModelBase(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, UserPrivacySetting inputKey)
            : base(clientService, settingsService, aggregator)
        {
            _inputKey = inputKey;
        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            var response = await ClientService.SendAsync(new GetUserPrivacySettingRules(_inputKey));
            if (response is UserPrivacySettingRules rules)
            {
                UpdatePrivacyImpl(rules);
            }
        }

        public override async void NavigatingFrom(NavigatingEventArgs args)
        {
            if (!_completed && HasChanged)
            {
                args.Cancel = true;

                var confirm = await ShowPopupAsync(Strings.PrivacySettingsChangedAlert, Strings.UnsavedChanges, Strings.ApplyTheme, Strings.PassportDiscard);
                if (confirm == ModalPopupResult.Primary)
                {
                    ContinueImpl(args);
                }
                else if (confirm == ModalPopupResult.Secondary)
                {
                    _completed = true;
                    NavigationService.GoBack(args);
                }
            }
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateUserPrivacySettingRules>(this, Handle);
        }

        public void Handle(UpdateUserPrivacySettingRules update)
        {
            if (update.Setting.TypeEquals(_inputKey))
            {
                UpdatePrivacyImpl(update.Rules);
            }
        }

        private void UpdatePrivacyImpl(UserPrivacySettingRules rules)
        {
            var read = PrivacyRules.Read(ClientService, rules);

            BeginOnUIThread(() =>
            {
                _cached = rules;
                _rules = read;

                RaisePropertyChanged(nameof(SelectedItem));
                RaisePropertyChanged(nameof(HasChanged));

                Badge = read.Badge;
                AllowedBadge = read.AllowedBadge(ClientService);
                RestrictedBadge = read.RestrictedBadge(ClientService);
            });
        }

        private string _badge;
        public string Badge
        {
            get => _badge;
            set => Set(ref _badge, value);
        }

        private PrivacyRules _rules = new();

        public PrivacyValue SelectedItem
        {
            get => _rules.Value;
            set
            {
                if (_rules.Value != value)
                {
                    _rules.Value = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(HasChanged));
                }
            }
        }

        private string _allowedBadge;
        public string AllowedBadge
        {
            get => _allowedBadge;
            set => Invalidate(ref _allowedBadge, value);
        }

        private string _restrictedBadge;
        public string RestrictedBadge
        {
            get => _restrictedBadge;
            set => Invalidate(ref _restrictedBadge, value);
        }

        protected bool _completed;
        public virtual bool HasChanged => _cached != null && !_cached.AreTheSame(_rules.Write(_inputKey));

        protected bool Invalidate<T>(ref T storage, T value, [CallerMemberName] string propertyName = null)
        {
            if (Set(ref storage, value, propertyName))
            {
                RaisePropertyChanged(nameof(HasChanged));
                return true;
            }

            return false;
        }

        public async void Always()
        {
            var picked = await SettingsPrivacyRulesView.PickExceptionsAsync(Session, NavigationService, XamlRoot, ClientService, _inputKey, _rules, true);
            if (picked)
            {
                AllowedBadge = _rules.AllowedBadge(ClientService);
            }
        }

        public async void Never()
        {
            var picked = await SettingsPrivacyRulesView.PickExceptionsAsync(Session, NavigationService, XamlRoot, ClientService, _inputKey, _rules, false);
            if (picked)
            {
                RestrictedBadge = _rules.RestrictedBadge(ClientService);
            }
        }

        public void Continue()
        {
            ContinueImpl(null);
        }

        protected virtual async void ContinueImpl(NavigatingEventArgs args)
        {
            var response = await SendAsync();
            if (response is Ok)
            {
                _completed = true;
                NavigationService.GoBack(args);
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }
        }

        public Task<Object> SendAsync()
        {
            return ClientService.SendAsync(new SetUserPrivacySettingRules(_inputKey, _rules.Write(_inputKey)));
        }
    }

    public enum PrivacyValue
    {
        AllowAll,
        AllowContacts,
        DisallowAll
    }
}
