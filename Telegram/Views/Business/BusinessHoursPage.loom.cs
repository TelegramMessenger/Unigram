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
using System.Linq;
using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Business;
using Telegram.Views.Business.Popups;
using Telegram.Views.Popups;

namespace Telegram.Views.Business
{
    public sealed partial class BusinessHoursPage : LoomBusinessPage
    {
        public BusinessHoursPage()
            : base(Strings.BusinessHours)
        {
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<BusinessHoursView>();
    }

    [LoomPage("BusinessHoursPage.loom")]
    public sealed partial class BusinessHoursView : LoomBusinessView
    {
        private const int DayMinutes = 24 * 60;

        // Counted across the whole week, which is the server's limit on intervals.
        private const int PeriodsCountLimit = 28;

        // Indexed from Monday, the first day of the week in businessOpeningHoursInterval minutes.
        private readonly BusinessDay[] _week = new BusinessDay[]
        {
            new(DayOfWeek.Monday),
            new(DayOfWeek.Tuesday),
            new(DayOfWeek.Wednesday),
            new(DayOfWeek.Thursday),
            new(DayOfWeek.Friday),
            new(DayOfWeek.Saturday),
            new(DayOfWeek.Sunday)
        };

        private BusinessOpeningHours? _cached;
        private TimeZone? _timeZone;
        private string _timeZoneId = string.Empty;
        private bool _isEnabled;

        public BusinessHoursView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator, Strings.BusinessHoursInfo, Strings.BusinessHoursUnsavedChanges)
        {
        }

        private sealed record Day(int Index, string Name, string Description, bool IsOpen);

        private IReadOnlyList<Day> Days => _week
            .Select(x => new Day(x.IndexOfWeek, x.Name, x.Description, x.IsOpen))
            .ToList();

        private string ZoneName => _timeZone?.Name ?? _timeZoneId;

        private bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled != value)
                {
                    _isEnabled = value;
                    ShowDone();
                }
            }
        }

        protected override async Task LoadAsync(UserFullInfo? fullInfo)
        {
            var hours = fullInfo?.BusinessInfo?.OpeningHours;

            // UWP can open the page again on the same view, when the app resumes, before this has finished.
            foreach (var day in _week)
            {
                day.Ranges.Clear();
            }

            if (hours != null)
            {
                FillDays(hours);
            }
            else
            {
                // Turning the switch on for the first time starts from weekdays open around the clock.
                for (int i = 0; i < 5; i++)
                {
                    _week[i].Ranges.Add(new BusinessHoursRange(0, DayMinutes - 1));
                }
            }

            _timeZoneId = hours?.TimeZoneId ?? string.Empty;
            _isEnabled = hours != null;
            RaisePropertyChanged(nameof(Days));
            RaisePropertyChanged(nameof(IsEnabled));

            // Loading splits an interval that crosses midnight into one range per day, and saving
            // writes the halves back out, so the hours are round-tripped to compare like for like.
            // Before the time zones are waited for, or what is changed meanwhile would count as saved.
            var loaded = GetSettings();

            var response = await ClientService.SendAsync(new GetTimeZones());
            if (response is TimeZones zones)
            {
                _timeZone = zones.TimeZonesValue.FirstOrDefault(x => x.Id == _timeZoneId);

                // A zone that was saved and isn't in the list is kept rather than replaced.
                if (_timeZoneId.Length == 0)
                {
                    _timeZone = GetSystemTimeZone(zones);
                }
            }

            RaisePropertyChanged(nameof(ZoneName));

            _cached = loaded == null ? null : new BusinessOpeningHours(_timeZone?.Id ?? _timeZoneId, loaded.OpeningHours);
        }

        private static TimeZone? GetSystemTimeZone(TimeZones zones)
        {
            // Unlike TimeZoneInfo, the WinRT calendar names the zone by its IANA identifier, as the server does.
            var id = new Windows.Globalization.Calendar().GetTimeZone();
            var offset = (int)DateTimeOffset.Now.Offset.TotalSeconds;

            return zones.TimeZonesValue.FirstOrDefault(x => x.Id == id)
                ?? zones.TimeZonesValue.FirstOrDefault(x => x.UtcTimeOffset == offset)
                ?? zones.TimeZonesValue.FirstOrDefault();
        }

        private void FillDays(BusinessOpeningHours hours)
        {
            var intervals = hours.OpeningHours;

            foreach (var interval in intervals)
            {
                var day = interval.StartMinute / DayMinutes % 7;
                var start = interval.StartMinute % DayMinutes;
                var end = start + (interval.EndMinute - interval.StartMinute);

                _week[day].Ranges.Add(new BusinessHoursRange(start, end));
            }

            for (int i = 0; i < 7; i++)
            {
                var dayStart = DayMinutes * i;
                var dayEnd = DayMinutes * (i + 1);

                var covered = dayStart;

                foreach (var interval in intervals)
                {
                    if (interval.StartMinute <= covered && interval.EndMinute >= covered)
                    {
                        covered = interval.EndMinute + 1;
                    }
                }

                var today = _week[i].Ranges;
                var previous = _week[(i + 6) % 7].Ranges;
                var next = _week[(i + 1) % 7].Ranges;

                if (covered >= dayEnd)
                {
                    // A day covered end to end becomes a single range that owns the hours past
                    // midnight, so the previous day's spill-over into it is cut at 23:59.
                    if (previous.Count > 0 && previous[^1].EndMinute >= DayMinutes)
                    {
                        previous[^1].EndMinute = DayMinutes - 1;
                    }

                    var end = Math.Min(covered - dayStart - 1, DayMinutes * 2 - 1);
                    if (end >= DayMinutes && next.Count > 0 && next[0].StartMinute < end - DayMinutes)
                    {
                        end = DayMinutes + next[0].StartMinute - 1;
                    }

                    today.Clear();
                    today.Add(new BusinessHoursRange(0, end));
                }
                else if (today.Count > 0 && next.Count > 0)
                {
                    var last = today[^1];
                    var first = next[0];

                    // A range that ends exactly where tomorrow's begins is split at midnight instead.
                    if (last.EndMinute > DayMinutes && last.EndMinute - DayMinutes + 1 == first.StartMinute)
                    {
                        last.EndMinute = DayMinutes - 1;
                        first.StartMinute = 0;
                    }
                }
            }
        }

        private async void ChangeHours(int index)
        {
            var day = _week[index];

            // A day's hours may start after the previous day's last range spills into it, and may
            // run into the next day up to a minute before that day's first range opens.
            var previousEnd = 0;

            foreach (var range in _week[(index + 6) % 7].Ranges)
            {
                previousEnd = Math.Max(previousEnd, range.EndMinute);
            }

            var nextStart = DayMinutes;

            foreach (var range in _week[(index + 1) % 7].Ranges)
            {
                nextStart = Math.Min(nextStart, range.StartMinute);
            }

            var min = Math.Max(0, previousEnd + 1 - DayMinutes);
            var max = DayMinutes + nextStart - 1;

            var popup = new ChooseHoursPopup(day, min, max, GetMaxPeriodsCount());

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                day.Ranges.Clear();
                day.Ranges.AddRange(popup.Ranges);

                AdaptPreviousDay(day);
                RaisePropertyChanged(nameof(Days));
                ShowDone();
            }
        }

        private void ToggleHours(int index)
        {
            var day = _week[index];
            if (day.Ranges.Count > 0)
            {
                day.Ranges.Clear();
            }
            else
            {
                day.Ranges.Add(new BusinessHoursRange(0, DayMinutes - 1));
                AdaptPreviousDay(day);
            }

            RaisePropertyChanged(nameof(Days));
            ShowDone();
        }

        private int GetMaxPeriodsCount()
        {
            var used = 0;

            foreach (var day in _week)
            {
                // A closed day still keeps one in reserve, for turning it on around the clock.
                used += Math.Max(1, day.Ranges.Count);
            }

            return PeriodsCountLimit - used;
        }

        private void AdaptPreviousDay(BusinessDay day)
        {
            if (day.Ranges.Count == 0)
            {
                return;
            }

            var previous = _week[(day.IndexOfWeek + 6) % 7];
            if (previous.Ranges.Count == 0)
            {
                return;
            }

            var last = previous.Ranges[^1];
            if (last.EndMinute > DayMinutes - 1)
            {
                last.EndMinute = DayMinutes - 1;

                if (last.StartMinute >= last.EndMinute)
                {
                    previous.Ranges.Remove(last);
                }
            }
        }

        private async void ChangeTimeZone()
        {
            var response = await ClientService.SendAsync(new GetTimeZones());
            if (response is TimeZones zones)
            {
                var popup = new ChooseTimeZonePopup(zones, _timeZone);

                var confirm = await ShowPopupAsync(popup);
                if (confirm == ModalPopupResult.Primary)
                {
                    _timeZone = popup.SelectedItem;
                    RaisePropertyChanged(nameof(ZoneName));
                    ShowDone();
                }
            }
        }

        protected override bool IsModified => !_cached.AreTheSame(GetSettings());

        protected override Function Save() => new SetBusinessOpeningHours(GetSettings());

        private BusinessOpeningHours? GetSettings()
        {
            if (!_isEnabled)
            {
                return null;
            }

            var intervals = new MutableVector<BusinessOpeningHoursInterval>();

            foreach (var day in _week)
            {
                foreach (var range in day.Ranges)
                {
                    // Ranges are relative to the day they belong to, and the end is allowed to spill
                    // over into the next one, which is what businessOpeningHoursInterval expects.
                    intervals.Add(new BusinessOpeningHoursInterval(
                        day.StartMinute + range.StartMinute,
                        day.StartMinute + range.EndMinute));
                }
            }

            if (intervals.Count == 0)
            {
                return null;
            }

            return new BusinessOpeningHours(_timeZone?.Id ?? _timeZoneId, intervals);
        }
    }
}
