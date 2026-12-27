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
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Business
{
    public sealed partial class BusinessRepliesPage : LoomHostedPage
    {
        public BusinessRepliesPage()
        {
            ShowHeader = false;
            Title = Strings.BusinessReplies;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<BusinessRepliesView>();
    }

    [LoomPage("BusinessRepliesPage.loom")]
    public sealed partial class BusinessRepliesView : LoomPageBase, IHandle
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private readonly DiffObservableCollection<QuickReplyShortcut> _shortcuts = new(new DiffHandler<QuickReplyShortcut>((x, y) => x.Id == y.Id));
        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.BusinessRepliesInfo);
        private double _scrolled;
        private double _progress;
        private int _renaming;

        public BusinessRepliesView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateQuickReplyShortcuts>(this, Handle)
                .Subscribe<UpdateQuickReplyShortcut>(Handle);
        }

        protected override bool StaysLoaded => true;

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            ReadShortcuts();

            ClientService.LoadQuickReplyShortcuts();
            return Task.CompletedTask;
        }

        private DiffObservableCollection<QuickReplyShortcut> Shortcuts => _shortcuts;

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

        private void Write(QuickReplyShortcut shortcut, ref ShortcutRow row)
        {
            var reply = LoomQuickReply.Of(ClientService, shortcut, template: false);

            row.Id = shortcut.Id;
            row.User = reply.User;
            row.Name = reply.Name;
            row.Brief = reply.Brief;
            row.Thumbnail = reply.Thumbnail;
            row.More = reply.More;
        }

        protected override ProfilePictureSource? GetGivenPicture(long key) => LoomQuickReply.GetPicture(ClientService, key);

        private void Handle(UpdateQuickReplyShortcuts update)
        {
            BeginOnUIThread(ReadShortcuts);
        }

        private void Handle(UpdateQuickReplyShortcut update)
        {
            BeginOnUIThread(ReadShortcuts);
        }

        private void ReadShortcuts()
        {
            var items = ClientService.GetQuickReplyShortcuts();
            _shortcuts.ReplaceDiff(items);

            // The diff keeps the old object of a shortcut that stays, and an update brings a new one.
            for (int i = 0; i < items.Count && i < _shortcuts.Count; i++)
            {
                if (_shortcuts[i] != items[i])
                {
                    _shortcuts[i] = items[i];
                }
            }
        }

        private QuickReplyShortcut? Find(long id)
        {
            foreach (var shortcut in _shortcuts)
            {
                if (shortcut.Id == id)
                {
                    return shortcut;
                }
            }

            return null;
        }

        // The page takes the drop from this one change, so it has to come before any other update.
        private async void Move(int id, int? before)
        {
            var (from, to) = PlacesOf(_shortcuts, x => x.Id == id, before == null ? null : x => x.Id == before);

            if (from < 0 || to < 0 || from >= _shortcuts.Count || to >= _shortcuts.Count)
            {
                return;
            }

            _shortcuts.Move(from, to);

            var order = new MutableVector<int>();

            foreach (var shortcut in _shortcuts)
            {
                order.Add(shortcut.Id);
            }

            var response = await ClientService.SendAsync(new ReorderQuickReplyShortcuts(order));
            if (response is Error error)
            {
                ReadShortcuts();
                ShowToast(error);
            }
        }

        private void Open(long id)
        {
            if (Find(id) is QuickReplyShortcut shortcut)
            {
                NavigationService.Navigate(typeof(ChatBusinessRepliesPage), new ChatBusinessRepliesIdNavigationArgs(shortcut.Name));
            }
        }

        private void Menu(long id, double x, double y)
        {
            if (Find(id) is not QuickReplyShortcut shortcut)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Rename, shortcut, Strings.Edit, Icons.Edit);
            flyout.CreateFlyoutItem(Delete, shortcut, Strings.Delete, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private async void Create()
        {
            var popup = new InputPopup
            {
                Title = Strings.BusinessRepliesNewTitle,
                Header = Strings.BusinessRepliesNewMessage,
                PrimaryButtonText = Strings.Done,
                SecondaryButtonText = Strings.Cancel,
                PlaceholderText = Strings.BusinessRepliesNamePlaceholder,
                MaxLength = 32,
                MinLength = 1,
            };

            _renaming = 0;
            popup.Validating += OnValidating;

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary)
            {
                NavigationService.Navigate(typeof(ChatBusinessRepliesPage), new ChatBusinessRepliesIdNavigationArgs(popup.Text));
            }
        }

        private async void Rename(QuickReplyShortcut shortcut)
        {
            var popup = new InputPopup
            {
                Title = Strings.BusinessRepliesEditTitle,
                Header = Strings.BusinessRepliesEditMessage,
                PrimaryButtonText = Strings.Done,
                SecondaryButtonText = Strings.Cancel,
                PlaceholderText = Strings.BusinessRepliesNamePlaceholder,
                Text = shortcut.Name,
                MaxLength = 32,
                MinLength = 1,
            };

            _renaming = shortcut.Id;
            popup.Validating += OnValidating;

            var confirm = await ShowPopupAsync(popup);
            if (confirm == ModalPopupResult.Primary && popup.Text != ClientService.GetQuickReplyShortcut(shortcut.Id)?.Name)
            {
                var response = await ClientService.SendAsync(new SetQuickReplyShortcutName(shortcut.Id, popup.Text));
                if (response is Error error)
                {
                    ShowToast(error);
                }
            }
        }

        private void OnValidating(object? sender, InputPopupValidatingEventArgs args)
        {
            // The service finds the shortcut being renamed too, and its own name isn't taken. An update may have changed
            // that name since the popup opened.
            var name = ClientService.GetQuickReplyShortcut(_renaming)?.Name;
            var available = string.Equals(args.Text, name, StringComparison.OrdinalIgnoreCase)
                ? ClientEx.CheckQuickReplyShortcutName(args.Text)
                : ClientService.CheckQuickReplyShortcutName(args.Text);

            if (!available)
            {
                ShowToast(Strings.BusinessRepliesNameBusy, ToastPopupIcon.Error);
                args.Cancel = true;
            }
        }

        private async void Delete(QuickReplyShortcut shortcut)
        {
            var title = Locale.Declension(Strings.R.BusinessRepliesDeleteTitle, 1);
            var message = Locale.Declension(Strings.R.BusinessRepliesDeleteMessage, 1);

            var confirm = await ShowPopupAsync(message, title, Strings.Remove, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                ClientService.Send(new DeleteQuickReplyShortcut(shortcut.Id));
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
