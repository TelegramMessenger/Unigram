//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsNotificationsExceptionsPage : LoomHostedPage
    {
        // The page has its scope by now: it is navigated to before its host.
        protected override void OnNavigatedTo(Telegram.Navigation.Services.NavigatedEventArgs e)
        {
            Title = (DataContext as SettingsNotificationsExceptionsView)?.Title;
            base.OnNavigatedTo(e);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsNotificationsExceptionsView>();
    }

    [LoomPage("SettingsNotificationsExceptionsPage.loom")]
    public sealed partial class SettingsNotificationsExceptionsView : LoomPageBase, ILoomRows
    {
        private SettingsNotificationsScope _scope = null!;
        private IncrementalCollection<Chat> _items = null!;
        private LoomPeers? _peers;

        public SettingsNotificationsExceptionsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override bool StaysLoaded => true;

        // Before the host opens the page, which reads the scope's title and rows. It runs again when the page
        // comes back and when the app resumes, and the scope and the rows shown stay.
        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (_scope == null && parameter is SettingsNotificationsExceptionsScope scope)
            {
                _scope = scope switch
                {
                    SettingsNotificationsExceptionsScope.GroupChats => new SettingsNotificationsScope(ClientService, new NotificationSettingsScopeGroupChats(), scope, Strings.NotificationsGroups, Icons.People),
                    SettingsNotificationsExceptionsScope.ChannelChats => new SettingsNotificationsScope(ClientService, new NotificationSettingsScopeChannelChats(), scope, Strings.NotificationsChannels, Icons.Megaphone),
                    _ => new SettingsNotificationsScope(ClientService, new NotificationSettingsScopePrivateChats(), scope, Strings.NotificationsPrivateChats, Icons.Person),
                };

                var loader = new ExceptionsLoader(ClientService, _scope.NotificationScope);
                _items = loader.Items = new IncrementalCollection<Chat>(loader);
            }

            return _scope?.LoadAsync() ?? Task.CompletedTask;
        }

        public string Title => _scope?.Title ?? string.Empty;

        private bool Alert => _scope.Alert;

        private bool Preview
        {
            get => _scope.Preview;
            set
            {
                _scope.Preview = value;
                _scope.Save();
            }
        }

        private string SoundTitle => _scope.SoundTitle;

        private IncrementalCollection<Chat> Chats => _items;

        private void Write(Chat chat, ref ChatRow row)
        {
            var peer = LoomPeer.Of(ClientService, chat);
            row.Id = chat.Id;
            row.Name = peer.Name;
            row.Description = GetDescription(ClientService, chat);
            row.Fake = peer.Fake;
            row.Scam = peer.Scam;
            row.Verified = peer.Verified;
            row.Premium = peer.Premium;
            row.EmojiStatus = peer.EmojiStatus;
            row.EmojiStatusColor = peer.EmojiStatusColor;
            row.BotVerification = peer.BotVerification;
        }

        bool ILoomRows.Held(int from, out int first, out int count) => ChatsHeld(from, out first, out count);

        void ILoomRows.Changed(int index) => ChatsRowChanged(index);

        private void ToggleAlert()
        {
            ShowMenuUnder(CreateAlertMenu(), "alert"u8);
        }

        private void Open(long chatId)
        {
            ShowPopup(new ChatNotificationsPopup(), chatId);
        }

        private void Menu(long chatId, double x, double y)
        {
            var chat = ClientService.GetChat(chatId);
            if (chat == null)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Remove, chat, Strings.Delete, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        // Made on every open, since closing disposes it.
        protected override void OnOpened()
        {
            _peers = new LoomPeers(ClientService, Aggregator, _items, this);
            _scope.PropertyChanged += OnScopeChanged;

            Aggregator.Subscribe<UpdateChatNotificationSettings>(this, Handle);

            // One request has every row.
            if (_items.HasMoreItems)
            {
                _ = _items.LoadMoreItemsAsync(0);
            }
        }

        protected override void OnClosing()
        {
            _scope.PropertyChanged -= OnScopeChanged;

            Aggregator.Unsubscribe(this);

            // Not cleared: an update already on its way from TDLib's thread reaches it, and a disposed one ignores it.
            _peers?.Dispose();
        }

        // What an exception changes, as its row says it.
        public static string GetDescription(IClientService clientService, Chat chat)
        {
            if (clientService.Notifications.GetMuteFor(chat) != 0)
            {
                return Strings.NotificationExceptionsAlwaysOff;
            }

            var builder = new StringBuilder(Strings.NotificationExceptionsAlwaysOn);

            if (!chat.NotificationSettings.UseDefaultShowPreview)
            {
                if (builder.Length > 0)
                {
                    builder.Append(", ");
                }

                builder.Append(chat.NotificationSettings.ShowPreview
                    ? Strings.NotificationExceptionsPreviewShow
                    : Strings.NotificationExceptionsPreviewHide);
            }

            if (!chat.NotificationSettings.UseDefaultSound)
            {
                if (builder.Length > 0)
                {
                    builder.Append(", ");
                }

                builder.Append(Strings.NotificationExceptionsSoundCustom);
            }

            return builder.ToString();
        }

        // Null when the scope was muted, which turning it on takes no choice for.
        private MenuFlyout? CreateAlertMenu()
        {
            if (!_scope.Alert)
            {
                _scope.Alert = true;
                _scope.Save();
                return null;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem<int?>(MuteFor, 60 * 60, Strings.MuteFor1h, Icons.ClockAlarmHour);
            flyout.CreateFlyoutItem<int?>(MuteFor, null, Strings.MuteForPopup, Icons.AlertSnooze);
            flyout.CreateFlyoutItem(Mute, Strings.MuteNotifications, Icons.SpeakerOff, destructive: true);
            return flyout;
        }

        private async void ChooseSound()
        {
            var tsc = new TaskCompletionSource<object>();

            var confirm = await ShowPopupAsync(new ChooseSoundPopup(tsc), _scope.SoundId);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var selected = await tsc.Task;
            if (selected is NotificationSound sound)
            {
                _scope.SoundId = sound.Id;
                _scope.Save();
            }
        }

        private void Remove(Chat chat)
        {
            _items.Remove(chat);

            ClientService.Send(new SetChatNotificationSettings(chat.Id, new ChatNotificationSettings
            {
                UseDefaultMuteFor = true,
                UseDefaultSound = true,
                UseDefaultShowPreview = true,
                UseDefaultDisableMentionNotifications = true,
                UseDefaultDisablePinnedMessageNotifications = true,
            }));
        }

        private void Mute()
        {
            _scope.Alert = false;
            _scope.Save();
        }

        private async void MuteFor(int? value)
        {
            if (value is int update)
            {
                _scope.MuteFor = update;
                _scope.Save();

                ShowToast(Strings.NotificationsUnmutedHint, ToastPopupIcon.Unmute);
            }
            else
            {
                var popup = new ChatMutePopup(_scope.MuteFor);

                var confirm = await ShowPopupAsync(popup);
                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }

                if (_scope.MuteFor != popup.Value)
                {
                    _scope.MuteFor = popup.Value;
                    _scope.Save();

                    ShowToast(string.Format(Strings.NotificationsMutedForHint, Locale.FormatMuteFor(popup.Value)), ToastPopupIcon.MuteFor);
                }
            }
        }

        private async void RemoveAll()
        {
            var confirm = await ShowPopupAsync(Strings.NotificationsDeleteAllExceptionAlert, Strings.NotificationsDeleteAllExceptionTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                foreach (var chat in _items.ToList())
                {
                    Remove(chat);
                }
            }
        }

        // One response covers the scope, so there is never a second page.
        private sealed class ExceptionsLoader : IIncrementalCollectionOwner
        {
            private readonly IClientService _clientService;
            private readonly NotificationSettingsScope _scope;

            public ExceptionsLoader(IClientService clientService, NotificationSettingsScope scope)
            {
                _clientService = clientService;
                _scope = scope;
            }

            public IncrementalCollection<Chat> Items { get; set; } = null!;

            public async Task<IncrementalLoadResult> LoadMoreItemsAsync(uint count)
            {
                var totalCount = 0u;

                var response = await _clientService.SendAsync(new GetChatNotificationSettingsExceptions(_scope, false));
                if (response is Telegram.Td.Api.Chats chats)
                {
                    foreach (var chat in _clientService.GetChats(chats.ChatIds))
                    {
                        if (_clientService.TryGetUser(chat.Id, out User user) && user.Type is UserTypeDeleted)
                        {
                            continue;
                        }

                        Items.Add(chat);
                        totalCount++;
                    }
                }

                return new IncrementalLoadResult(totalCount, false);
            }
        }

        // From TDLib's thread.
        private void Handle(UpdateChatNotificationSettings update)
        {
            _peers?.Refresh(update.ChatId);
        }

        private void OnScopeChanged(object? sender, PropertyChangedEventArgs e)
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

    public enum SettingsNotificationsExceptionsScope
    {
        PrivateChats,
        GroupChats,
        ChannelChats
    }
}
