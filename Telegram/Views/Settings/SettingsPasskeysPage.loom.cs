//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsPasskeysPage : LoomHostedPage
    {
        public SettingsPasskeysPage()
        {
            ShowHeader = false;
            Title = Strings.Passkey;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsPasskeysView>();
    }

    [LoomPage("SettingsPasskeysPage.loom")]
    public sealed partial class SettingsPasskeysView : LoomPageBase<SettingsPasskeysView>
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private readonly ObservableCollection<Passkey> _items = new();
        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.PasskeyTopInfo);
        private readonly IReadOnlyList<LoomSpan> _footer = LoomMarkdown.Spans(Strings.PasskeyInfo, "learnMore");
        private bool _loaded;
        private double _scrolled;
        private double _progress;

        public SettingsPasskeysView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _items.CollectionChanged += OnCollectionChanged;
        }

        private void OnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            RaisePropertyChanged(nameof(CanAdd));
        }

        private ObservableCollection<Passkey> Passkeys => _items;

        private void Write(Passkey passkey, ref PasskeyRow row)
        {
            row.Id = passkey.Id;
            row.Name = passkey.Name.Length > 0 ? passkey.Name : Strings.PasskeyUnknown;
            row.Date = passkey.LastUsageDate != 0
                ? string.Format(Strings.PasskeyLastUsedOn, Formatter.DateAt(passkey.LastUsageDate))
                : string.Format(Strings.PasskeyCreatedOn, Formatter.DateAt(passkey.AdditionDate));
            row.Emoji = passkey.SoftwareIconCustomEmojiId;
        }

        private bool CanAdd => _items.Count < ClientService.Options.LoginPasskeyCountMax;

        private IReadOnlyList<LoomSpan> Info => _info;

        private IReadOnlyList<LoomSpan> Footer => _footer;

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

        // The view lives as long as its page, which comes back to it from the pages it opens.
        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (_loaded)
            {
                return;
            }

            _loaded = true;

            var response = await ClientService.SendAsync(new GetLoginPasskeys());
            if (response is Passkeys passkeys)
            {
                foreach (var passkey in passkeys.PasskeysValue)
                {
                    _items.Add(passkey);
                }
            }
        }

        private async void LearnMore()
        {
            if (!PasskeyManager.IsSupported())
            {
                ShowPopup(Strings.PasskeyNotSupportedText, Strings.AppName, Strings.OK);
                return;
            }

            var confirm = await ShowPopupAsync(new SettingsPasskeysIntroPopup());
            if (confirm == ModalPopupResult.Primary)
            {
                CreateImpl();
            }
        }

        private void Create()
        {
            if (!PasskeyManager.IsSupported())
            {
                ShowPopup(Strings.PasskeyNotSupportedText, Strings.AppName, Strings.OK);
                return;
            }

            CreateImpl();
        }

        private async void CreateImpl()
        {
            var response = await PasskeyManager.AddLoginAsync(Window, ClientService);
            if (response is Passkey passkey)
            {
                _items.Insert(0, passkey);
                ShowToast(string.Format("**{0}**\n{1}", Strings.PasskeyAddedTitle, string.Format(Strings.PasskeyAddedText, passkey.Name)));
            }
            else if (response is Error { Code: not -2147023673 and not -2146893770 } error)
            {
                ShowToast(error);
            }
        }

        private void Remove(string id)
        {
            var passkey = PasskeyOf(id);
            if (passkey != null)
            {
                Delete(passkey);
            }
        }

        // The page can't say what type its pointer's position is.
        private void Menu(string id, LoomValue x, LoomValue y)
        {
            var passkey = PasskeyOf(id);
            if (passkey == null)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Delete, passkey, Strings.Delete, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter.Element, new Point((float)x.ToDouble(), (float)y.ToDouble()));
        }

        private async void Delete(Passkey passkey)
        {
            var confirm = await ShowPopupAsync(Strings.PasskeyDeleteText, Strings.PasskeyDeleteTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                _items.Remove(passkey);
                ClientService.Send(new RemoveLoginPasskey(passkey.Id));
            }
        }

        private Passkey PasskeyOf(string id)
        {
            foreach (var passkey in _items)
            {
                if (passkey.Id == id)
                {
                    return passkey;
                }
            }

            return null;
        }
    }
}
