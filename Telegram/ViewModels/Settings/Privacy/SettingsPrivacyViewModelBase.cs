//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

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
using Telegram.Views.Popups;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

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
            if (_rules.AllowedUsers == null ||
                _rules.AllowedChatMembers == null)
            {
                return;
            }

            var chats = new MutableVector<long>();
            var users = new MutableVector<long>();

            foreach (var id in _rules.AllowedUsers.UserIds)
            {
                var chat = await ClientService.SendAsync(new CreatePrivateChat(id, true)) as Chat;
                if (chat != null)
                {
                    chats.Add(chat.Id);
                }
            }

            foreach (var id in _rules.AllowedChatMembers.ChatIds)
            {
                chats.Add(id);
            }

            var popup = new ChooseChatsPopup();
            popup.Legacy(Session);
            popup.PrimaryButtonText = Strings.OK;
            popup.ViewModel.NavigationService = NavigationService;
            popup.ViewModel.AllowEmptySelection = true;

            var allowedPremium = false;
            var allowedBots = false;

            if (_inputKey is UserPrivacySettingAllowChatInvites && SelectedItem != PrivacyValue.AllowAll)
            {
                var cell = new ChatShareCell
                {
                    PhotoSource = new ProfilePictureSourceText(Icons.Premium16, true, Color.FromArgb(0xFF, 0x97, 0x6F, 0xFF), Color.FromArgb(0xFF, 0xE4, 0x6A, 0xCE), ProfilePictureShape.Superellipse),
                    Title = Strings.PrivacyPremium,
                    SelectionStroke = BootStrapper.Current.Resources["ContentDialogTopOverlaySolid"] as SolidColorBrush,
                    Stroke = BootStrapper.Current.Resources["ChatLastMessageStateBrush"] as SolidColorBrush,
                    Padding = new Thickness(12, 6, 12, 6),
                    CornerRadius = new CornerRadius(4)
                };

                allowedPremium = _rules.AllowedPremium;
                cell.UpdateState(allowedPremium, false, false);

                var button = new Button
                {
                    Style = BootStrapper.Current.Resources["ListEmptyButtonStyle"] as Style,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(12, 0, 12, 0),
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Colors.Transparent),
                    Content = cell
                };

                button.Click += (s, args) =>
                {
                    allowedPremium = !allowedPremium;
                    cell.UpdateState(allowedPremium, true, false);
                };

                popup.Header = button;
            }
            else if (_inputKey is UserPrivacySettingAutosaveGifts && SelectedItem == PrivacyValue.DisallowAll)
            {
                var cell = new ChatShareCell
                {
                    PhotoSource = ProfilePictureSourceText.GetGlyph(Icons.BotFilled, shape: ProfilePictureShape.Superellipse),
                    Title = Strings.PrivacyMiniapps,
                    SelectionStroke = BootStrapper.Current.Resources["ContentDialogTopOverlaySolid"] as SolidColorBrush,
                    Stroke = BootStrapper.Current.Resources["ChatLastMessageStateBrush"] as SolidColorBrush,
                    Padding = new Thickness(12, 6, 12, 6),
                    CornerRadius = new CornerRadius(4)
                };

                allowedBots = _rules.AllowedBots;
                cell.UpdateState(allowedBots, false, false);

                var button = new Button
                {
                    Style = BootStrapper.Current.Resources["ListEmptyButtonStyle"] as Style,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(12, 0, 12, 0),
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Colors.Transparent),
                    Content = cell
                };

                button.Click += (s, args) =>
                {
                    allowedBots = !allowedBots;
                    cell.UpdateState(allowedBots, true, false);
                };

                popup.Header = button;
            }

            switch (_inputKey)
            {
                case UserPrivacySettingAllowCalls:
                case UserPrivacySettingAllowPeerToPeerCalls:
                case UserPrivacySettingAllowChatInvites:
                case UserPrivacySettingShowProfilePhoto:
                case UserPrivacySettingShowLinkInForwardedMessages:
                default:
                    popup.ViewModel.Title = Strings.AlwaysAllow;
                    break;
                case UserPrivacySettingShowStatus:
                    popup.ViewModel.Title = Strings.AlwaysShareWithTitle;
                    break;
                case UserPrivacySettingAllowUnpaidMessages:
                    popup.ViewModel.Title = Strings.PrivateMessagesExceptions;
                    break;
            }

            var confirm = await popup.PickAsync(XamlRoot, chats, ChooseChatsOptions.Privacy);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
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

            _rules.AllowedPremium = allowedPremium;
            _rules.AllowedBots = allowedBots;
            _rules.AllowedUsers = new UserPrivacySettingRuleAllowUsers(users);
            _rules.AllowedChatMembers = new UserPrivacySettingRuleAllowChatMembers(chats);

            AllowedBadge = _rules.AllowedBadge(ClientService);
        }

        public async void Never()
        {
            if (_rules.RestrictedUsers == null ||
                _rules.RestrictedChatMembers == null)
            {
                return;
            }

            var chats = new MutableVector<long>();
            var users = new MutableVector<long>();

            foreach (var id in _rules.RestrictedUsers.UserIds)
            {
                var chat = await ClientService.SendAsync(new CreatePrivateChat(id, true)) as Chat;
                if (chat != null)
                {
                    chats.Add(chat.Id);
                }
            }

            foreach (var id in _rules.RestrictedChatMembers.ChatIds)
            {
                chats.Add(id);
            }

            var popup = new ChooseChatsPopup();
            popup.Legacy(Session);
            popup.PrimaryButtonText = Strings.OK;
            popup.ViewModel.NavigationService = NavigationService;
            popup.ViewModel.AllowEmptySelection = true;

            var restrictedBots = false;

            if (_inputKey is UserPrivacySettingAutosaveGifts && SelectedItem == PrivacyValue.AllowAll)
            {
                var cell = new ChatShareCell
                {
                    PhotoSource = ProfilePictureSourceText.GetGlyph(Icons.BotFilled, shape: ProfilePictureShape.Superellipse),
                    Title = Strings.PrivacyMiniapps,
                    SelectionStroke = BootStrapper.Current.Resources["ContentDialogTopOverlaySolid"] as SolidColorBrush,
                    Stroke = BootStrapper.Current.Resources["ChatLastMessageStateBrush"] as SolidColorBrush,
                    Padding = new Thickness(12, 6, 12, 6),
                    CornerRadius = new CornerRadius(4)
                };

                restrictedBots = _rules.RestrictedBots;
                cell.UpdateState(restrictedBots, false, false);

                var button = new Button
                {
                    Style = BootStrapper.Current.Resources["ListEmptyButtonStyle"] as Style,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(12, 0, 12, 0),
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Colors.Transparent),
                    Content = cell
                };

                button.Click += (s, args) =>
                {
                    restrictedBots = !restrictedBots;
                    cell.UpdateState(restrictedBots, true, false);
                };

                popup.Header = button;
            }

            switch (_inputKey)
            {
                case UserPrivacySettingAllowCalls:
                case UserPrivacySettingAllowPeerToPeerCalls:
                case UserPrivacySettingAllowChatInvites:
                case UserPrivacySettingShowProfilePhoto:
                case UserPrivacySettingShowLinkInForwardedMessages:
                default:
                    popup.ViewModel.Title = Strings.NeverAllow;
                    break;
                case UserPrivacySettingShowStatus:
                    popup.ViewModel.Title = Strings.NeverShareWithTitle;
                    break;
            }

            var confirm = await popup.PickAsync(XamlRoot, chats, ChooseChatsOptions.Privacy);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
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

            _rules.RestrictedBots = restrictedBots;
            _rules.RestrictedUsers = new UserPrivacySettingRuleRestrictUsers(users);
            _rules.RestrictedChatMembers = new UserPrivacySettingRuleRestrictChatMembers(chats);

            RestrictedBadge = _rules.RestrictedBadge(ClientService);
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
