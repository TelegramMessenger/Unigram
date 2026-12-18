//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System.ComponentModel;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Settings
{
    [LoomPage("SettingsNotificationsExceptions.loom")]
    public sealed unsafe partial class SettingsNotificationsExceptionsLoom : LoomViewBase<SettingsNotificationsExceptionsViewModel>
    {
        private SettingsNotificationsScope _scope;
        private readonly LoomChats _chats;

        // The view model is navigated to before its page opens this, so it has its list.
        public SettingsNotificationsExceptionsLoom(SettingsNotificationsExceptionsViewModel viewModel)
            : base(viewModel)
        {
            _chats = new LoomChats(viewModel.ClientService, viewModel.Aggregator, viewModel.Items);
        }

        private bool Alert => ViewModel.Scope.Alert;

        private bool Preview
        {
            get => ViewModel.Scope.Preview;
            set
            {
                ViewModel.Scope.Preview = value;
                ViewModel.Scope.Save();
            }
        }

        private string SoundTitle => ViewModel.Scope.SoundTitle;

        private LoomChats Chats => _chats;

        private string Description(LoomChat row) => SettingsNotificationsExceptionsViewModel.GetDescription(ClientService, row.Chat);

        // The page can't say what type its pointer's position is.
        private void ToggleAlert(LoomValue x, LoomValue y)
        {
            ViewModel.CreateAlertMenu()?.ShowAt(Presenter.Element, new Point((float)x.ToDouble(), (float)y.ToDouble()));
        }

        private void Open(long chatId)
        {
            ViewModel.ShowPopup(new ChatNotificationsPopup(), chatId);
        }

        private void Menu(long chatId, LoomValue x, LoomValue y)
        {
            var chat = ClientService.GetChat(chatId);
            if (chat == null)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ViewModel.Remove, chat, Strings.Delete, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter.Element, new Point((float)x.ToDouble(), (float)y.ToDouble()));
        }

        protected override void OnOpened()
        {
            _scope = ViewModel.Scope;
            _scope.PropertyChanged += OnScopeChanged;

            ViewModel.Aggregator.Subscribe<UpdateChatNotificationSettings>(this, Handle);

            // The XAML list asks for its rows by scrolling; one request has them all.
            _ = ViewModel.Items.LoadMoreItemsAsync(0);
        }

        protected override void OnClosing()
        {
            if (_scope != null)
            {
                _scope.PropertyChanged -= OnScopeChanged;
                _scope = null;
            }

            ViewModel.Aggregator.Unsubscribe(this);

            _chats.Dispose();
        }

        // From TDLib's thread.
        private void Handle(UpdateChatNotificationSettings update)
        {
            _chats.Refresh(update.ChatId);
        }

        private void OnScopeChanged(object sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(SettingsNotificationsScope.Alert):
                    Update(nameof(Alert));
                    break;
                case nameof(SettingsNotificationsScope.Preview):
                    Update(nameof(Preview));
                    break;
                case nameof(SettingsNotificationsScope.SoundTitle):
                    Update(nameof(SoundTitle));
                    break;
            }
        }
    }
}
