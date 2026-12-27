//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Native;
using Telegram.Services;
using Windows.Globalization;
using Windows.Globalization.DateTimeFormatting;
using Windows.System.UserProfile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Popups
{
    public sealed partial class ChooseTimePopup : ModalPopup
    {
        private const int ItemHeight = 40;

        private readonly string[] _hours;
        private readonly string[] _minutes;
        private readonly string[] _periods;

        private int _hour;
        private int _minute;
        private int _period;

        private bool _settling;

        public ChooseTimePopup(string title, TimeSpan time)
        {
            InitializeComponent();

            Title = title;
            PrimaryButtonText = Strings.Save;
            SecondaryButtonText = Strings.Cancel;
            DefaultButton = ModalPopupButton.Primary;

            var clock = GetClock();
            var twelveHours = clock == ClockIdentifiers.TwelveHour;

            _hours = Format("{hour.integer(1)}", clock, twelveHours ? 12 : 24, TimeSpan.FromHours(1));
            _minutes = Format("{minute.integer(2)}", clock, 60, TimeSpan.FromMinutes(1));
            _periods = twelveHours ? FormatPeriods(clock) : Array.Empty<string>();

            _hour = twelveHours ? time.Hours % 12 : time.Hours;
            _minute = time.Minutes;
            _period = twelveHours ? time.Hours / 12 : 0;

            SetPositions(clock, twelveHours);

            SetItems(HourHost, _hours.Length, _hour);
            SetItems(MinuteHost, _minutes.Length, _minute);
            SetItems(PeriodHost, _periods.Length, _period);
        }

        public TimeSpan Value => new(_hour + _period * 12, _minute, 0);

        private static string GetClock()
        {
            try
            {
                return GlobalizationPreferences.Clocks.FirstOrDefault() ?? ClockIdentifiers.TwentyFourHour;
            }
            catch (UnauthorizedAccessException)
            {
                // Windows can refuse to read the user's language and region preferences.
                return ClockIdentifiers.TwentyFourHour;
            }
        }

        private static DateTimeFormatter CreateFormatter(string format, string clock)
        {
            return new DateTimeFormatter(format, new[] { NativeUtils.GetCurrentCulture() }, "ZZ", CalendarIdentifiers.Gregorian, clock);
        }

        private static string[] Format(string format, string clock, int count, TimeSpan step)
        {
            var formatter = CreateFormatter(format, clock);
            var midnight = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var items = new string[count];

            for (int i = 0; i < count; i++)
            {
                // In UTC, so that the rules of the local time zone cannot shift the hours.
                items[i] = formatter.Format(midnight.AddTicks(step.Ticks * i), "Etc/UTC");
            }

            return items;
        }

        private static string[] FormatPeriods(string clock)
        {
            var periods = Format("{period.abbreviated(2)}", clock, 2, TimeSpan.FromHours(12));

            // Languages that only write times with 24 hours have no text for one or both.
            if (periods.All(x => x.Any(char.IsLetter)))
            {
                return periods;
            }

            var format = CultureInfo.InvariantCulture.DateTimeFormat;
            return new[] { format.AMDesignator, format.PMDesignator };
        }

        private void SetPositions(string clock, bool twelveHours)
        {
            var periodFirst = false;

            if (twelveHours)
            {
                var pattern = CreateFormatter("hour minute", clock).Patterns[0];
                periodFirst = pattern.IndexOf("{period", StringComparison.Ordinal) < pattern.IndexOf("{hour", StringComparison.Ordinal);
            }
            else
            {
                PeriodHost.Visibility = Visibility.Collapsed;
                PeriodOverlay.Visibility = Visibility.Collapsed;
                SecondPickerSpacing.Visibility = Visibility.Collapsed;

                LayoutRoot.ColumnDefinitions[4].Width = new GridLength(0);
            }

            HourHost.TabIndex = periodFirst ? 1 : 0;
            MinuteHost.TabIndex = periodFirst ? 2 : 1;
            PeriodHost.TabIndex = periodFirst ? 0 : 2;

            // Hours stay on the left of minutes in every language: only the period changes side.
            var periodOnLeft = periodFirst != (LocaleService.Current.FlowDirection == FlowDirection.RightToLeft);
            var hourPosition = twelveHours && periodOnLeft ? 2 : 0;

            Grid.SetColumn(HourHost, hourPosition);
            Grid.SetColumn(HourOverlay, hourPosition);

            Grid.SetColumn(MinuteHost, hourPosition + 2);
            Grid.SetColumn(MinuteOverlay, hourPosition + 2);

            Grid.SetColumn(PeriodHost, hourPosition == 0 ? 4 : 0);
            Grid.SetColumn(PeriodOverlay, hourPosition == 0 ? 4 : 0);
        }

        private static void SetItems(ListView host, int count, int selected)
        {
            var items = new List<int>(count);

            for (int i = 0; i < count; i++)
            {
                items.Add(i);
            }

            host.ItemsSource = items;
            host.SelectedIndex = count > 0 ? selected : -1;
        }

        private void HourHost_Loaded(object sender, RoutedEventArgs e)
        {
            OnLoaded(HourHost, HourHost_ViewChanged);
        }

        private void MinuteHost_Loaded(object sender, RoutedEventArgs e)
        {
            OnLoaded(MinuteHost, MinuteHost_ViewChanged);
        }

        private void PeriodHost_Loaded(object sender, RoutedEventArgs e)
        {
            OnLoaded(PeriodHost, PeriodHost_ViewChanged);
        }

        private void HourHost_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            OnViewChanged(HourHost, sender, e);
        }

        private void MinuteHost_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            OnViewChanged(MinuteHost, sender, e);
        }

        private void PeriodHost_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            OnViewChanged(PeriodHost, sender, e);
        }

        private void OnLoaded(ListView host, EventHandler<ScrollViewerViewChangedEventArgs> viewChanged)
        {
            var scrollingHost = host.GetScrollViewer();
            if (scrollingHost == null || host.SelectedIndex == -1)
            {
                return;
            }

            scrollingHost.ViewChanged -= viewChanged;

            host.ScrollIntoView(host.SelectedItem);
            scrollingHost.UpdateLayout();
            scrollingHost.TryChangeView(null, host.SelectedIndex * ItemHeight, null, true);

            scrollingHost.ViewChanged += viewChanged;
        }

        private void OnViewChanged(ListView host, object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (e.IsIntermediate || sender is not ScrollViewer scrollingHost)
            {
                return;
            }

            var index = (int)Math.Round(scrollingHost.VerticalOffset / ItemHeight);
            if (index >= 0 && index < host.Items.Count)
            {
                // The list is there already, and scrolling to it would end a scroll that is still to come.
                _settling = true;
                host.SelectedIndex = index;
                _settling = false;
            }
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Ctrl and a click clear the selection: the time stays the one that was chosen.
            if (sender is not ListView host || host.SelectedIndex == -1)
            {
                return;
            }

            if (host == HourHost)
            {
                _hour = host.SelectedIndex;
            }
            else if (host == MinuteHost)
            {
                _minute = host.SelectedIndex;
            }
            else
            {
                _period = host.SelectedIndex;
            }

            if (!_settling)
            {
                host.GetScrollViewer()?.TryChangeView(null, host.SelectedIndex * ItemHeight, null);
            }
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue || args.Item is not int value)
            {
                return;
            }

            var items = sender == HourHost ? _hours : sender == MinuteHost ? _minutes : _periods;

            args.ItemContainer.Content = items[value];
            args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetName(args.ItemContainer, items[value]);
            args.Handled = true;
        }
    }
}
