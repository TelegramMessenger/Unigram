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
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Host;
using Telegram.Views.Popups;
using Telegram.Views.Settings.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsSessionsPage : LoomHostedPage
    {
        public SettingsSessionsPage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.SessionsTitle;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsSessionsView>();
    }

    [LoomPage("SettingsSessionsPage.loom")]
    public sealed partial class SettingsSessionsView : LoomPageBase
    {
        private readonly int[] _sessionTtlDays = new[]
        {
            7,
            30,
            90,
            180,
            365
        };

        private readonly string[] _sessionTtlTitles = new[]
        {
            Locale.Declension(Strings.R.Weeks, 1),
            Locale.Declension(Strings.R.Months, 1),
            Locale.Declension(Strings.R.Months, 3),
            Locale.Declension(Strings.R.Months, 6),
            Locale.Declension(Strings.R.Years, 1)
        };

        private readonly ObservableCollection<Session> _current = new();
        private readonly ObservableCollection<Session> _pending = new();
        private readonly ObservableCollection<Session> _others = new();

        private int _sessionTtl;

        public SettingsSessionsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            var response = await ClientService.SendAsync(new GetActiveSessions());
            if (response is not Sessions sessions)
            {
                return;
            }

            int? period = null;

            var max = int.MaxValue;
            foreach (var days in _sessionTtlDays)
            {
                int abs = Math.Abs(sessions.InactiveSessionTtlDays - days);
                if (abs < max)
                {
                    max = abs;
                    period = days;
                }
            }

            _sessionTtl = period ?? _sessionTtlDays[2];
            RaisePropertyChanged(nameof(SessionTtl));

            _current.Clear();
            _pending.Clear();
            _others.Clear();

            foreach (var item in sessions.SessionsValue)
            {
                if (item.IsCurrent)
                {
                    _current.Add(item);
                }
                else if (item.IsPasswordPending)
                {
                    _pending.Add(item);
                }
                else
                {
                    _others.Add(item);
                }
            }
        }

        private ObservableCollection<Session> Current => _current;

        private ObservableCollection<Session> Pending => _pending;

        private ObservableCollection<Session> Others => _others;

        private void Write(Session session, ref DeviceRow row)
        {
            var icon = SettingsSessionPopup.IconForSession(session);

            row.Id = session.Id;
            row.Name = session.DeviceModel;
            row.App = string.Format("{0} {1}", session.ApplicationName, session.ApplicationVersion);
            row.Place = string.Format("{0} \u2022 {1}", session.Location, session.IsCurrent ? Strings.Online : Converters.Formatter.DateExtended(session.LastActiveDate));
            row.Glyph = icon.Glyph;
            row.Color = string.Format("#{0:x2}{1:x2}{2:x2}", icon.Background.R, icon.Background.G, icon.Background.B);
        }

        private IReadOnlyList<string> SessionTtlTitles => _sessionTtlTitles;

        private int SessionTtl
        {
            get => Array.IndexOf(_sessionTtlDays, _sessionTtl);
            set
            {
                if (value >= 0 && value < _sessionTtlDays.Length && _sessionTtl != _sessionTtlDays[value])
                {
                    ClientService.Send(new SetInactiveSessionTtl(_sessionTtl = _sessionTtlDays[value]));
                    RaisePropertyChanged();
                }
            }
        }

        private async void Rename()
        {
            if (_current.Count == 0)
            {
                return;
            }

            var session = _current[0];

            var popup = new InputPopup();
            popup.Title = Strings.RenameCurrentDevice;
            popup.PlaceholderText = Strings.DeviceName;
            popup.PrimaryButtonText = Strings.OK;
            popup.SecondaryButtonText = Strings.Cancel;
            popup.Text = session.DeviceModel;
            popup.MaxLength = 32;

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary && popup.Text != AppSettings.Diagnostics.DeviceName)
            {
                session.DeviceModel = popup.Text;
                CurrentRowChanged(0);

                AppSettings.Diagnostics.DeviceName = popup.Text;
                ClientService.Close(true);
            }
        }

        private async void TerminateOthers()
        {
            var terminate = await ShowPopupAsync(Strings.AreYouSureSessions, Strings.AreYouSureSessionsTitle, Strings.Terminate, Strings.Cancel);
            if (terminate == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(new TerminateAllOtherSessions());
                if (response is Ok)
                {
                    _pending.Clear();
                    _others.Clear();
                }
                else if (response is Error error)
                {
                    Logger.Error(error.Message);
                }
            }
        }

        private async void Terminate(long id)
        {
            var session = Find(_current, id) ?? Find(_pending, id) ?? Find(_others, id);
            if (session == null)
            {
                return;
            }

            var dialog = new SettingsSessionPopup(session);

            var confirm = await ShowPopupAsync(dialog);
            if (confirm != ModalPopupResult.Primary)
            {
                if (session.CanAcceptCalls != dialog.CanAcceptCalls)
                {
                    session.CanAcceptCalls = dialog.CanAcceptCalls;
                    ClientService.Send(new ToggleSessionCanAcceptCalls(session.Id, dialog.CanAcceptCalls));
                }

                if (session.CanAcceptSecretChats != dialog.CanAcceptSecretChats)
                {
                    session.CanAcceptSecretChats = dialog.CanAcceptSecretChats;
                    ClientService.Send(new ToggleSessionCanAcceptSecretChats(session.Id, dialog.CanAcceptSecretChats));
                }

                return;
            }

            var terminate = await ShowPopupAsync(Strings.TerminateSessionQuestion, Strings.AppName, Strings.OK, Strings.Cancel);
            if (terminate == ModalPopupResult.Primary)
            {
                var response = await ClientService.SendAsync(new TerminateSession(session.Id));
                if (response is Ok)
                {
                    _pending.Remove(session);
                    _others.Remove(session);
                }
                else if (response is Error error)
                {
                    Logger.Error(error.Message);
                }
            }
        }

        private static Session? Find(ObservableCollection<Session> sessions, long id)
        {
            foreach (var session in sessions)
            {
                if (session.Id == id)
                {
                    return session;
                }
            }

            return null;
        }
    }
}
