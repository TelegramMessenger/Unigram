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
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Business
{
    public abstract partial class LoomBusinessPage : LoomHostedPage
    {
        private readonly Button? _done;

        // A page with no animation over its title keeps the header of the other pages.
        protected LoomBusinessPage(string title, bool hasHero = true)
        {
            Title = title;

            if (!hasHero)
            {
                UseAction(Strings.Done);
                return;
            }

            ShowHeader = false;

            _done = new Button
            {
                Content = Strings.Done,
                Style = BootStrapper.Current.Resources["AccentButtonStyle"] as Style,
                Visibility = Visibility.Collapsed
            };

            _done.Click += OnDoneClick;

            // Not UseAction: the header's action stays where it is while the title collapses.
            UseStickyChrome(_done);
        }

        internal void ShowDone(bool visible)
        {
            if (_done != null)
            {
                _done.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                ShowAction(visible);
            }
        }

        private void OnDoneClick(object sender, RoutedEventArgs e)
        {
            (DataContext as ILoomHosted)?.OnAction();
        }
    }

    // A business feature's page: a collapsing title, settings read from the account, and Done once they differ.
    public abstract class LoomBusinessView : LoomPageBase
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private IReadOnlyList<LoomSpan> _info;
        private string _unsavedChanges;
        private double _scrolled;
        private double _progress;
        private bool _loaded;
        private bool _saving;
        private bool _completed;
        private bool _opened;

        protected LoomBusinessView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, string info, string unsavedChanges)
            : base(clientService, settingsService, aggregator)
        {
            _info = LoomMarkdown.Spans(info);
            _unsavedChanges = unsavedChanges;
        }

        // For a view that several features share, before it opens.
        protected void Describe(string info, string unsavedChanges)
        {
            _info = LoomMarkdown.Spans(info);
            _unsavedChanges = unsavedChanges;
        }

        protected IReadOnlyList<LoomSpan> Info => _info;

        protected double Rest => TitleRest;

        protected double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame it moves, so the back button follows the same value as the title.
        protected double Scrolled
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

        // The full info is null when TDLib couldn't give it.
        protected abstract Task LoadAsync(UserFullInfo? fullInfo);

        protected abstract bool IsModified { get; }

        // Only asked for while IsModified, and once Validate has agreed.
        protected abstract Function Save();

        // Asked before saving. A page that answers false shows what is missing.
        protected virtual bool Validate() => true;

        // Shows a page that belongs to this one. What was changed is kept without asking, by a view that stays loaded.
        protected void Open(Type page, object parameter)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            _opened = NavigationService.Navigate(page, parameter);
            _completed = _opened;
        }

        protected override void OnOpened()
        {
            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }

        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            // Back from any other page there was nothing unsaved, and the settings may have changed meanwhile.
            _loaded &= _opened;
            _opened = false;

            return OnNavigatedToAsync(parameter, mode, state);
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _completed = false;

            // UWP opens the page again on the same view when the app resumes, and what was changed stays.
            if (_loaded)
            {
                ShowDone();
                return;
            }

            var fullInfo = ClientService.GetUserFull(ClientService.Options.MyId);
            if (fullInfo == null)
            {
                var response = await ClientService.SendAsync(new GetUserFullInfo(ClientService.Options.MyId));
                fullInfo = response as UserFullInfo;

                // Left meanwhile, and there is nothing to show it on.
                if (Host == null)
                {
                    return;
                }
            }

            await LoadAsync(fullInfo);

            _loaded = true;
            ShowDone();
        }

        // Before the settings are read there is nothing to compare the page with.
        private bool HasChanged => _loaded && IsModified;

        protected void ShowDone()
        {
            (Host as LoomBusinessPage)?.ShowDone(HasChanged);
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _completed = !suspending;
        }

        // Asks to apply or discard unsaved changes, and cancels the navigation meanwhile.
        public override async void NavigatingFrom(NavigatingEventArgs args)
        {
            if (!_completed && !_saving && HasChanged)
            {
                args.Cancel = true;

                var confirm = await ShowPopupAsync(_unsavedChanges, Strings.UnsavedChanges, Strings.ChatThemeSaveDialogApply, Strings.ChatThemeSaveDialogDiscard);
                if (confirm == ModalPopupResult.Primary)
                {
                    Continue(args);
                }
                else if (confirm == ModalPopupResult.Secondary)
                {
                    _completed = true;
                    GoBack(args);
                }
            }
        }

        protected override void OnAction()
        {
            Continue(null);
        }

        private async void Continue(NavigatingEventArgs? args)
        {
            // A second press while the first is being saved, or the page is leaving, would go back twice.
            if (_saving || _completed)
            {
                return;
            }

            if (HasChanged)
            {
                if (!Validate())
                {
                    return;
                }

                _saving = true;
                var response = await ClientService.SendAsync(Save());
                _saving = false;

                if (response is Error error)
                {
                    ShowToast(error);
                    return;
                }

                // Left while it was being saved, so it is read again if it's shown again.
                if (_completed)
                {
                    _loaded = false;
                    return;
                }
            }

            _completed = true;
            GoBack(args);
        }
    }
}
