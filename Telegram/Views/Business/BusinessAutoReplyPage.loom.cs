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
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Folders;
using Telegram.Views.Business.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Business
{
    // One host for away messages and one for greetings, which are opened by their page type.
    public abstract partial class BusinessAutoReplyPage : LoomBusinessPage
    {
        private readonly bool _away;

        protected BusinessAutoReplyPage(string title, bool away)
            : base(title)
        {
            _away = away;
        }

        protected sealed override LoomView CreateView(ISession session) => session.Resolve<BusinessAutoReplyView>().Use(_away);

        // The page is left for the reply's chat with changes that aren't saved yet, also when it isn't scrolled.
        public override HostedPagePositionBase? GetPosition()
        {
            return base.GetPosition() ?? new HostedPageListViewPosition(DataContext, 0, string.Empty);
        }
    }

    public sealed partial class BusinessAwayPage : BusinessAutoReplyPage
    {
        public BusinessAwayPage()
            : base(Strings.BusinessAway, true)
        {
        }
    }

    public sealed partial class BusinessGreetPage : BusinessAutoReplyPage
    {
        public BusinessGreetPage()
            : base(Strings.BusinessGreet, false)
        {
        }
    }

    public enum AwaySchedule
    {
        Always,
        OutsideHours,
        Custom
    }

    [LoomPage("BusinessAutoReplyPage.loom")]
    public sealed partial class BusinessAutoReplyView : LoomBusinessRecipientsView, IHandle
    {
        private readonly string[] _periodTitles =
        {
            Locale.Declension(Strings.R.Days, 7),
            Locale.Declension(Strings.R.Days, 14),
            Locale.Declension(Strings.R.Days, 21),
            Locale.Declension(Strings.R.Days, 28)
        };

        // TDLib gives a greater id to a quick reply that the server doesn't have yet.
        private const int MaxServerReplyId = 1999999999;

        private bool _away;
        private bool _known;
        private bool _isEnabled;
        private QuickReplyShortcut? _reply;
        private int _savedReplyId;
        private int _shakes;
        private AwaySchedule _schedule;
        private DateTime? _customStart;
        private DateTime? _customEnd;
        private bool _offlineOnly;
        private int _period;
        private BusinessAwayMessageSettings? _savedAway;
        private BusinessGreetingMessageSettings? _savedGreeting;

        public BusinessAutoReplyView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator, string.Empty, string.Empty)
        {
        }

        internal BusinessAutoReplyView Use(bool away)
        {
            _away = away;

            Describe(away ? Strings.BusinessAwayInfo : Strings.BusinessGreetInfo, away ? Strings.BusinessAwayUnsavedChanges : Strings.BusinessGreetUnsavedChanges);
            return this;
        }

        protected override bool StaysLoaded => true;

        private bool IsAway => _away;

        private bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                _isEnabled = value;

                // The section would shake again as it comes back.
                ResetShakes();
                ShowDone();
            }
        }

        #region Reply

        // The names TDLib gives to the quick replies that these features send.
        private string ReplyName => _away ? "away" : "hello";

        private QuickReplyShortcut? Reply => _reply;

        private int Shakes => _shakes;

        private void Write(QuickReplyShortcut replies, ref QuickReplyRow row)
        {
            var reply = LoomQuickReply.Of(ClientService, replies, true);
            row.User = reply.User;
            row.Name = reply.Name;
            row.Brief = reply.Brief;
            row.Thumbnail = reply.Thumbnail;
            row.More = reply.More;
        }

        // The keys of a reply's thumbnail are negative, and the recipients' are not.
        protected override ProfilePictureSource? GetGivenPicture(long key)
        {
            return key < 0
                ? LoomQuickReply.GetPicture(ClientService, key)
                : base.GetGivenPicture(key);
        }

        private void SetReply(QuickReplyShortcut? reply)
        {
            _reply = reply;
            RaisePropertyChanged(nameof(Reply));
            ShowDone();
        }

        private void ReadReply()
        {
            SetReply(ClientService.GetQuickReplyShortcut(_reply?.Id ?? _savedReplyId) ?? FindReply(ReplyName));
        }

        // Not GetQuickReplyShortcut(name), which goes through a dictionary that TDLib's thread may be filling.
        private QuickReplyShortcut? FindReply(string name)
        {
            foreach (var reply in ClientService.GetQuickReplyShortcuts())
            {
                if (reply?.Name == name)
                {
                    return reply;
                }
            }

            return null;
        }

        private void Create()
        {
            Open(typeof(ChatBusinessRepliesPage), new ChatBusinessRepliesIdNavigationArgs(ReplyName));
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateQuickReplyShortcut>(this, Handle)
                .Subscribe<UpdateQuickReplyShortcutDeleted>(Handle);
        }

        private void Handle(UpdateQuickReplyShortcut update)
        {
            BeginOnUIThread(() =>
            {
                // Handled on TDLib's thread, it may get here after the page was left.
                if (Host == null)
                {
                    return;
                }

                if (update.Shortcut.Id == _reply?.Id || update.Shortcut.Id == _savedReplyId || update.Shortcut.Name == ReplyName)
                {
                    SetReply(update.Shortcut);
                }
            });
        }

        private void Handle(UpdateQuickReplyShortcutDeleted update)
        {
            BeginOnUIThread(() =>
            {
                if (Host != null && update.ShortcutId == _reply?.Id)
                {
                    SetReply(null);
                }
            });
        }

        protected override bool Validate()
        {
            // With a reply that is still being sent, TDLib would turn the feature off and answer Ok.
            if (_isEnabled && (_reply == null || _reply.Id > MaxServerReplyId))
            {
                _shakes++;
                RaisePropertyChanged(nameof(Shakes));
                return false;
            }

            return true;
        }

        private void ResetShakes()
        {
            if (_shakes != 0)
            {
                _shakes = 0;
                RaisePropertyChanged(nameof(Shakes));
            }
        }

        #endregion

        #region Schedule

        private AwaySchedule Schedule => _schedule;

        private string CustomStart => _customStart is DateTime date ? Converters.Formatter.DateAt(date) : string.Empty;

        private string CustomEnd => _customEnd is DateTime date ? Converters.Formatter.DateAt(date) : string.Empty;

        private bool OfflineOnly
        {
            get => _offlineOnly;
            set
            {
                _offlineOnly = value;
                ShowDone();
            }
        }

        private void SelectSchedule(AwaySchedule schedule)
        {
            _schedule = schedule;

            if (schedule == AwaySchedule.Custom)
            {
                _customStart ??= DateTime.Now;
                _customEnd ??= DateTime.Now.AddDays(1);
            }

            RaiseSchedule();
            ShowDone();
        }

        private void RaiseSchedule()
        {
            RaisePropertyChanged(nameof(Schedule));
            RaisePropertyChanged(nameof(CustomStart));
            RaisePropertyChanged(nameof(CustomEnd));
        }

        private async void ChangeStart()
        {
            var popup = new ChooseAwayPopup(Strings.BusinessAwayScheduleCustomStartTitle, DateTime.Now, _customStart ?? DateTime.Now);

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                // The popup takes a local time and gives it back in UTC.
                _customStart = popup.Value.ToLocalTime();
                RaisePropertyChanged(nameof(CustomStart));
                ShowDone();
            }
        }

        private async void ChangeEnd()
        {
            var start = _customStart ?? DateTime.Now;
            var popup = new ChooseAwayPopup(Strings.BusinessAwayScheduleCustomEndTitle, start, _customEnd ?? start.AddDays(1));

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                _customEnd = popup.Value.ToLocalTime();
                RaisePropertyChanged(nameof(CustomEnd));
                ShowDone();
            }
        }

        #endregion

        #region Period

        private IReadOnlyList<string> PeriodTitles => _periodTitles;

        // Weeks without messages, from 1 to 4.
        private double Period
        {
            get => _period;
            set
            {
                _period = (int)Math.Round(value);
                ShowDone();
            }
        }

        #endregion

        private void Write(ChatFolderElement element, ref RecipientRow row)
        {
            var peer = PeerOf(element);
            row.Key = KeyOf(element);
            row.Id = peer.ChatId;
            row.Flag = FlagOf(element);
            row.Name = peer.Name;
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        protected override Task LoadAsync(UserFullInfo? fullInfo)
        {
            _known = fullInfo != null;

            if (_away)
            {
                ReadAway(fullInfo?.BusinessInfo?.AwayMessageSettings);
            }
            else
            {
                ReadGreeting(fullInfo?.BusinessInfo?.GreetingMessageSettings);
            }

            RaisePropertyChanged(nameof(IsEnabled));

            // Those that aren't known yet come as updates.
            ReadReply();
            ClientService.LoadQuickReplyShortcuts();

            // Not TDLib's own, so a page that nobody touched has nothing to save.
            _savedAway = GetAway();
            _savedGreeting = GetGreeting();

            return Task.CompletedTask;
        }

        private void ReadAway(BusinessAwayMessageSettings? settings)
        {
            _isEnabled = settings != null;
            _reply = null;
            _savedReplyId = settings?.ShortcutId ?? 0;
            _offlineOnly = settings?.OfflineOnly ?? false;
            _customStart = null;
            _customEnd = null;
            _schedule = AwaySchedule.Always;

            if (settings?.Schedule is BusinessAwayMessageScheduleOutsideOfOpeningHours)
            {
                _schedule = AwaySchedule.OutsideHours;
            }
            else if (settings?.Schedule is BusinessAwayMessageScheduleCustom custom)
            {
                _schedule = AwaySchedule.Custom;
                _customStart = Converters.Formatter.ToLocalTime(custom.StartDate);
                _customEnd = Converters.Formatter.ToLocalTime(custom.EndDate);
            }

            RaiseSchedule();
            RaisePropertyChanged(nameof(OfflineOnly));

            ReadRecipients(settings?.Recipients);
        }

        private void ReadGreeting(BusinessGreetingMessageSettings? settings)
        {
            _isEnabled = settings != null;
            _reply = null;
            _savedReplyId = settings?.ShortcutId ?? 0;
            _period = settings != null ? Math.Clamp(settings.InactivityDays / 7 - 1, 0, 3) : 0;

            RaisePropertyChanged(nameof(Period));

            ReadRecipients(settings?.Recipients);
        }

        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            ReadReply();
            return base.OnReturnedAsync(parameter, mode, state);
        }

        protected override void OnOpened()
        {
            base.OnOpened();
            ResetShakes();
        }

        // Settings that couldn't be read are never written over.
        protected override bool IsModified => _known && (_away
            ? !_savedAway.AreTheSame(GetAway())
            : !_savedGreeting.AreTheSame(GetGreeting()));

        protected override Function Save()
        {
            if (_away)
            {
                return new SetBusinessAwayMessageSettings(GetAway());
            }

            return new SetBusinessGreetingMessageSettings(GetGreeting());
        }

        private BusinessAwayMessageSettings? GetAway()
        {
            if (!_away || !_isEnabled)
            {
                return null;
            }

            return new BusinessAwayMessageSettings
            {
                ShortcutId = _reply?.Id ?? _savedReplyId,
                Schedule = _schedule switch
                {
                    AwaySchedule.OutsideHours => new BusinessAwayMessageScheduleOutsideOfOpeningHours(),
                    AwaySchedule.Custom => new BusinessAwayMessageScheduleCustom
                    {
                        StartDate = (_customStart ?? DateTime.Now).ToUnixTimeSeconds(),
                        EndDate = (_customEnd ?? DateTime.Now.AddDays(1)).ToUnixTimeSeconds()
                    },
                    _ => new BusinessAwayMessageScheduleAlways()
                },
                OfflineOnly = _offlineOnly,
                Recipients = GetRecipients()
            };
        }

        private BusinessGreetingMessageSettings? GetGreeting()
        {
            if (_away || !_isEnabled)
            {
                return null;
            }

            return new BusinessGreetingMessageSettings
            {
                ShortcutId = _reply?.Id ?? _savedReplyId,
                InactivityDays = (_period + 1) * 7,
                Recipients = GetRecipients()
            };
        }
    }
}
