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
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Host;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsAutoDeletePage : LoomHostedPage
    {
        public SettingsAutoDeletePage()
        {
            ShowHeader = false;
            Title = Strings.AutoDeleteMessages;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsAutoDeleteView>();
    }

    [LoomPage("SettingsAutoDeletePage.loom")]
    public sealed partial class SettingsAutoDeleteView : LoomPageBase
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        // The presets, then at most one custom time.
        private const int MaxLifetimes = 5;

        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.GlobalAutoDeleteInfo);

        private Lifetime[] _lifetimes;
        private int _selected;
        private double _scrolled;
        private double _progress;

        public SettingsAutoDeleteView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _lifetimes = new[]
            {
                new Lifetime(0,                 Strings.ShortMessageLifetimeForever),
                new Lifetime(60 * 60 * 24,      Locale.FormatTtl(60 * 60 * 24)),
                new Lifetime(60 * 60 * 24 * 7,  Locale.FormatTtl(60 * 60 * 24 * 7)),
                new Lifetime(60 * 60 * 24 * 31, Locale.FormatTtl(60 * 60 * 24 * 31))
            };
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            var response = await ClientService.SendAsync(new GetDefaultMessageAutoDeleteTime());
            if (response is MessageAutoDeleteTime messageTtl)
            {
                UpdateSelection(messageTtl.Time, false);
            }
        }

        private IReadOnlyList<Lifetime> Lifetimes => _lifetimes;

        private int Selected => _selected;

        private IReadOnlyList<LoomSpan> Info => _info;

        private double Rest => TitleRest;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame the list moves, so the back button follows the same value as the title.
        private double Scrolled
        {
            get => _scrolled;
            set
            {
                _scrolled = value;
                var progress = Math.Clamp((value - TitleRest) / StickyHeader.CollapseRange, 0, 1);
                if (progress != _progress)
                {
                    _progress = progress;
                    Host?.Collapse(progress);
                }
            }
        }

        private void Choose(int value)
        {
            UpdateSelection(value, true);
        }

        private async void SetCustomTime()
        {
            var popup = new ChatTtlPopup(ChatTtlType.Auto);
            var confirm = await ShowPopupAsync(popup);

            if (confirm == ModalPopupResult.Primary)
            {
                UpdateSelection(popup.Value, true);
            }
        }

        private async void UpdateSelection(int value, bool sync)
        {
            if (_selected == value)
            {
                return;
            }

            if (sync && value != 0 && _selected == 0)
            {
                var confirm = await ShowPopupAsync(string.Format(Strings.AutoDeleteConfirmMessage, Locale.FormatTtl(value)), Strings.MessageLifetime, Strings.AutoDeleteConfirm, Strings.Cancel);
                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }
            }

            if (Array.FindIndex(_lifetimes, x => x.Value == value) < 0)
            {
                var lifetimes = new Lifetime[Math.Min(_lifetimes.Length + 1, MaxLifetimes)];
                Array.Copy(_lifetimes, lifetimes, lifetimes.Length - 1);
                lifetimes[lifetimes.Length - 1] = new Lifetime(value, Locale.FormatTtl(value));

                _lifetimes = lifetimes;
                RaisePropertyChanged(nameof(Lifetimes));
            }

            _selected = value;
            RaisePropertyChanged(nameof(Selected));

            if (sync)
            {
                ClientService.Send(new SetDefaultMessageAutoDeleteTime(new MessageAutoDeleteTime(value)));
            }
        }

        private sealed record Lifetime(int Value, string Text);
    }
}
