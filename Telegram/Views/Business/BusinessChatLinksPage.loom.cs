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
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.Views.Business.Popups;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Business
{
    public sealed partial class BusinessChatLinksPage : LoomHostedPage
    {
        public BusinessChatLinksPage()
        {
            ShowHeader = false;
            Title = Strings.BusinessLinks;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<BusinessChatLinksView>();
    }

    [LoomPage("BusinessChatLinksPage.loom")]
    public sealed partial class BusinessChatLinksView : LoomPageBase
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private readonly List<BusinessChatLink> _links = new();
        private IReadOnlyList<ChatLinkRow> _rows = Array.Empty<ChatLinkRow>();
        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.BusinessLinksInfo);
        private IReadOnlyList<LoomSpan> _footer = Array.Empty<LoomSpan>();
        private double _scrolled;
        private double _progress;
        private bool _creating;

        public BusinessChatLinksView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override bool StaysLoaded => true;

        private IReadOnlyList<ChatLinkRow> Links => _rows;

        private IReadOnlyList<LoomSpan> Info => _info;

        private IReadOnlyList<LoomSpan> Footer => _footer;

        private bool CanCreate => _links.Count < ClientService.Options.BusinessChatLinkCountMax;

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

        // Records rather than rows filled by Write, which can't hold a text's spans. An account has few links.
        private sealed record ChatLinkRow(string Id, string Title, string Clicks, IReadOnlyList<LoomSpan> Brief);

        private void ShowLinks()
        {
            var rows = new ChatLinkRow[_links.Count];

            for (int i = 0; i < rows.Length; i++)
            {
                var chatLink = _links[i];

                rows[i] = new ChatLinkRow(
                    chatLink.Link,
                    string.IsNullOrEmpty(chatLink.Title) ? chatLink.Link : chatLink.Title,
                    chatLink.ViewCount > 0 ? Locale.Declension(Strings.R.Clicks, chatLink.ViewCount) : Strings.NoClicks,
                    LoomMarkdown.Spans(string.IsNullOrEmpty(chatLink.Text.Text) ? Strings.NoText.AsFormattedText() : chatLink.Text));
            }

            _rows = rows;
            RaisePropertyChanged(nameof(Links));
            RaisePropertyChanged(nameof(CanCreate));
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            ReadFooter();

            var response = await ClientService.SendAsync(new GetBusinessChatLinks());
            if (response is BusinessChatLinks links)
            {
                _links.Clear();
                _links.AddRange(links.Links);
                ShowLinks();
            }
        }

        private async void ReadFooter()
        {
            if (!ClientService.TryGetUser(ClientService.Options.MyId, out User user))
            {
                return;
            }

            var restrictPhoneNumber = await ClientService.HasPrivacySettingsRuleAsync<UserPrivacySettingRuleRestrictAll>(new UserPrivacySettingShowPhoneNumber());
            var phoneNumber = "t.me/+" + user.PhoneNumber;

            string text;
            if (user.HasActiveUsername(out string username))
            {
                text = restrictPhoneNumber
                    ? string.Format(Strings.BusinessLinksFooterNoUsername, "t.me/" + username)
                    : string.Format(Strings.BusinessLinksFooterWithUsername, "t.me/" + username, phoneNumber);
            }
            else if (restrictPhoneNumber)
            {
                _footer = Array.Empty<LoomSpan>();
                RaisePropertyChanged(nameof(Footer));
                return;
            }
            else
            {
                text = string.Format(Strings.BusinessLinksFooterNoUsername, phoneNumber);
            }

            var formatted = ClientEx.ParseMarkdown(text, ClientEx.GetTextEntities(text));

            foreach (var entity in formatted.Entities)
            {
                if (entity.Type is TextEntityTypeUrl)
                {
                    entity.Type = new TextEntityTypeTextUrl(formatted.Text.Substring(entity.Offset, entity.Length));
                }
            }

            _footer = LoomMarkdown.Spans(formatted);
            RaisePropertyChanged(nameof(Footer));
        }

        private void CopyFooter(string url)
        {
            MessageHelper.CopyLink(XamlRoot, "https://" + url);
        }

        private async void Create()
        {
            if (_creating)
            {
                return;
            }

            _creating = true;
            var response = await ClientService.SendAsync(new CreateBusinessChatLink(new InputBusinessChatLink(string.Empty.AsFormattedText(false), string.Empty)));
            _creating = false;

            if (response is BusinessChatLink chatLink)
            {
                _links.Add(chatLink);
                ShowLinks();
                Open(chatLink);
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }
        }

        private void Open(string id)
        {
            if (LinkOf(id) is BusinessChatLink chatLink)
            {
                Open(chatLink);
            }
        }

        private void Open(BusinessChatLink chatLink)
        {
            ShowPopup(new BusinessChatLinkPopup(this, chatLink));
        }

        // The page can't say what type its pointer's position is.
        private void Menu(string id, double x, double y)
        {
            if (LinkOf(id) is not BusinessChatLink chatLink)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Copy, chatLink, Strings.Copy, Icons.Copy);
            flyout.CreateFlyoutItem(Rename, chatLink, Strings.Rename, Icons.Edit);
            flyout.CreateFlyoutItem(Delete, chatLink, Strings.Delete, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private BusinessChatLink? LinkOf(string id)
        {
            foreach (var chatLink in _links)
            {
                if (chatLink.Link == id)
                {
                    return chatLink;
                }
            }

            return null;
        }

        // The menu's items, which the link's own popup shows too.

        public void Copy(BusinessChatLink chatLink)
        {
            MessageHelper.CopyLink(XamlRoot, chatLink.Link);
        }

        public async void Rename(BusinessChatLink chatLink)
        {
            var popup = new InputPopup
            {
                Title = Strings.BusinessLinksRenameTitle,
                Header = Strings.BusinessLinksRenameMessage,
                PrimaryButtonText = Strings.Done,
                SecondaryButtonText = Strings.Cancel,
                PlaceholderText = Strings.BusinessLinksNamePlaceholder,
                Text = chatLink.Title,
                MaxLength = 32,
                MinLength = 1,
            };

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                Edit(chatLink, chatLink.Text, popup.Text);
            }
        }

        public async void Delete(BusinessChatLink chatLink)
        {
            var confirm = await ShowPopupAsync(Strings.BusinessLinksDeleteMessage, Strings.BusinessLinksDeleteTitle, Strings.Remove, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                ClientService.Send(new DeleteBusinessChatLink(chatLink.Link));

                // Reading the links again meanwhile puts other objects in the list.
                if (LinkOf(chatLink.Link) is BusinessChatLink held)
                {
                    _links.Remove(held);
                    ShowLinks();
                }

                NavigationService.HidePopup(typeof(BusinessChatLinkPopup));
            }
        }

        public async void Edit(BusinessChatLink chatLink, FormattedText text, string title)
        {
            Show(chatLink, text, title);

            var response = await ClientService.SendAsync(new EditBusinessChatLink(chatLink.Link, new InputBusinessChatLink(text, title)));
            if (response is BusinessChatLink updated)
            {
                Show(chatLink, updated.Text, updated.Title);
            }
        }

        private void Show(BusinessChatLink chatLink, FormattedText text, string title)
        {
            chatLink.Text = text;
            chatLink.Title = title;

            if (LinkOf(chatLink.Link) is BusinessChatLink held)
            {
                held.Text = text;
                held.Title = title;
                ShowLinks();
            }
        }

        protected override void OnOpened()
        {
            // The host's header starts at rest, and only a change moves it.
            _scrolled = 0;
            _progress = 0;
        }
    }
}
