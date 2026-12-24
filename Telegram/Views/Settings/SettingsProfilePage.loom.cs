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
using Telegram.Views.Business;
using Telegram.Views.Settings.Popups;
using Telegram.Views.Settings.Privacy;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsProfilePage : LoomHostedPage
    {
        public SettingsProfilePage()
        {
            Title = Strings.AccountSettings;
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            UseAction(Strings.Save);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsProfileView>();
    }

    [LoomPage("SettingsProfilePage.loom")]
    public sealed partial class SettingsProfileView : LoomPageBase, IHandle
    {
        private User? _user;
        private UserFullInfo? _fullInfo;

        private string _firstName = string.Empty;
        private string _lastName = string.Empty;
        private string _bio = string.Empty;

        // What TDLib has, to tell what the user has typed from it.
        private string _originalFirstName = string.Empty;
        private string _originalLastName = string.Empty;
        private string _originalBio = string.Empty;

        private readonly IReadOnlyList<LoomSpan> _bioInfo = LoomMarkdown.Spans(Strings.EditProfileBioInfo, "privacy");
        private IReadOnlyList<LoomSpan> _birthdateInfo = LoomMarkdown.Spans(Strings.EditProfileBirthdayInfo, "privacy");

        private bool _saving;

        public SettingsProfileView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        private long UserId => _user?.Id ?? 0;

        private string FirstName
        {
            get => _firstName;
            set
            {
                if (Set(ref _firstName, value))
                {
                    ShowSave();
                }
            }
        }

        private string LastName
        {
            get => _lastName;
            set
            {
                if (Set(ref _lastName, value))
                {
                    ShowSave();
                }
            }
        }

        // The field wraps, so a pasted text brings its line breaks, which a bio can't have.
        private string Bio
        {
            get => _bio;
            set
            {
                _bio = value.Replace('\n', ' ');
                RaisePropertyChanged();
                ShowSave();
            }
        }

        private int BioMaxLength => (int)ClientService.Options.BioLengthMax;

        private IReadOnlyList<LoomSpan> BioInfo => _bioInfo;

        private string PhoneNumber => AppSettings.Diagnostics.HidePhoneNumber
            ? "+42 --- --- ----"
            : Common.PhoneNumber.Format(_user?.PhoneNumber ?? string.Empty);

        private string Username => _user != null && _user.HasActiveUsername(out string username)
            ? username
            : Strings.UsernameEmpty;

        private bool HasColor => IsPremiumAvailable;

        private IReadOnlyList<string> NameColors => _user != null
            ? LoomColors.OfName(ClientService, _user.AccentColorId)
            : Array.Empty<string>();

        private IReadOnlyList<string> ProfileColors => _user != null
            ? LoomColors.OfProfile(ClientService, _user.ProfileAccentColorId)
            : Array.Empty<string>();

        // Empty until the full info is known.
        private string Birthdate => _fullInfo == null
            ? string.Empty
            : _fullInfo.Birthdate != null
            ? Converters.Formatter.Birthdate(_fullInfo.Birthdate)
            : Strings.EditProfileBirthdayAdd;

        private bool HasBirthdate => _fullInfo?.Birthdate != null;

        private IReadOnlyList<LoomSpan> BirthdateInfo => _birthdateInfo;

        private string PersonalChannel => _fullInfo == null
            ? string.Empty
            : ClientService.TryGetChat(_fullInfo.PersonalChatId, out Chat personalChat)
            ? personalChat.Title
            : Strings.EditProfileChannelAdd;

        // The host's button is there from the start, and can't be pressed while there is nothing valid to save.
        private void ShowSave()
        {
            Host?.ShowAction(true, CanSave);
        }

        private bool CanSave => !_saving
            && _fullInfo != null
            && _firstName.Length > 0;

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            ShowSave();

            if (ClientService.TryGetUser(ClientService.Options.MyId, out User user))
            {
                ReadUser(user);

                if (ClientService.TryGetUserFull(user.Id, out UserFullInfo fullInfo))
                {
                    ReadFullInfo(fullInfo);
                }
                else
                {
                    ClientService.Send(new GetUserFullInfo(user.Id));
                }
            }

            var response = await ClientService.SendAsync(new GetUserPrivacySettingRules(new UserPrivacySettingShowBirthdate()));
            if (response is UserPrivacySettingRules rules)
            {
                var contactsOnly = rules.Rules.Count > 0 && rules.Rules[0] is UserPrivacySettingRuleAllowContacts;

                _birthdateInfo = LoomMarkdown.Spans(contactsOnly
                    ? Strings.EditProfileBirthdayInfoContacts
                    : Strings.EditProfileBirthdayInfo, "privacy");
                RaisePropertyChanged(nameof(BirthdateInfo));
            }
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateUser>(this, Handle)
                .Subscribe<UpdateUserFullInfo>(Handle);
        }

        public void Handle(UpdateUser update)
        {
            if (update.User.Id == ClientService.Options.MyId)
            {
                BeginOnUIThread(() => ReadUser(update.User));
            }
        }

        public void Handle(UpdateUserFullInfo update)
        {
            if (update.UserId == ClientService.Options.MyId)
            {
                BeginOnUIThread(() => ReadFullInfo(update.UserFullInfo));
            }
        }

        // The user updates for many reasons, a new photo set from here included, and none is to undo
        // what was typed and not saved yet.
        private void ReadUser(User user)
        {
            if (_firstName == _originalFirstName)
            {
                _firstName = user.FirstName;
                RaisePropertyChanged(nameof(FirstName));
            }

            if (_lastName == _originalLastName)
            {
                _lastName = user.LastName;
                RaisePropertyChanged(nameof(LastName));
            }

            _user = user;
            _originalFirstName = user.FirstName;
            _originalLastName = user.LastName;

            RaisePropertyChanged(nameof(UserId));
            RaisePropertyChanged(nameof(PhoneNumber));
            RaisePropertyChanged(nameof(Username));
            RaisePropertyChanged(nameof(HasColor));
            RaisePropertyChanged(nameof(NameColors));
            RaisePropertyChanged(nameof(ProfileColors));
            ShowSave();
        }

        private void ReadFullInfo(UserFullInfo fullInfo)
        {
            var bio = fullInfo.Bio?.Text ?? string.Empty;

            if (_bio == _originalBio)
            {
                _bio = bio;
                RaisePropertyChanged(nameof(Bio));
            }

            _fullInfo = fullInfo;
            _originalBio = bio;

            RaisePropertyChanged(nameof(Birthdate));
            RaisePropertyChanged(nameof(HasBirthdate));
            RaisePropertyChanged(nameof(PersonalChannel));
            ShowSave();
        }

        protected override async void OnAction()
        {
            if (!CanSave)
            {
                return;
            }

            _saving = true;
            ShowSave();

            var error = await SaveAsync();

            _saving = false;
            ShowSave();

            if (error != null)
            {
                ShowToast(error);
            }
            else
            {
                GoBack();
            }
        }

        private async Task<Error?> SaveAsync()
        {
            // Read before the first request, whose update brings the originals up to date.
            var bio = _bio != _originalBio ? _bio : null;

            if (_firstName != _originalFirstName || _lastName != _originalLastName)
            {
                var response = await ClientService.SendAsync(new SetName(_firstName, _lastName));
                if (response is Error error)
                {
                    return error;
                }
            }

            if (bio != null)
            {
                var response = await ClientService.SendAsync(new SetBio(bio));
                if (response is Error error)
                {
                    return error;
                }
            }

            return null;
        }

        private void SetPhoto()
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ChoosePhoto, Strings.ChoosePhotoOrVideo, Icons.Image);
            flyout.CreateFlyoutItem(CreatePhoto, Strings.StickersName, Icons.Sticker);

            ShowMenuUnder(flyout, "photo"u8);
        }

        private async void ChoosePhoto()
        {
            await Session.Resolve<IProfilePhotoService>().SetPhotoAsync(NavigationService, null);
        }

        private async void CreatePhoto()
        {
            await Session.Resolve<IProfilePhotoService>().CreatePhotoAsync(NavigationService, null);
        }

        private void OpenBioPrivacy()
        {
            NavigationService.Navigate(typeof(SettingsPrivacyShowBioPage));
        }

        private void OpenBirthdatePrivacy()
        {
            NavigationService.Navigate(typeof(SettingsPrivacyShowBirthdatePage));
        }

        private void ChangePhoneNumber()
        {
            ShowPopup(new ChangePhoneNumberPopup());
        }

        private void ChangeUsername()
        {
            ShowPopup(new SettingsUsernamePopup());
        }

        private void ChangeProfileColor()
        {
            NavigationService.Navigate(typeof(SettingsProfileColorPage));
        }

        private async void ChangeBirthdate()
        {
            if (_fullInfo == null)
            {
                return;
            }

            var popup = new SettingsBirthdatePopup(_fullInfo.Birthdate);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                SetBirthdate(popup.Value);
            }
        }

        private void RemoveBirthdate()
        {
            SetBirthdate(null);
        }

        private async void SetBirthdate(Birthdate? birthdate)
        {
            var response = await ClientService.SendAsync(new SetBirthdate(birthdate));
            if (response is Error error)
            {
                ShowToast(error);
            }
        }

        private async void ChangePersonalChannel()
        {
            var popup = new SettingsPersonalChatPopup(ClientService);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                ClientService.Send(new SetPersonalChat(popup.SelectedChatId));

                if (popup.SelectedChatId != 0)
                {
                    ShowToast(Strings.EditProfileChannelSet, ToastPopupIcon.Success);
                }
            }
        }

        private void ChangeHours()
        {
            NavigationService.Navigate(IsPremium ? typeof(BusinessHoursPage) : typeof(BusinessPage));
        }

        private void ChangeLocation()
        {
            NavigationService.Navigate(IsPremium ? typeof(BusinessLocationPage) : typeof(BusinessPage));
        }

        private void ChangeAutomation()
        {
            NavigationService.Navigate(IsPremium ? typeof(BusinessBotsPage) : typeof(BusinessPage));
        }

        private void LogOut()
        {
            ShowPopup(new LogOutPopup());
        }
    }
}
