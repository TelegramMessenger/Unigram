//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using Telegram.Common;
using Telegram.Converters;
using Telegram.Services;

namespace Telegram.ViewModels.Business
{
    public partial class BusinessHoursRange
    {
        public BusinessHoursRange(int startMinute, int endMinute)
        {
            StartMinute = startMinute;
            EndMinute = endMinute;
        }

        public static BusinessHoursRange FromMinutes(int start, int end)
        {
            return new BusinessHoursRange(start, end);
        }

        // Minutes from the start of the day the range belongs to. The end may run into the next
        // day, up to 2 * 24 * 60 - 1, and a day open around the clock ends at 23:59, not 24:00.
        public int StartMinute { get; set; }

        public int EndMinute { get; set; }

        public TimeSpan Start => TimeSpan.FromMinutes(StartMinute);

        public TimeSpan End => TimeSpan.FromMinutes(EndMinute);

        public override string ToString()
        {
            var start = Formatter.Time(DateTime.Today.Add(Start));
            var end = Formatter.Time(DateTime.Today.Add(End));

            if (EndMinute > 24 * 60)
            {
                end = string.Format(Strings.BusinessHoursNextDay, end);
            }

            return string.Format("{0} - {1}", start, end);
        }
    }

    public partial class BusinessDay
    {
        public BusinessDay(DayOfWeek dayOfWeek)
        {
            DayOfWeek = dayOfWeek;
        }

        public DayOfWeek DayOfWeek { get; }

        public int IndexOfWeek
        {
            get
            {
                return DayOfWeek switch
                {
                    DayOfWeek.Monday => 0,
                    DayOfWeek.Tuesday => 1,
                    DayOfWeek.Wednesday => 2,
                    DayOfWeek.Thursday => 3,
                    DayOfWeek.Friday => 4,
                    DayOfWeek.Saturday => 5,
                    DayOfWeek.Sunday => 6,
                    _ => 0
                };
            }
        }

        public int StartMinute => IndexOfWeek * 60 * 24;
        public int EndMinute => StartMinute + 60 * 24;

        public List<BusinessHoursRange> Ranges { get; } = new();

        public string Name => LocaleService.Current.CurrentCulture.DateTimeFormat.GetDayName(DayOfWeek);

        public string Description
        {
            get
            {
                if (Ranges.Count == 0)
                {
                    return Strings.BusinessHoursDayClosed;
                }
                else if (IsFull)
                {
                    return Strings.BusinessHoursDayFullOpened;
                }

                return string.Join(", ", Ranges);
            }
        }

        public bool IsFull
        {
            get
            {
                if (Ranges.Count == 0)
                {
                    return false;
                }

                var last = 0;

                foreach (var range in Ranges)
                {
                    if (last < range.StartMinute)
                    {
                        return false;
                    }

                    last = range.EndMinute;
                }

                return last == 24 * 60 - 1 || last == 24 * 60;
            }
        }

        public string Description2
        {
            get
            {
                if (Ranges.Count == 0)
                {
                    return Strings.BusinessHoursProfileClose;
                }
                else if (Ranges.Count == 1 && Ranges[0].Start == TimeSpan.Zero && Ranges[0].End == TimeSpan.FromHours(24))
                {
                    return Strings.BusinessHoursProfileOpen;
                }

                return string.Join("\n", Ranges);
            }
        }

        public string DescriptionAt(TimeSpan offset)
        {
            if (Ranges.Count == 0)
            {
                return Strings.BusinessHoursProfileClose;
            }
            else if (Ranges.Count == 1 && Ranges[0].Start == TimeSpan.Zero && Ranges[0].End == TimeSpan.FromHours(24))
            {
                return Strings.BusinessHoursProfileOpen;
            }

            return string.Join("\n", Ranges.Where(x => x.Start > offset || (x.Start < offset && x.End > offset)));
        }

        public bool IsOpen => Ranges.Count > 0;

        public bool IsOpen24 => Ranges.Count == 1 && Ranges[0].Start == TimeSpan.Zero && Ranges[0].End == TimeSpan.FromHours(24);

        public bool IsOpenAt(TimeSpan time)
        {
            return Ranges.Any(x => time.IsBetween(x.Start, x.End));
        }

        public static bool GetRelativeRange2(int start, int end, int rangeStart, int rangeEnd, int tolerance, out int newStart, out int newEnd, out bool consumed)
        {
            // Included, Included
            if (start > rangeStart && end <= rangeEnd)
            {
                newStart = start;
                newEnd = end;
                consumed = true;
            }
            // Before, Included
            else if (start <= rangeStart && end > rangeStart && end < rangeEnd)
            {
                newStart = rangeStart;
                newEnd = end;
                consumed = false;
            }
            // Included, After
            else if (start > rangeStart && start < rangeEnd && end > rangeEnd)
            {
                if (end <= rangeEnd + tolerance)
                {
                    newStart = start;
                    newEnd = end;
                    consumed = true;
                }
                else
                {
                    newStart = start;
                    newEnd = rangeEnd;
                    consumed = false;
                }
            }
            // Before, After
            else if (start <= rangeStart && end >= rangeEnd)
            {
                newStart = rangeStart;
                newEnd = rangeEnd;
                consumed = false;
            }
            else
            {
                newStart = -1;
                newEnd = end;
                consumed = false;
                return false;
            }

            return true;
        }
    }
}
