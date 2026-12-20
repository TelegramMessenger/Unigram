//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings;
using Telegram.Views.Popups;
using Telegram.Views.Settings.Popups;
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

    public sealed partial class SettingsPrivacyShowStatusPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyShowStatusPage()
            : base(Strings.PrivacyLastSeen, new UserPrivacySettingShowStatus())
        {
        }
    }

    public sealed partial class SettingsPrivacyAutosaveGiftsPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyAutosaveGiftsPage()
            : base(Strings.PrivacyGifts, new UserPrivacySettingAutosaveGifts())
        {
        }
    }

    public sealed partial class SettingsPrivacyShowBirthdatePage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyShowBirthdatePage()
            : base(Strings.PrivacyBirthday, new UserPrivacySettingShowBirthdate())
        {
        }
    }

    public sealed partial class SettingsPrivacyPhonePage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyPhonePage()
            : base(Strings.PrivacyPhone, new UserPrivacySettingShowPhoneNumber())
        {
        }
    }

    public sealed partial class SettingsPrivacyShowPhotoPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyShowPhotoPage()
            : base(Strings.PrivacyProfilePhoto, new UserPrivacySettingShowProfilePhoto())
        {
        }
    }

    public sealed partial class SettingsPrivacyAllowPrivateVoiceAndVideoNoteMessagesPage : SettingsPrivacyRulesPage
    {
        public SettingsPrivacyAllowPrivateVoiceAndVideoNoteMessagesPage()
            : base(Strings.PrivacyVoiceMessages, new UserPrivacySettingAllowPrivateVoiceAndVideoNoteMessages())
        {
        }
    }

    public sealed partial class SettingsPrivacyNewChatPage : SettingsPrivacyRulesPage
    {
        // Who may start a chat is a setting of its own; the rule here holds who is spared the fee.
        public SettingsPrivacyNewChatPage()
            : base(Strings.PrivacyMessages, new UserPrivacySettingAllowUnpaidMessages())
        {
        }
    }

    [LoomPage("SettingsPrivacyRulesPage.loom")]
    public sealed partial class SettingsPrivacyRulesView : LoomPageBase, IHandle
    {
        // The rules whose page shows more than the choice and its exceptions.
        private enum PrivacyRule
        {
            Other,
            LastSeen,
            Gifts,
            Birthday,
            Voice,
            Calls,
            Phone,
            Photo,
            Messages
        }

        private UserPrivacySetting _setting;

        // The rules as TDLib last gave them, to tell whether there is anything to save.
        private UserPrivacySettingRules _cached;
        private PrivacyRules _rules = new();

        private string _allowedBadge = string.Empty;
        private string _restrictedBadge = string.Empty;
        private string _peerToPeerBadge = string.Empty;

        // Last seen also saves whether read times are hidden, and Gifts the gift settings: null until read.
        private bool? _savedHideReadDate;
        private bool _hideReadDate;

        private GiftSettings _savedGifts;
        private bool _showGiftButton;
        private bool _limitedGifts;
        private bool _unlimitedGifts;
        private bool _upgradedGifts;
        private bool _giftsFromChannels;
        private bool _premiumGifts;

        private bool _canSetBirthdate;

        // Phone also saves who can find you by the number, only while nobody sees it: null until read.
        private PrivacyValue? _savedFinding;
        private PrivacyValue _finding = PrivacyValue.AllowAll;
        private string _phoneLink;

        private ChatPhoto _publicPhoto;

        // New chats: everybody, contacts and Premium users, or anybody else for a fee in Stars, with the
        // fee's exceptions in the rules. Null until read.
        private NewChatPrivacySettings _savedNewChat;
        private PrivacyValue _savedNewChatValue;
        private PrivacyValue _newChat = PrivacyValue.AllowAll;
        private int _stars = 10;
        private UserPrivacySettingRules _savedUnpaid;

        // The fee's slider moves through these, with as many positions again between each two, so that
        // small fees can be set as finely as large ones.
        private static readonly int[] PriceStepValues = { 1, 10, 50, 100, 200, 250, 400, 500, 1000, 2500, 5000, 7500, 9000, 10_000 };
        private const int PriceStepPositions = 20;
        private int[] _priceSteps = PriceStepValues;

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

        private PrivacyRule Rule => _setting switch
        {
            UserPrivacySettingShowStatus => PrivacyRule.LastSeen,
            UserPrivacySettingAutosaveGifts => PrivacyRule.Gifts,
            UserPrivacySettingShowBirthdate => PrivacyRule.Birthday,
            UserPrivacySettingAllowPrivateVoiceAndVideoNoteMessages => PrivacyRule.Voice,
            UserPrivacySettingAllowCalls => PrivacyRule.Calls,
            UserPrivacySettingShowPhoneNumber => PrivacyRule.Phone,
            UserPrivacySettingShowProfilePhoto => PrivacyRule.Photo,
            UserPrivacySettingAllowUnpaidMessages => PrivacyRule.Messages,
            _ => PrivacyRule.Other
        };

        private string Header => _setting switch
        {
            UserPrivacySettingShowStatus => "LastSeenTitle",
            UserPrivacySettingShowBio => "PrivacyBioTitle",
            UserPrivacySettingAutosaveGifts => "PrivacyGiftsTitle",
            UserPrivacySettingShowBirthdate => "PrivacyBirthdayTitle",
            UserPrivacySettingShowProfileAudio => "PrivacyMusicTitle",
            UserPrivacySettingAllowChatInvites => "WhoCanAddMe",
            UserPrivacySettingAllowCalls => "WhoCanCallMe",
            UserPrivacySettingAllowPeerToPeerCalls => "P2PEnabledWith",
            UserPrivacySettingAllowPrivateVoiceAndVideoNoteMessages => "PrivacyVoiceMessagesTitle",
            UserPrivacySettingShowPhoneNumber => "PrivacyPhoneTitle",
            UserPrivacySettingShowProfilePhoto => "PrivacyProfilePhotoTitle",
            _ => string.Empty
        };

        private string Footer => _setting switch
        {
            UserPrivacySettingShowStatus => "CustomHelp",
            UserPrivacySettingShowBio => "PrivacyBioInfo",
            UserPrivacySettingAutosaveGifts => "PrivacyGiftsInfo",
            UserPrivacySettingShowBirthdate => "PrivacyBirthdayInfo",
            UserPrivacySettingShowProfileAudio => "PrivacyMusicInfo",
            UserPrivacySettingAllowChatInvites => "WhoCanAddMeInfo",
            UserPrivacySettingAllowCalls => "WhoCanCallMeInfo",
            UserPrivacySettingAllowPeerToPeerCalls => "PrivacyCallsP2PHelp",
            UserPrivacySettingAllowPrivateVoiceAndVideoNoteMessages => "PrivacyVoiceMessagesInfo",
            UserPrivacySettingShowProfilePhoto => "PrivacyProfilePhotoInfo",
            _ => string.Empty
        };

        // Without Premium, voice messages say what Premium unlocks instead, with a link to it. While the
        // number is seen by someone, its footer gives the public link; while nobody sees it, the section
        // for finding you by it does.
        private IReadOnlyList<LoomSpan> FooterSpans
        {
            get
            {
                if (_setting is UserPrivacySettingAllowPrivateVoiceAndVideoNoteMessages && !IsPremium)
                {
                    return LoomMarkdown.Spans(Extensions.ReplacePremiumLink(Strings.PrivacyVoiceMessagesPremiumOnly2, null));
                }
                else if (_setting is UserPrivacySettingShowPhoneNumber && _rules.Value != PrivacyValue.DisallowAll)
                {
                    return PhoneLinkSpans();
                }
                else if (_setting is UserPrivacySettingAllowUnpaidMessages)
                {
                    return _newChat == PrivacyValue.DisallowAll
                        ? new[] { new LoomSpan(Strings.PrivateMessagesChargePriceInfo, 400, false) }
                        : LoomMarkdown.Spans(Extensions.ReplacePremiumLink(Strings.PrivacyMessagesInfo, null));
                }

                return Array.Empty<LoomSpan>();
            }
        }

        private IReadOnlyList<LoomSpan> FindingFooterSpans => _finding == PrivacyValue.AllowContacts
            ? new[] { new LoomSpan(Strings.PrivacyPhoneInfo3, 400, false) }
            : PhoneLinkSpans();

        private IReadOnlyList<LoomSpan> PhoneLinkSpans()
        {
            if (string.IsNullOrEmpty(_phoneLink))
            {
                return new[] { new LoomSpan(Strings.PrivacyPhoneInfo, 400, false) };
            }

            return new[]
            {
                new LoomSpan(Strings.PrivacyPhoneInfo + "\n\n" + Strings.PrivacyPhoneInfo4 + "\n", 400, false),
                new LoomSpan(_phoneLink, 400, false, Link: _phoneLink)
            };
        }

        private string ExceptionsFooter => _setting switch
        {
            UserPrivacySettingShowStatus => "CustomShareSettingsHelp",
            UserPrivacySettingShowBio => "PrivacyBioInfo3",
            UserPrivacySettingAutosaveGifts => "CustomShareGiftsInfo",
            UserPrivacySettingShowBirthdate => "PrivacyBirthdayInfo3",
            UserPrivacySettingShowProfileAudio => "PrivacyMusicInfo3",
            UserPrivacySettingAllowChatInvites => "CustomShareInfo",
            UserPrivacySettingAllowCalls => "CustomCallInfo",
            UserPrivacySettingAllowPeerToPeerCalls => "CustomP2PInfo",
            UserPrivacySettingAllowPrivateVoiceAndVideoNoteMessages => "PrivacyVoiceMessagesInfo2",
            UserPrivacySettingShowPhoneNumber => "PrivacyPhoneInfo2",
            _ => string.Empty
        };

        // The photo's says what the exceptions do to the choice made.
        private IReadOnlyList<LoomSpan> ExceptionsFooterSpans => _setting is UserPrivacySettingShowProfilePhoto
            ? LoomMarkdown.Spans(_rules.Value switch
            {
                PrivacyValue.AllowAll => Strings.PrivacyProfilePhotoInfo3,
                PrivacyValue.AllowContacts => Strings.PrivacyProfilePhotoInfo5,
                _ => Strings.PrivacyProfilePhotoInfo4
            })
            : Array.Empty<LoomSpan>();

        // What the profile shows is shared with people; what they do to you is allowed.
        private bool IsShared => _setting is UserPrivacySettingShowStatus or UserPrivacySettingShowProfilePhoto or UserPrivacySettingShowBio or UserPrivacySettingShowProfileAudio;

        private string AlwaysTitle => IsShared ? "AlwaysShareWith" : "AlwaysAllow";

        private string NeverTitle => IsShared ? "NeverShareWith" : "NeverAllow";

        private PrivacyValue SelectedItem
        {
            get => _setting is UserPrivacySettingAllowUnpaidMessages ? _newChat : _rules.Value;
            set
            {
                if (SelectedItem != value)
                {
                    if (_setting is UserPrivacySettingAllowUnpaidMessages)
                    {
                        _newChat = value;
                    }
                    else
                    {
                        _rules.Value = value;
                    }

                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(FooterSpans));
                    RaisePropertyChanged(nameof(ExceptionsFooterSpans));
                    RaisePropertyChanged(nameof(HasPhotoForRest));
                    ShowDone();
                }
            }
        }

        private string AllowedBadge => _allowedBadge;

        private string RestrictedBadge => _restrictedBadge;

        private bool HideReadDate
        {
            get => _hideReadDate;
            set
            {
                if (_hideReadDate != value)
                {
                    _hideReadDate = value;
                    RaisePropertyChanged();
                    ShowDone();
                }
            }
        }

        private bool CanSetBirthdate => _canSetBirthdate;

        private IReadOnlyList<LoomSpan> BirthdateLink => LoomMarkdown.Spans(Strings.PrivacyBirthdaySet, "setBirthdate");

        private bool ShowGiftButton
        {
            get => _showGiftButton;
            set
            {
                if (_showGiftButton != value)
                {
                    _showGiftButton = value;
                    RaisePropertyChanged();
                    ShowDone();
                }
            }
        }

        // The {0} in the text is the gift icon.
        private IReadOnlyList<LoomSpan> GiftButtonInfo
        {
            get
            {
                var text = Strings.PrivacyGiftsShowIconInfo;
                var icon = text.IndexOf("{0}");
                if (icon < 0)
                {
                    return new[] { new LoomSpan(text, 400, false) };
                }

                return new[]
                {
                    new LoomSpan(text.Substring(0, icon), 400, false),
                    new LoomSpan(string.Empty, 400, false, Image: nameof(Icons.GiftPremium)),
                    new LoomSpan(text.Substring(icon + 3), 400, false)
                };
            }
        }

        // Without Premium every kind of gift is accepted, and the boxes are locked.
        private bool LimitedGifts => _limitedGifts || !IsPremium;

        private bool UnlimitedGifts => _unlimitedGifts || !IsPremium;

        private bool UpgradedGifts => _upgradedGifts || !IsPremium;

        private bool GiftsFromChannels => _giftsFromChannels || !IsPremium;

        private bool PremiumGifts => _premiumGifts || !IsPremium;

        private string PeerToPeerBadge => _peerToPeerBadge;

        private PrivacyValue FindingItem
        {
            get => _finding;
            set
            {
                if (_finding != value)
                {
                    _finding = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(FindingFooterSpans));
                    ShowDone();
                }
            }
        }

        // A public photo is for whoever doesn't see the real ones.
        private bool HasPhotoForRest => _setting is UserPrivacySettingShowProfilePhoto
            && (_rules.Value != PrivacyValue.AllowAll || _rules.RestrictedUsers?.UserIds.Count > 0 || _rules.RestrictedChatMembers?.ChatIds.Count > 0);

        private bool HasPublicPhoto => _publicPhoto != null;

        private bool CanSetNewChat => ClientService.Options.CanSetNewChatPrivacySettings;

        private bool CanChargeForMessages => ClientService.Options.PaidMessageStarCountMax > 0;

        private double PricePosition
        {
            get
            {
                for (int i = 1; i < _priceSteps.Length; i++)
                {
                    int left = _priceSteps[i - 1], right = _priceSteps[i];
                    if (_stars >= left && _stars <= right)
                    {
                        return (i - 1) * PriceStepPositions + Math.Round((_stars - left) / (double)(right - left) * PriceStepPositions);
                    }
                }

                return 0;
            }
            set
            {
                var step = value / PriceStepPositions;
                var left = Math.Clamp((int)Math.Floor(step), 0, _priceSteps.Length - 1);
                var right = Math.Clamp((int)Math.Ceiling(step), 0, _priceSteps.Length - 1);
                var between = Math.Round((step - Math.Floor(step)) * PriceStepPositions) / PriceStepPositions;
                var stars = (int)Math.Round(_priceSteps[left] + (_priceSteps[right] - _priceSteps[left]) * between);

                if (_stars != stars)
                {
                    _stars = stars;
                    RaisePrice();
                    ShowDone();
                }
            }
        }

        private double PriceSteps => (_priceSteps.Length - 1) * PriceStepPositions;

        private string MinPrice => _priceSteps[0].ToString("N0");

        private string MaxPrice => _priceSteps[_priceSteps.Length - 1].ToString("N0");

        private bool AtMaxPrice => _stars >= _priceSteps[_priceSteps.Length - 1];

        private string PriceText => Locale.Declension(Strings.R.StarsCount, _stars);

        private string PriceInfo => PriceInfoFor(_stars);

        // What a fee earns after the commission, in dollars cut to the cent.
        private string PriceInfoFor(long stars)
        {
            var permille = ClientService.Options.PaidMessageEarningsPerMille;
            var cents = (int)(stars * (permille / 1000d) / 1000d * ClientService.Options.ThousandStarToUsdRate);
            var percent = permille % 10 == 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}%", permille / 10)
                : string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", permille / 10d);

            return string.Format(Strings.PrivateMessagesPriceInfo, percent, (cents / 100d).ToString(CultureInfo.InvariantCulture));
        }

        private void RaisePrice()
        {
            RaisePropertyChanged(nameof(PriceText));
            RaisePropertyChanged(nameof(PriceInfo));
            RaisePropertyChanged(nameof(AtMaxPrice));
        }

        // The steps up to the largest fee allowed, which ends them when it falls between two.
        private static int[] CutPriceSteps(long max)
        {
            var count = 0;
            var hasMax = false;

            foreach (var step in PriceStepValues)
            {
                if (step <= max)
                {
                    count++;
                    hasMax |= step == max;
                }
            }

            if (!hasMax)
            {
                count++;
            }

            if (count == PriceStepValues.Length)
            {
                return PriceStepValues;
            }

            var steps = new int[count];
            var j = 0;

            foreach (var step in PriceStepValues)
            {
                if (step <= max)
                {
                    steps[j++] = step;
                }
            }

            if (!hasMax)
            {
                steps[j] = (int)max;
            }

            return steps;
        }

        #endregion

        private bool HasChanged
        {
            get
            {
                if (_setting is UserPrivacySettingAllowUnpaidMessages)
                {
                    if (_savedNewChat == null)
                    {
                        return false;
                    }
                    else if (_savedNewChatValue != _newChat)
                    {
                        return true;
                    }

                    return _newChat == PrivacyValue.DisallowAll
                        && (_savedNewChat.IncomingPaidMessageStarCount != _stars || (_savedUnpaid != null && !_savedUnpaid.AreTheSame(_rules.Write(_setting))));
                }

                if (_cached != null && !_cached.AreTheSame(_rules.Write(_setting)))
                {
                    return true;
                }

                if (_savedHideReadDate != null && _savedHideReadDate != _hideReadDate)
                {
                    return true;
                }

                if (_savedFinding != null && _rules.Value == PrivacyValue.DisallowAll && _savedFinding != _finding)
                {
                    return true;
                }

                return _savedGifts != null && !_savedGifts.AreTheSame(GetGiftSettings());
            }
        }

        private void ShowDone()
        {
            Host?.ShowAction(HasChanged);
        }

        private GiftSettings GetGiftSettings()
        {
            return new GiftSettings
            {
                AcceptedGiftTypes = new AcceptedGiftTypes
                {
                    LimitedGifts = LimitedGifts,
                    UnlimitedGifts = UnlimitedGifts,
                    UpgradedGifts = UpgradedGifts,
                    GiftsFromChannels = GiftsFromChannels,
                    PremiumSubscription = PremiumGifts
                },
                ShowGiftButton = _showGiftButton
            };
        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (_setting is UserPrivacySettingAutosaveGifts or UserPrivacySettingShowBirthdate && ClientService.TryGetUserFull(ClientService.Options.MyId, out UserFullInfo fullInfo))
            {
                if (_setting is UserPrivacySettingAutosaveGifts)
                {
                    SetGifts(fullInfo.GiftSettings);
                }
                else
                {
                    _canSetBirthdate = fullInfo.Birthdate == null;
                    RaisePropertyChanged(nameof(CanSetBirthdate));
                }
            }

            if (_setting is UserPrivacySettingShowPhoneNumber && ClientService.TryGetUser(ClientService.Options.MyId, out User user))
            {
                _phoneLink = MeUrlPrefixConverter.Convert(ClientService, $"+{user.PhoneNumber}");
                RaisePropertyChanged(nameof(FooterSpans));
                RaisePropertyChanged(nameof(FindingFooterSpans));
            }
            else if (_setting is UserPrivacySettingShowProfilePhoto)
            {
                if (ClientService.TryGetUserFull(ClientService.Options.MyId, out UserFullInfo userFull))
                {
                    SetPublicPhoto(userFull.PublicPhoto);
                }
                else
                {
                    ClientService.Send(new GetUserFullInfo(ClientService.Options.MyId));
                }
            }

            if (_setting is UserPrivacySettingAllowUnpaidMessages)
            {
                var max = ClientService.Options.PaidMessageStarCountMax;
                _priceSteps = CutPriceSteps(max > 0 ? max : PriceStepValues[PriceStepValues.Length - 1]);

                var newChat = await ClientService.SendAsync(new GetNewChatPrivacySettings());
                if (newChat is NewChatPrivacySettings newChatSettings)
                {
                    BeginOnUIThread(() => SetNewChat(newChatSettings));
                }
            }

            if (_setting is UserPrivacySettingShowStatus)
            {
                var readDate = await ClientService.SendAsync(new GetReadDatePrivacySettings());
                if (readDate is ReadDatePrivacySettings settings)
                {
                    BeginOnUIThread(() => SetHideReadDate(!settings.ShowReadDate));
                }
            }

            var response = await ClientService.SendAsync(new GetUserPrivacySettingRules(_setting));
            if (response is UserPrivacySettingRules rules)
            {
                var read = PrivacyRules.Read(ClientService, rules);
                BeginOnUIThread(() => SetRules(rules, read));
            }

            if (_setting is UserPrivacySettingShowPhoneNumber)
            {
                var finding = await ClientService.SendAsync(new GetUserPrivacySettingRules(new UserPrivacySettingAllowFindingByPhoneNumber()));
                if (finding is UserPrivacySettingRules findingRules)
                {
                    BeginOnUIThread(() => SetFinding(findingRules));
                }
            }

            if (_setting is UserPrivacySettingAllowCalls)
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
            Aggregator.Subscribe<UpdateUserPrivacySettingRules>(this, Handle)
                .Subscribe<UpdateOption>(Handle)
                .Subscribe<UpdateUserFullInfo>(Handle);
        }

        // From TDLib's thread.
        private void Handle(UpdateUserPrivacySettingRules update)
        {
            if (update.Setting.TypeEquals(_setting))
            {
                var read = PrivacyRules.Read(ClientService, update.Rules);
                BeginOnUIThread(() => SetRules(update.Rules, read));
            }
            else if (_setting is UserPrivacySettingAllowCalls && update.Setting is UserPrivacySettingAllowPeerToPeerCalls)
            {
                var badge = PrivacyRules.Read(ClientService, update.Rules).Badge;
                BeginOnUIThread(() => SetPeerToPeerBadge(badge));
            }
            else if (_setting is UserPrivacySettingShowPhoneNumber && update.Setting is UserPrivacySettingAllowFindingByPhoneNumber)
            {
                BeginOnUIThread(() => SetFinding(update.Rules));
            }
        }

        // From TDLib's thread.
        private void Handle(UpdateUserFullInfo update)
        {
            if (_setting is UserPrivacySettingShowProfilePhoto && update.UserId == ClientService.Options.MyId)
            {
                BeginOnUIThread(() => SetPublicPhoto(update.UserFullInfo.PublicPhoto));
            }
        }

        // From TDLib's thread.
        private void Handle(UpdateOption update)
        {
            if (update.Name == OptionsService.R.IsPremium || update.Name == OptionsService.R.IsPremiumAvailable || update.Name == OptionsService.R.CanSetNewChatPrivacySettings)
            {
                BeginOnUIThread(UpdatePremium);
            }
        }

        private void UpdatePremium()
        {
            RaisePropertyChanged(nameof(IsPremium));
            RaisePropertyChanged(nameof(IsPremiumAvailable));
            RaisePropertyChanged(nameof(FooterSpans));
            RaisePropertyChanged(nameof(LimitedGifts));
            RaisePropertyChanged(nameof(UnlimitedGifts));
            RaisePropertyChanged(nameof(UpgradedGifts));
            RaisePropertyChanged(nameof(GiftsFromChannels));
            RaisePropertyChanged(nameof(PremiumGifts));
            RaisePropertyChanged(nameof(CanSetNewChat));
            ShowDone();
        }

        private void SetRules(UserPrivacySettingRules rules, PrivacyRules read)
        {
            // The fee is never asked of contacts, so its rule always starts by allowing them.
            if (_setting is UserPrivacySettingAllowUnpaidMessages)
            {
                read.Value = PrivacyValue.AllowContacts;
                _savedUnpaid = read.Write(_setting);
            }

            _cached = rules;
            _rules = read;
            _allowedBadge = read.AllowedBadge(ClientService);
            _restrictedBadge = read.RestrictedBadge(ClientService);

            RaisePropertyChanged(nameof(SelectedItem));
            RaisePropertyChanged(nameof(AllowedBadge));
            RaisePropertyChanged(nameof(RestrictedBadge));
            RaisePropertyChanged(nameof(FooterSpans));
            RaisePropertyChanged(nameof(ExceptionsFooterSpans));
            RaisePropertyChanged(nameof(HasPhotoForRest));
            ShowDone();
        }

        // Finding you by the number is everybody or contacts: its first such rule says which, and none is everybody.
        private void SetFinding(UserPrivacySettingRules rules)
        {
            var value = PrivacyValue.AllowAll;

            foreach (var rule in rules.Rules)
            {
                if (rule is UserPrivacySettingRuleAllowAll)
                {
                    break;
                }
                else if (rule is UserPrivacySettingRuleRestrictAll)
                {
                    value = PrivacyValue.DisallowAll;
                    break;
                }
                else if (rule is UserPrivacySettingRuleAllowContacts)
                {
                    value = PrivacyValue.AllowContacts;
                    break;
                }
            }

            _savedFinding = value;
            _finding = value;
            RaisePropertyChanged(nameof(FindingItem));
            RaisePropertyChanged(nameof(FindingFooterSpans));
            ShowDone();
        }

        // A fee means a price; otherwise contacts and Premium users, or everybody.
        private void SetNewChat(NewChatPrivacySettings settings)
        {
            _savedNewChat = settings;
            _savedNewChatValue = settings.IncomingPaidMessageStarCount > 0
                ? PrivacyValue.DisallowAll
                : settings.AllowNewChatsFromUnknownUsers
                ? PrivacyValue.AllowAll
                : PrivacyValue.AllowContacts;

            _newChat = _savedNewChatValue;
            _stars = settings.IncomingPaidMessageStarCount > 0
                ? (int)Math.Clamp(settings.IncomingPaidMessageStarCount, _priceSteps[0], _priceSteps[_priceSteps.Length - 1])
                : 10;

            RaisePropertyChanged(nameof(SelectedItem));
            RaisePropertyChanged(nameof(FooterSpans));
            RaisePropertyChanged(nameof(PricePosition));
            RaisePropertyChanged(nameof(PriceSteps));
            RaisePropertyChanged(nameof(MinPrice));
            RaisePropertyChanged(nameof(MaxPrice));
            RaisePrice();
            ShowDone();
        }

        private void SetPublicPhoto(ChatPhoto photo)
        {
            if (_publicPhoto?.Id == photo?.Id)
            {
                return;
            }

            _publicPhoto = photo;
            RaisePropertyChanged(nameof(HasPublicPhoto));
            RefreshGivenPicture(0);
        }

        protected override ProfilePictureSource GetGivenPicture(long key)
        {
            if (_publicPhoto != null && ClientService.TryGetUser(ClientService.Options.MyId, out User user))
            {
                return ProfilePictureSource.ChatPhoto(ClientService, user, _publicPhoto, false);
            }

            return null;
        }

        private void SetHideReadDate(bool hide)
        {
            _savedHideReadDate = hide;
            _hideReadDate = hide;
            RaisePropertyChanged(nameof(HideReadDate));
            ShowDone();
        }

        private void SetGifts(GiftSettings settings)
        {
            _savedGifts = settings;
            _showGiftButton = settings.ShowGiftButton;
            _limitedGifts = settings.AcceptedGiftTypes.LimitedGifts;
            _unlimitedGifts = settings.AcceptedGiftTypes.UnlimitedGifts;
            _upgradedGifts = settings.AcceptedGiftTypes.UpgradedGifts;
            _giftsFromChannels = settings.AcceptedGiftTypes.GiftsFromChannels;
            _premiumGifts = settings.AcceptedGiftTypes.PremiumSubscription;

            RaisePropertyChanged(nameof(ShowGiftButton));
            RaisePropertyChanged(nameof(LimitedGifts));
            RaisePropertyChanged(nameof(UnlimitedGifts));
            RaisePropertyChanged(nameof(UpgradedGifts));
            RaisePropertyChanged(nameof(GiftsFromChannels));
            RaisePropertyChanged(nameof(PremiumGifts));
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
            if (_setting is UserPrivacySettingAllowUnpaidMessages)
            {
                ContinueNewChat(args);
                return;
            }

            if (_savedHideReadDate != null && _savedHideReadDate != _hideReadDate)
            {
                ClientService.Send(new SetReadDatePrivacySettings(new ReadDatePrivacySettings(!_hideReadDate)));
            }

            if (_savedGifts != null)
            {
                var gifts = GetGiftSettings();
                if (!_savedGifts.AreTheSame(gifts))
                {
                    var saved = await ClientService.SendAsync(new SetGiftSettings(gifts));
                    if (saved is Error savedError)
                    {
                        ShowToast(savedError);
                        return;
                    }
                }
            }

            if (_savedFinding != null && _rules.Value == PrivacyValue.DisallowAll)
            {
                var rule = _finding == PrivacyValue.AllowAll ? (UserPrivacySettingRule)new UserPrivacySettingRuleAllowAll() : new UserPrivacySettingRuleAllowContacts();
                var rules = new UserPrivacySettingRules(new MutableVector<UserPrivacySettingRule> { rule });

                var found = await ClientService.SendAsync(new SetUserPrivacySettingRules(new UserPrivacySettingAllowFindingByPhoneNumber(), rules));
                if (found is Error foundError)
                {
                    ShowToast(foundError);
                    return;
                }
            }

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

        private async void ContinueNewChat(NavigatingEventArgs args)
        {
            if (_newChat == PrivacyValue.DisallowAll && !IsPremium)
            {
                NavigationService.ShowPromo(new PremiumFeatureMessagePrivacy());
                return;
            }

            if (_newChat == PrivacyValue.DisallowAll && _savedUnpaid != null)
            {
                var unpaid = _rules.Write(_setting);
                if (!_savedUnpaid.AreTheSame(unpaid))
                {
                    var saved = await ClientService.SendAsync(new SetUserPrivacySettingRules(_setting, unpaid));
                    if (saved is Error savedError)
                    {
                        ShowToast(savedError);
                        return;
                    }
                }
            }

            var settings = new NewChatPrivacySettings(_newChat != PrivacyValue.AllowContacts, _newChat == PrivacyValue.DisallowAll ? _stars : 0);

            var response = await ClientService.SendAsync(new SetNewChatPrivacySettings(settings));
            if (response is Error error)
            {
                ShowToast(error);
                return;
            }

            _completed = true;

            // Limiting who starts a chat means little while everybody can still invite you or call you.
            if (_newChat != PrivacyValue.AllowAll)
            {
                if (await AllowsEverybodyAsync(new UserPrivacySettingAllowChatInvites()))
                {
                    var confirm = await ShowPopupAsync(Strings.CheckPrivacyInviteText, Strings.CheckPrivacyInviteTitle, Strings.CheckPrivacyReview, Strings.Cancel);

                    NavigationService.GoBack(args);

                    if (confirm == ModalPopupResult.Primary)
                    {
                        NavigationService.Navigate(typeof(SettingsPrivacyAllowChatInvitesPage));
                    }

                    return;
                }

                if (await AllowsEverybodyAsync(new UserPrivacySettingAllowCalls()))
                {
                    var confirm = await ShowPopupAsync(Strings.CheckPrivacyCallsText, Strings.CheckPrivacyCallsTitle, Strings.CheckPrivacyReview, Strings.Cancel);

                    NavigationService.GoBack(args);

                    if (confirm == ModalPopupResult.Primary)
                    {
                        NavigationService.Navigate(typeof(SettingsPrivacyAllowCallsPage));
                    }

                    return;
                }
            }

            NavigationService.GoBack(args);
        }

        private async Task<bool> AllowsEverybodyAsync(UserPrivacySetting setting)
        {
            var response = await ClientService.SendAsync(new GetUserPrivacySettingRules(setting));
            if (response is UserPrivacySettingRules rules)
            {
                foreach (var rule in rules.Rules)
                {
                    if (rule is UserPrivacySettingRuleAllowAll)
                    {
                        return true;
                    }
                }
            }

            return false;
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
                RaisePropertyChanged(nameof(HasPhotoForRest));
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

        // Any fee in the range can be typed, also one between the slider's steps.
        private async void EnterPrice()
        {
            var popup = new InputPopup(InputPopupType.Stars)
            {
                Title = Strings.PrivateMessagesChargePrice,
                Header = Strings.PrivateMessagesPriceHeader,
                Footer = PriceInfoFor(_stars),
                Value = _stars,
                Minimum = _priceSteps[0],
                Maximum = _priceSteps[_priceSteps.Length - 1],
                PrimaryButtonText = Strings.OK,
                SecondaryButtonText = Strings.Cancel
            };

            popup.ValueChanged += OnPriceTyped;

            var confirm = await ShowPopupAsync(popup);

            popup.ValueChanged -= OnPriceTyped;

            if (confirm == ModalPopupResult.Primary && popup.Value != _stars)
            {
                _stars = (int)popup.Value;
                RaisePropertyChanged(nameof(PricePosition));
                RaisePrice();
                ShowDone();
            }
        }

        private void OnPriceTyped(object sender, InputPopupValueChangedEventArgs args)
        {
            args.Footer = PriceInfoFor(args.Value);
        }

        private void UnlockPrice()
        {
            NavigationService.ShowPromo(new PremiumFeatureMessagePrivacy());
        }

        private void OpenPremium()
        {
            if (_setting is UserPrivacySettingAllowUnpaidMessages)
            {
                NavigationService.ShowPromo(new PremiumSourceFeature(new PremiumFeatureMessagePrivacy()));
            }
            else
            {
                NavigationService.ShowPromo();
            }
        }

        private void SubscribeToPremium()
        {
            NavigationService.ShowPromo(new PremiumSourceFeature(new PremiumFeatureAdvancedChatManagement()));
        }

        private void ToggleGiftType(int type)
        {
            if (!IsPremium)
            {
                ToastPopup.ShowFeaturePromo(NavigationService, null);
                return;
            }

            switch (type)
            {
                case 0:
                    _limitedGifts = !_limitedGifts;
                    RaisePropertyChanged(nameof(LimitedGifts));
                    break;
                case 1:
                    _unlimitedGifts = !_unlimitedGifts;
                    RaisePropertyChanged(nameof(UnlimitedGifts));
                    break;
                case 2:
                    _upgradedGifts = !_upgradedGifts;
                    RaisePropertyChanged(nameof(UpgradedGifts));
                    break;
                case 3:
                    _giftsFromChannels = !_giftsFromChannels;
                    RaisePropertyChanged(nameof(GiftsFromChannels));
                    break;
                case 4:
                    _premiumGifts = !_premiumGifts;
                    RaisePropertyChanged(nameof(PremiumGifts));
                    break;
            }

            ShowDone();
        }

        private async void SetBirthdate()
        {
            var popup = new SettingsBirthdatePopup(date: null);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                _canSetBirthdate = false;
                RaisePropertyChanged(nameof(CanSetBirthdate));

                ClientService.Send(new SetBirthdate(popup.Value));
                ShowToast(Strings.PrivacyBirthdaySetDone, ToastPopupIcon.Success);
            }
        }

        private void OpenPeerToPeer()
        {
            NavigationService.Navigate(typeof(SettingsPrivacyAllowP2PCallsPage));
        }

        private void CopyPhoneLink()
        {
            if (!string.IsNullOrEmpty(_phoneLink))
            {
                MessageHelper.CopyLink(XamlRoot, "https://" + _phoneLink);
            }
        }

        private void SetPhotoForRest()
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ChoosePhotoForRest, Strings.ChoosePhotoOrVideo, Icons.Image);
            flyout.CreateFlyoutItem(CreatePhotoForRest, Strings.UseEmoji, Icons.Emoji);
            ShowMenuUnder(flyout, "photoForRest"u8);
        }

        private async void ChoosePhotoForRest()
        {
            await Session.Resolve<IProfilePhotoService>().SetPhotoAsync(NavigationService, null, true);
        }

        private async void CreatePhotoForRest()
        {
            await Session.Resolve<IProfilePhotoService>().CreatePhotoAsync(NavigationService, null, true);
        }

        private async void RemovePublicPhoto()
        {
            var confirm = await ShowPopupAsync(Strings.RemovePhotoForRestDescription, Strings.RemovePublicPhoto, Strings.Remove, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary && _publicPhoto != null)
            {
                ClientService.Send(new DeleteProfilePhoto(_publicPhoto.Id));
            }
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
                UserPrivacySettingAllowUnpaidMessages when allowed => Strings.RemoveMessageFeeTitle,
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
