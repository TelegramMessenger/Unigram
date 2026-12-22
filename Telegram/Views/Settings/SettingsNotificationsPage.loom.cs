//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsNotificationsPage : LoomHostedPage
    {
        public SettingsNotificationsPage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.NotificationsAndSounds;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsNotificationsView>();
    }

    [LoomPage("SettingsNotificationsPage.loom")]
    public sealed partial class SettingsNotificationsView : LoomPageBase, IHandle
    {
        private readonly SettingsNotificationsScope[] _scopes;

        private SettingsNotificationsPreview? _preview;
        private StackPanel? _previewHost;
        private double _previewHeight;
        private ulong _previewItem;

        public SettingsNotificationsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _scopes = new SettingsNotificationsScope[]
            {
                new(clientService, new NotificationSettingsScopePrivateChats(), SettingsNotificationsExceptionsScope.PrivateChats, Strings.NotificationsPrivateChats, Icons.Person),
                new(clientService, new NotificationSettingsScopeGroupChats(), SettingsNotificationsExceptionsScope.GroupChats, Strings.NotificationsGroups, Icons.People),
                new(clientService, new NotificationSettingsScopeChannelChats(), SettingsNotificationsExceptionsScope.ChannelChats, Strings.NotificationsChannels, Icons.Megaphone),
            };
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            await Task.WhenAll(_scopes.Select(x => x.LoadAsync()));
            RaisePropertyChanged(nameof(IsPinnedEnabled));
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateScopeNotificationSettings>(this, Handle);
        }

        // An observable collection would be a long list, read a row at a time while scrolling.
        private IReadOnlyList<SettingsNotificationsScope> Scopes => _scopes;

        private void OpenExceptions(int index)
        {
            NavigationService.Navigate(typeof(SettingsNotificationsExceptionsPage), _scopes[index].ExceptionsScope);
        }

        public bool InAppFlash
        {
            get => Settings.Notifications.InAppFlash;
            set
            {
                Settings.Notifications.InAppFlash = value;
                RaisePropertyChanged();
            }
        }

        public bool InAppSounds
        {
            get => Settings.Notifications.InAppSounds;
            set
            {
                Settings.Notifications.InAppSounds = value;
                RaisePropertyChanged();
            }
        }

        public bool InAppPreview
        {
            get => Settings.Notifications.InAppPreview;
            set
            {
                Settings.Notifications.InAppPreview = value;
                RaisePropertyChanged();
            }
        }

        public bool ShowName
        {
            get => Settings.Notifications.ShowName;
            set
            {
                if (Settings.Notifications.ShowName != value)
                {
                    Settings.Notifications.ShowName = value;
                    RaisePropertyChanged();

                    if (value is false)
                    {
                        ShowText = false;
                        ShowReply = false;
                    }
                }
            }
        }

        public bool ShowText
        {
            get => Settings.Notifications.ShowText;
            set
            {
                if (Settings.Notifications.ShowText != value)
                {
                    Settings.Notifications.ShowText = value;
                    RaisePropertyChanged();

                    if (value)
                    {
                        ShowName = true;
                    }
                    else
                    {
                        ShowReply = false;
                    }
                }
            }
        }

        public bool ShowReply
        {
            get => Settings.Notifications.ShowReply;
            set
            {
                if (Settings.Notifications.ShowReply != value)
                {
                    Settings.Notifications.ShowReply = value;
                    RaisePropertyChanged();

                    if (value)
                    {
                        ShowName = true;
                        ShowText = true;
                    }
                }
            }
        }

        public bool IsContactEnabled
        {
            get => !ClientService.Options.DisableContactRegisteredNotifications;
            set
            {
                ClientService.Options.DisableContactRegisteredNotifications = !value;
                RaisePropertyChanged();
            }
        }

        public bool IsPinnedEnabled
        {
            get => _scopes.All(x => !x.DisablePinnedMessage);
            set => SetPinnedEnabled(value);
        }

        private async void SetPinnedEnabled(bool value)
        {
            foreach (var scope in _scopes)
            {
                await scope.ToggleDisablePinnedMessage(!value);
            }

            RaisePropertyChanged(nameof(IsPinnedEnabled));
        }

        public bool IsAllAccountsAvailable => LifetimeService.Current.Count > 1;

        public bool IsAllAccountsNotifications
        {
            get => AppSettings.IsAllAccountsNotifications;
            set
            {
                AppSettings.IsAllAccountsNotifications = value;
                RaisePropertyChanged();
            }
        }

        public bool IncludeMutedChats
        {
            get => Settings.Notifications.IncludeMutedChats;
            set
            {
                Settings.Notifications.IncludeMutedChats = value;
                RaisePropertyChanged();
                PublishUnreadCounts();
            }
        }

        public bool IncludeMutedChatsInFolderCounters
        {
            get => Settings.Notifications.IncludeMutedChatsInFolderCounters;
            set
            {
                Settings.Notifications.IncludeMutedChatsInFolderCounters = value;
                RaisePropertyChanged();
                PublishUnreadCounts();
            }
        }

        public bool CountUnreadMessages
        {
            get => Settings.Notifications.CountUnreadMessages;
            set
            {
                Settings.Notifications.CountUnreadMessages = value;
                RaisePropertyChanged();
                PublishUnreadCounts();
            }
        }

        private void PublishUnreadCounts()
        {
            foreach (var unreadCount in ClientService.UnreadCounts)
            {
                Aggregator.Publish(unreadCount.UnreadChatCount);
                Aggregator.Publish(unreadCount.UnreadMessageCount);
            }
        }

        // From TDLib's thread.
        public void Handle(UpdateScopeNotificationSettings update)
        {
            BeginOnUIThread(() =>
            {
                foreach (var scope in _scopes)
                {
                    scope.Update(update);
                }
            });
        }

        private async void Reset()
        {
            var confirm = await ShowPopupAsync(Strings.ResetNotificationsAlert, Strings.AppName, Strings.OK, Strings.Cancel);
            if (confirm == ModalPopupResult.Primary)
            {
                foreach (var scope in _scopes)
                {
                    scope.Reset();
                }

                InAppFlash = true;
                InAppSounds = true;
                InAppPreview = true;

                ClientService.Send(new ResetAllNotificationSettings());
            }
        }

        protected override unsafe nint MakeContent(LoomItem* item)
        {
            if (!item->Content->Name.Is("preview"u8))
            {
                return 0;
            }

            EnsurePreview();
            _previewItem = item->Id;

            return ToNative(_previewHost!);
        }

        protected override void DropContent(ulong item)
        {
            if (item == _previewItem)
            {
                _previewItem = 0;
            }
        }

        // Asked for the page's check boxes too, which have a size of their own unless one is given here.
        protected override unsafe bool MeasureContent(LoomMeasure* what, out LoomPoint size)
        {
            if (what->Kind != LoomItemKind.Content)
            {
                size = default;
                return false;
            }

            EnsurePreview();
            _preview!.Measure(new Size((float)what->MaxWidth, float.PositiveInfinity));
            _previewHeight = _preview.DesiredSize.Height;

            size = new LoomPoint { X = _preview.DesiredSize.Width, Y = _previewHeight };
            return true;
        }

        // The page gives what it places a fixed size, so the preview is in a panel that lets it have
        // the height it wants: that is how it is seen to grow.
        private void EnsurePreview()
        {
            if (_preview != null)
            {
                return;
            }

            _preview = new SettingsNotificationsPreview();
            _preview.Update(this);
            _preview.SizeChanged += OnPreviewSizeChanged;

            _previewHost = new StackPanel();
            _previewHost.Children.Add(_preview);
        }

        private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_previewItem != 0 && e.NewSize.Height != _previewHeight)
            {
                SizeChanged(_previewItem);
            }
        }

        protected override void OnOpened()
        {
            foreach (var scope in _scopes)
            {
                scope.PropertyChanged += OnScopeChanged;
            }
        }

        protected override void OnClosing()
        {
            if (_preview != null)
            {
                _preview.SizeChanged -= OnPreviewSizeChanged;
            }

            foreach (var scope in _scopes)
            {
                scope.PropertyChanged -= OnScopeChanged;
            }
        }

        // The page hears the view model and not its items, and the counts arrive after it has opened.
        private void OnScopeChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingsNotificationsScope.ExceptionsCount))
            {
                Update(nameof(Scopes));
            }
        }
    }
    // A scope's row: the page reads it, and the exceptions page edits its own copy.
    public sealed partial class SettingsNotificationsScope : BindableBase
    {
        private readonly IClientService _clientService;
        private readonly NotificationSettingsScope _scope;

        public SettingsNotificationsScope(IClientService clientService, NotificationSettingsScope scope, SettingsNotificationsExceptionsScope exceptionsScope, string title, string glyph)
        {
            _clientService = clientService;
            _scope = scope;
            ExceptionsScope = exceptionsScope;
            Title = title;
            Glyph = glyph;
        }

        public NotificationSettingsScope NotificationScope => _scope;

        public SettingsNotificationsExceptionsScope ExceptionsScope { get; }

        public string Title { get; }

        public string Glyph { get; }

        private int _muteFor;
        public int MuteFor
        {
            get => _muteFor;
            set
            {
                if (Set(ref _muteFor, value))
                {
                    RaisePropertyChanged(nameof(Alert));
                }
            }
        }

        public bool Alert
        {
            get => _muteFor == 0;
            set
            {
                if (Set(ref _muteFor, value ? 0 : int.MaxValue))
                {
                    RaisePropertyChanged(nameof(MuteFor));
                }
            }
        }

        private bool _preview;
        public bool Preview
        {
            get => _preview;
            set => Set(ref _preview, value);
        }

        private long _soundId;
        public long SoundId
        {
            get => _soundId;
            set => Set(ref _soundId, value);
        }

        private string _soundTitle = string.Empty;
        public string SoundTitle
        {
            get => _soundTitle;
            set => Set(ref _soundTitle, value);
        }

        private string _exceptionsCount = string.Empty;
        public string ExceptionsCount
        {
            get => _exceptionsCount;
            set => Set(ref _exceptionsCount, value);
        }

        private bool _disableMention;
        private bool _disablePinnedMessage;

        public bool DisablePinnedMessage => _disablePinnedMessage;

        public void Reset()
        {
            Alert = true;
            Preview = true;
            SoundId = 0;
        }

        // On the UI thread.
        public void Update(UpdateScopeNotificationSettings update)
        {
            if (update.Scope.GetType() == _scope.GetType())
            {
                MuteFor = update.NotificationSettings.MuteFor;
                Preview = update.NotificationSettings.ShowPreview;
                SoundId = update.NotificationSettings.SoundId;

                _disablePinnedMessage = false;
                _disableMention = false;
            }
        }

        public async Task LoadAsync()
        {
            var response = await _clientService.SendAsync(new GetScopeNotificationSettings(_scope));
            if (response is ScopeNotificationSettings settings)
            {
                MuteFor = settings.MuteFor;
                Preview = settings.ShowPreview;
                SoundId = settings.SoundId;

                _disablePinnedMessage = settings.DisablePinnedMessageNotifications;
                _disableMention = settings.DisableMentionNotifications;

                ReloadSound();
            }

            ExceptionsCount = Alert ? Strings.NotificationsOn : Strings.NotificationsOff;

            var exceptions = await _clientService.SendAsync(new GetChatNotificationSettingsExceptions(_scope, false));
            if (exceptions is Telegram.Td.Api.Chats chats && chats.ChatIds.Count > 0)
            {
                var count = 0;

                foreach (var chat in _clientService.GetChats(chats.ChatIds))
                {
                    if (_clientService.TryGetUser(chat.Id, out User user))
                    {
                        if (user.Type is not UserTypeDeleted)
                        {
                            count++;
                        }
                    }
                    else
                    {
                        count++;
                    }
                }

                ExceptionsCount = string.Format("{0}, {1}", Alert ? Strings.NotificationsOn : Strings.NotificationsOff, Locale.Declension(Strings.R.Exception, count));
            }
        }

        public async void Save()
        {
            var response = await _clientService.SendAsync(new GetScopeNotificationSettings(_scope));
            if (response is ScopeNotificationSettings settings)
            {
                await _clientService.SendAsync(new SetScopeNotificationSettings(_scope, new ScopeNotificationSettings(_muteFor, _soundId, _preview, settings.UseDefaultMuteStories, settings.MuteStories, settings.StorySoundId, settings.ShowStoryPoster, _disablePinnedMessage, _disableMention)));

                ReloadSound();
            }
        }

        public async Task ToggleDisablePinnedMessage(bool disable)
        {
            var response = await _clientService.SendAsync(new GetScopeNotificationSettings(_scope));
            if (response is ScopeNotificationSettings settings)
            {
                await _clientService.SendAsync(new SetScopeNotificationSettings(_scope, new ScopeNotificationSettings(settings.MuteFor, settings.SoundId, settings.ShowPreview, settings.UseDefaultMuteStories, settings.MuteStories, settings.StorySoundId, settings.ShowStoryPoster, disable, settings.DisableMentionNotifications)));
            }
        }

        private async void ReloadSound()
        {
            if (_soundId != 0)
            {
                var response = await _clientService.SendAsync(new GetSavedNotificationSound(_soundId));
                SoundTitle = response is NotificationSound sound
                    ? sound.Title
                    : Strings.SoundDefault;
            }
            else
            {
                SoundTitle = Strings.NoSound;
            }
        }
    }
}
