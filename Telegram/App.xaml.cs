//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Common.Widgets;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Updates;
using Telegram.ViewModels;
using Telegram.ViewModels.Authorization;
using Telegram.ViewModels.Business;
using Telegram.ViewModels.Chats;
using Telegram.ViewModels.Communities;
using Telegram.ViewModels.Create;
using Telegram.ViewModels.Delegates;
using Telegram.ViewModels.Folders;
using Telegram.ViewModels.News;
using Telegram.ViewModels.Payments;
using Telegram.ViewModels.Premium;
using Telegram.ViewModels.Settings;
using Telegram.ViewModels.Stars;
using Telegram.ViewModels.Supergroups;
using Telegram.ViewModels.Users;
using Telegram.Views;
using Telegram.Views.Authorization;
using Telegram.Views.Business;
using Telegram.Views.Chats;
using Telegram.Views.Communities;
using Telegram.Views.Create;
using Telegram.Views.Folders;
using Telegram.Views.Folders.Popups;
using Telegram.Views.Grams;
using Telegram.Views.Host;
using Telegram.Views.News;
using Telegram.Views.News.Popups;
using Telegram.Views.Payments;
using Telegram.Views.Popups;
using Telegram.Views.Premium.Popups;
using Telegram.Views.Settings;
using Telegram.Views.Settings.Popups;
using Telegram.Views.Settings.Privacy;
using Telegram.Views.Stars;
using Telegram.Views.Stars.Popups;
using Telegram.Views.Stories.Popups;
using Telegram.Views.Supergroups;
using Telegram.Views.Supergroups.Popups;
using Telegram.Views.Users;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.AppService;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.UI.Notifications;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram
{
    sealed partial class App : BootStrapper
    {
        private static ExtendedExecutionSession _extendedSession;

        /// <summary>
        /// Initializes a new instance of the <see cref="App"/> class.
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            AppSettings.Initialize();
#if !NET9_0_OR_GREATER
            Native.GarbageCollectionMonitor.Initialize(GC.Collect, AppSettings.Diagnostics.DisableXamlGcCollect, AppSettings.Diagnostics.DisableMemoryPressure);
#endif
            WatchDog.Initialize();

#if WINUI3
            if (Program.EndedInstance != null)
            {
                // Logged rather than put in the message, which reports are grouped by. The old
                // lines as debug, which Store builds keep out of the file they came from.
                Logger.Debug("The log of the ended instance:\n" + Program.EndedInstanceLog);
                Logger.Warning(Program.EndedInstance);

                WatchDog.TrackError("The running instance took no launches and was ended");
            }
#endif

            LifetimeService.Initialize();

            SetApplicationTheme(NightModeService.Current.GetCalculatedApplicationTheme());
            InitializeComponent();

#if WINUI3
            // Records only during the passes before XAML gives up on a layout cycle, so it costs
            // nothing otherwise: each element's measure and arrange, to OutputDebugString, ETW and
            // the stowed exceptions the crash report carries.
            DebugSettings.LayoutCycleTracingLevel = AppSettings.Diagnostics.LayoutCycleTracing ? LayoutCycleTracingLevel.High : LayoutCycleTracingLevel.None;
#endif
        }

        protected override void OnWindowActivated(WindowContext window, bool active)
        {
            NightModeService.Current.UpdateTimer();

#if UNPACKAGED
            TaskbarButton.OnWindowActivated(window, active);
#endif

            var navigation = window.GetNavigationService();
            if (navigation != null)
            {
                var aggregator = navigation.Session.Resolve<IEventAggregator>();
                aggregator?.Publish(new UpdateWindowActivated(active));

                var clientService = navigation.Session.Resolve<IClientService>();
                clientService?.Options.Online = active;
            }
        }

        // Microsoft.UI.Xaml.Application has no OnBackgroundActivated: a packaged desktop app is
        // handed a background activation through AppInstance like every other kind, and it cannot
        // host the in-process app service this reads either - which is why Package.Win32.xslt,
        // shared with the WinUI flavour, deletes the windows.appService extension outright. The
        // toast half still has to be re-hung somewhere.
#if !WINUI3
        protected override async void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        {
            base.OnBackgroundActivated(args);

            if (args.TaskInstance.TriggerDetails is AppServiceTriggerDetails appService && string.Equals(appService.CallerPackageFamilyName, AppIdentity.FamilyName))
            {
                BridgeApplicationContext.Connect(appService.AppServiceConnection, args.TaskInstance);
            }
            else
            {
                var deferral = args.TaskInstance.GetDeferral();

                if (args.TaskInstance.TriggerDetails is ToastNotificationActionTriggerDetail triggerDetail)
                {
                    var data = Toast.GetData(triggerDetail);
                    if (data == null)
                    {
                        deferral.Complete();
                        return;
                    }

                    await Toast.ProcessAsync(data);
                }

                deferral.Complete();
            }
        }
#endif

        public override void OnInitialize(IActivatedEventArgs args)
        {
            //Locator.Configure();
            //UnigramContainer.Current.ResolveType<IGenerationService>();

            if (LifetimeService.Current.Passcode.IsEnabled)
            {
                LifetimeService.Current.Passcode.Lock(true);
                InactivityHelper.Initialize(LifetimeService.Current.Passcode.AutolockTimeout);
            }
        }

        public override async void OnStart(WindowContext window, StartKind startKind, IActivatedEventArgs args)
        {
#if DEBUG
            DebugSettings.EnableFrameRateCounter = false;
#endif

            if (startKind == StartKind.Activate)
            {
                var sessionId = Toast.GetSession(args);
                if (sessionId != null)
                {
                    if (LifetimeService.Current.ActiveItem.Id != sessionId && LifetimeService.Current.TryResolve(sessionId.Value, out ISession session))
                    {
                        LifetimeService.Current.ActiveItem = session;

                        if (window.Content is RootWindow root)
                        {
                            root.Switch(LifetimeService.Current.ActiveItem);
                        }
                    }
                }
            }

            var activeSession = LifetimeService.Current.ActiveItem;
            var navigation = window.RootNavigationService;

            var update = activeSession.Resolve<ICloudUpdateService>();
            var service = activeSession.Resolve<IClientService>();

            var commandLine = GetCommandLine(args);
            var state = await service.GetAuthorizationStateAsync();

            if (args is not ShareTargetActivatedEventArgs share)
            {
                window.Activate(args, commandLine, navigation, state);

                _ = Task.Run(() => OnStartSync(startKind, update));

                if (startKind != StartKind.Launch && window.IsInMainView)
                {
                    await window.TryShowAsStandaloneAsync();
                    //window.TryResizeView(window.Bounds.ToSize());
                }
            }
            else if (window.Content is ShareWindow sharePage)
            {
                sharePage.Activate(share, navigation, state);
            }
        }

        // The operation is a proxy into the process that launched the app, which is only held
        // alive until the activation handler returns: it can't be read past an await.
        private static string GetCommandLine(IActivatedEventArgs args)
        {
            if (args is CommandLineActivatedEventArgs commandLine)
            {
                try
                {
                    return commandLine.Operation.Arguments;
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                }
            }

            return null;
        }

#if WINUI3
        protected override void OnStartInBackground()
        {
            var update = LifetimeService.Current.ActiveItem.Resolve<ICloudUpdateService>();
            _ = Task.Run(() => OnStartSync(StartKind.Activate, update));
        }
#endif

        public override UIElement CreateRootElement(IActivatedEventArgs args, WindowContext window)
        {
            var sessionId = Toast.GetSession(args);
            if (sessionId != null)
            {
                if (LifetimeService.Current.ActiveItem.Id != sessionId && LifetimeService.Current.TryResolve(sessionId.Value, out ISession session))
                {
                    LifetimeService.Current.ActiveItem = session;
                }
            }

            var activeSession = LifetimeService.Current.ActiveItem;
            var navigationService = NavigationServiceFactory(activeSession, window, BackButton.Ignore, $"{activeSession.Id}", true) as NavigationService;

            if (args is ShareTargetActivatedEventArgs)
            {
                return new ShareWindow(window, activeSession, navigationService)
                {
                    FlowDirection = LocaleService.Current.FlowDirection
                };
            }

            return new RootWindow(window, navigationService)
            {
                FlowDirection = LocaleService.Current.FlowDirection
            };
        }

        public override UIElement CreateRootElement(INavigationService navigationService)
        {
            return new StandaloneWindow(navigationService)
            {
                FlowDirection = LocaleService.Current.FlowDirection
            };
        }

        protected override INavigationService CreateNavigationService(ISession session, WindowContext window, NavigationFrame frame, string id, bool root)
        {
            if (root)
            {
                return new TLRootNavigationService(session, window, frame, id);
            }

            return new TLNavigationService(session, window, frame, id);
        }

        private async void OnStartSync(StartKind startKind, ICloudUpdateService updateService = null)
        {
            await RequestExtendedExecutionSessionAsync();
            await Toast.RegisterBackgroundTasks();

            // The tile is the package's own, so there is nothing to clear where there is no package.
            if (ApiInfo.HasPackageIdentity)
            {
                try
                {
                    TileUpdateManager.CreateTileUpdaterForApplication("App").Clear();
                }
                catch { }
            }

            if (Toast.ApplicationId is string applicationId)
            {
                try
                {
                    ToastNotificationManager.History.Clear(applicationId);
                }
                catch { }
            }

            if (Constants.RELEASE && startKind == StartKind.Launch)
            {
                if (await CloudUpdateService.LaunchAsync(true))
                {
                    return;
                }
            }

            if (AppSettings.IsTrayVisible)
            {
                await SystemTray.ShowAsync();
            }
            else if (Constants.RELEASE && startKind == StartKind.Launch)
            {
                await BridgeApplicationContext.AddLoopbackExemptionAsync();
            }

#if !WINUI3
            // Nothing prelaunches a desktop process, and CoreApplication throws in one.
            Windows.ApplicationModel.Core.CoreApplication.EnablePrelaunch(true);
#endif

#if UNPACKAGED
            // Here rather than in LaunchAsync above: an unpackaged start is always an activation.
            UnpackagedUpdates.RemoveLeftovers();
#endif

            if (updateService != null)
            {
                await updateService.UpdateAsync(false);
            }
        }

        private async Task RequestExtendedExecutionSessionAsync()
        {
            // The session keeps a suspended app running, and only the app model suspends one: an
            // unpackaged host is an ordinary process that nothing is going to stop.
            if (_extendedSession == null && ApiInfo.IsDesktop && ApiInfo.HasPackageIdentity)
            {
                var session = new ExtendedExecutionSession();
                session.Reason = ExtendedExecutionReason.Unspecified;
                session.Revoked += ExtendedExecutionSession_Revoked;

                var result = await session.RequestExtensionAsync();
                if (result == ExtendedExecutionResult.Allowed)
                {
                    _extendedSession = session;

                    Logger.Info("ExtendedExecutionResult.Allowed");
                }
                else
                {
                    session.Revoked -= ExtendedExecutionSession_Revoked;
                    session.Dispose();

                    Logger.Warning("ExtendedExecutionResult.Denied");
                }
            }
        }

        private void ExtendedExecutionSession_Revoked(object sender, ExtendedExecutionRevokedEventArgs args)
        {
            Logger.Warning(args.Reason);
            _extendedSession?.Dispose();
            _extendedSession = null;
        }

        public override void OnResuming(object s, object e, AppExecutionState previousExecutionState)
        {
            Logger.Info("OnResuming");

            // #1225: Will this work? No one knows.
            LifetimeService.Current.Network.Reconnect();

            //foreach (var client in TLContainer.Current.ResolveAll<IClientService>())
            //{
            //    client.TryInitialize();
            //}

            // #2034: Will this work? No one knows.
            NightModeService.Current.Update(null);

            // Off the UI thread: RequestAccessAsync is brokered through RuntimeBroker, which can stall
            // right after a resume long enough for calls queued to the UI ASTA to time out.
            _ = Task.Run(() => OnStartSync(StartKind.Activate));
        }

        public override Task OnSuspendingAsync(object s, SuspendingEventArgs e)
        {
            Logger.Info("OnSuspendingAsync");

            LifetimeService.Current.Passcode.CloseTime = DateTime.UtcNow;
            WidgetStore.FlushAll();

            //return Task.WhenAll(LifetimeService.Current.ResolveAll<IVoipService>().Select(x => x.DiscardAsync()));
            //await Task.WhenAll(LifetimeService.Current.ResolveAll<IClientService>().Select(x => x.CloseAsync()));
            return Task.CompletedTask;
        }

        public override NavigationPage CreatePage(Type type)
        {
            if (type == typeof(SettingsAdvancedPage))
            {
                return new SettingsAdvancedPage();
            }
            else if (type == typeof(SettingsBlockedChatsPage))
            {
                return new SettingsBlockedChatsPage();
            }
            else if (type == typeof(SettingsNotificationsPage))
            {
                return new SettingsNotificationsPage();
            }
            else if (type == typeof(SettingsLanguagePage))
            {
                return new SettingsLanguagePage();
            }
            else if (type == typeof(SettingsDataAndStoragePage))
            {
                return new SettingsDataAndStoragePage();
            }
            else if (type == typeof(SettingsNetworkPage))
            {
                return new SettingsNetworkPage();
            }
            else if (type == typeof(SettingsStoragePage))
            {
                return new SettingsStoragePage();
            }
            else if (type == typeof(SettingsPowerSavingPage))
            {
                return new SettingsPowerSavingPage();
            }
            else if (type == typeof(SettingsAutoDeletePage))
            {
                return new SettingsAutoDeletePage();
            }
            else if (type == typeof(SettingsSessionsPage))
            {
                return new SettingsSessionsPage();
            }
            else if (type == typeof(SettingsWebSessionsPage))
            {
                return new SettingsWebSessionsPage();
            }
            else if (type == typeof(SettingsProxyPage))
            {
                return new SettingsProxyPage();
            }
            else if (type == typeof(SettingsBackgroundsPage))
            {
                return new SettingsBackgroundsPage();
            }
            else if (type == typeof(DiagnosticsPage))
            {
                return new DiagnosticsPage();
            }
            else if (type == typeof(SupergroupDirectMessagesPage))
            {
                return new SupergroupDirectMessagesPage();
            }
            else if (type == typeof(SupergroupEditLinkedChatPage))
            {
                return new SupergroupEditLinkedChatPage();
            }
            else if (type == typeof(CommunityEditPage))
            {
                return new CommunityEditPage();
            }
            else if (type == typeof(SupergroupTopicsPage))
            {
                return new SupergroupTopicsPage();
            }
            else if (type == typeof(SupergroupAdministratorsPage))
            {
                return new SupergroupAdministratorsPage();
            }
            else if (type == typeof(SupergroupBannedPage))
            {
                return new SupergroupBannedPage();
            }
            else if (type == typeof(SupergroupMembersPage))
            {
                return new SupergroupMembersPage();
            }
            else if (type == typeof(CommunityAdministratorsPage))
            {
                return new CommunityAdministratorsPage();
            }
            else if (type == typeof(CommunityBannedPage))
            {
                return new CommunityBannedPage();
            }
            else if (type == typeof(ChatInviteLinksPage))
            {
                return new ChatInviteLinksPage();
            }
            else if (type == typeof(BusinessHoursPage))
            {
                return new BusinessHoursPage();
            }
            else if (type == typeof(BusinessBotsPage))
            {
                return new BusinessBotsPage();
            }
            else if (type == typeof(SettingsStickersPage))
            {
                return new SettingsStickersPage();
            }
            else if (type == typeof(SettingsProfilePage))
            {
                return new SettingsProfilePage();
            }
            else if (type == typeof(BusinessChatLinksPage))
            {
                return new BusinessChatLinksPage();
            }
            else if (type == typeof(SupergroupPermissionsPage))
            {
                return new SupergroupPermissionsPage();
            }
            else if (type == typeof(SupergroupEditTypePage))
            {
                return new SupergroupEditTypePage();
            }
            else if (type == typeof(SettingsShortcutsPage))
            {
                return new SettingsShortcutsPage();
            }
            else if (type == typeof(SettingsNightModePage))
            {
                return new SettingsNightModePage();
            }
            else if (type == typeof(ChatBoostsPage))
            {
                return new ChatBoostsPage();
            }
            else if (type == typeof(FoldersPage))
            {
                return new FoldersPage();
            }
            else if (type == typeof(BusinessAwayPage))
            {
                return new BusinessAwayPage();
            }
            else if (type == typeof(BusinessGreetPage))
            {
                return new BusinessGreetPage();
            }
            else if (type == typeof(BusinessRepliesPage))
            {
                return new BusinessRepliesPage();
            }
            else if (type == typeof(BusinessLocationPage))
            {
                return new BusinessLocationPage();
            }
            else if (type == typeof(BusinessIntroPage))
            {
                return new BusinessIntroPage();
            }
            else if (type == typeof(ChatAffiliatePage))
            {
                return new ChatAffiliatePage();
            }
            else if (type == typeof(UserAffiliatePage))
            {
                return new UserAffiliatePage();
            }
            else if (type == typeof(SettingsThemesPage))
            {
                return new SettingsThemesPage();
            }
            else if (type == typeof(SupergroupEditPage))
            {
                return new SupergroupEditPage();
            }
            else if (type == typeof(ChatStoriesPage))
            {
                return new ChatStoriesPage();
            }
            else if (type == typeof(GramsPage))
            {
                return new GramsPage();
            }
            else if (type == typeof(SupergroupProfileColorPage))
            {
                return new SupergroupProfileColorPage();
            }
            else if (type == typeof(SettingsAppearancePage))
            {
                return new SettingsAppearancePage();
            }
            else if (type == typeof(SettingsProfileColorPage))
            {
                return new SettingsProfileColorPage();
            }
            else if (type == typeof(BusinessPage))
            {
                return new BusinessPage();
            }
            else if (type == typeof(SettingsNotificationsExceptionsPage))
            {
                return new SettingsNotificationsExceptionsPage();
            }
            else if (type == typeof(SettingsPrivacyAndSecurityPage))
            {
                return new SettingsPrivacyAndSecurityPage();
            }
            else if (type == typeof(SettingsPasswordPage))
            {
                return new SettingsPasswordPage();
            }
            else if (type == typeof(SettingsPasscodePage))
            {
                return new SettingsPasscodePage();
            }
            else if (type == typeof(SettingsPasskeysPage))
            {
                return new SettingsPasskeysPage();
            }
            else if (type == typeof(SettingsPrivacyAllowCallsPage))
            {
                return new SettingsPrivacyAllowCallsPage();
            }
            else if (type == typeof(SettingsPrivacyAllowChatInvitesPage))
            {
                return new SettingsPrivacyAllowChatInvitesPage();
            }
            else if (type == typeof(SettingsPrivacyAllowP2PCallsPage))
            {
                return new SettingsPrivacyAllowP2PCallsPage();
            }
            else if (type == typeof(SettingsPrivacyShowBioPage))
            {
                return new SettingsPrivacyShowBioPage();
            }
            else if (type == typeof(SettingsPrivacyShowProfileAudioPage))
            {
                return new SettingsPrivacyShowProfileAudioPage();
            }
            else if (type == typeof(SettingsPrivacyShowStatusPage))
            {
                return new SettingsPrivacyShowStatusPage();
            }
            else if (type == typeof(SettingsPrivacyAutosaveGiftsPage))
            {
                return new SettingsPrivacyAutosaveGiftsPage();
            }
            else if (type == typeof(SettingsPrivacyShowBirthdatePage))
            {
                return new SettingsPrivacyShowBirthdatePage();
            }
            else if (type == typeof(SettingsPrivacyAllowPrivateVoiceAndVideoNoteMessagesPage))
            {
                return new SettingsPrivacyAllowPrivateVoiceAndVideoNoteMessagesPage();
            }
            else if (type == typeof(SettingsPrivacyPhonePage))
            {
                return new SettingsPrivacyPhonePage();
            }
            else if (type == typeof(SettingsPrivacyShowPhotoPage))
            {
                return new SettingsPrivacyShowPhotoPage();
            }
            else if (type == typeof(SettingsPrivacyNewChatPage))
            {
                return new SettingsPrivacyNewChatPage();
            }
            else if (type == typeof(SettingsPrivacyShowForwardedPage))
            {
                return new SettingsPrivacyShowForwardedPage();
            }

            return null;
        }

        public override ViewModelBase ViewModelForPage(UIElement page, ISession session)
        {
            var sessionId = session.Id;
            return page switch
            {
                LogOutPopup => session.Resolve<LogOutViewModel>(),
                ProfilePage profile => session.Resolve<ProfileViewModel, IProfileDelegate>(profile),
                InstantPage => session.Resolve<InstantViewModel>(),
                //
                SettingsPage settings => session.Resolve<SettingsViewModel, ISettingsDelegate>(settings),
                NewContactPopup => session.Resolve<NewContactViewModel>(),
                NewChannelPopup => session.Resolve<NewChannelViewModel>(),
                NewGroupPopup => session.Resolve<NewGroupViewModel>(),
                NewBotPopup => session.Resolve<NewBotViewModel>(),
                UserEditPage userEdit => session.Resolve<UserEditViewModel, IUserDelegate>(userEdit),
                //
                SupergroupChooseMemberPopup => session.Resolve<SupergroupChooseMemberViewModel>(),
                SupergroupEditAdministratorPopup supergroupEditAdministrator => session.Resolve<SupergroupEditAdministratorViewModel, IMemberPopupDelegate>(supergroupEditAdministrator),
                SupergroupEditRestrictedPopup supergroupEditRestricted => session.Resolve<SupergroupEditRestrictedViewModel, IMemberPopupDelegate>(supergroupEditRestricted),
                SupergroupEditStickerSetPopup => session.Resolve<SupergroupEditStickerSetViewModel>(),
                SupergroupReactionsPopup => session.Resolve<SupergroupReactionsViewModel>(),
                //
                AuthorizationRecoveryPage => session.Resolve<AuthorizationRecoveryViewModel>(),
                AuthorizationRegistrationPage => session.Resolve<AuthorizationRegistrationViewModel>(),
                AuthorizationPasswordPage => session.Resolve<AuthorizationPasswordViewModel>(),
                AuthorizationCodePage => session.Resolve<AuthorizationCodeViewModel>(),
                AuthorizationEmailAddressPage => session.Resolve<AuthorizationEmailAddressViewModel>(),
                AuthorizationEmailCodePage => session.Resolve<AuthorizationEmailCodeViewModel>(),
                AuthorizationPage signIn => session.Resolve<AuthorizationViewModel, ISignInDelegate>(signIn),
                //
                FolderPage => session.Resolve<FolderViewModel>(),
                ShareFolderPopup => session.Resolve<ShareFolderViewModel>(),
                AddFolderPopup => session.Resolve<AddFolderViewModel>(),
                RemoveFolderPopup => session.Resolve<RemoveFolderViewModel>(),
                //
                //
                SettingsThemePage => session.Resolve<SettingsThemeViewModel>(),
                //
                SettingsProxyPopup => session.Resolve<SettingsProxyViewModel>(),


                RevenuePage => session.Resolve<RevenueViewModel>(),
                NewsPage => session.Resolve<NewsViewModel>(),
                NewsSettingsPopup => session.Resolve<NewsSettingsViewModel>(),
                NewsHiddenChannelsPopup => session.Resolve<NewsHiddenChannelsViewModel>(),

                PaymentFormPage => session.Resolve<PaymentFormViewModel>(),
                MessageStatisticsPage => session.Resolve<MessageStatisticsViewModel>(),
                ChatStatisticsPage => session.Resolve<ChatStatisticsViewModel>(),
                ChatRevenuePage => session.Resolve<ChatRevenueViewModel>(),
                ChatStarsPage => session.Resolve<ChatStarsViewModel>(),

                // Popups
                ContactsPopup => session.Resolve<ContactsViewModel>(),
                CallsPopup => session.Resolve<CallsViewModel>(),
                DownloadsPopup => session.Resolve<DownloadsViewModel>(),
                SettingsUsernamePopup => session.Resolve<SettingsUsernameViewModel>(),
                ChooseChatsPopup => session.Resolve<ChooseChatsViewModel>(),
                ChooseSoundPopup => session.Resolve<ChooseSoundViewModel>(),
                ChatNotificationsPopup => session.Resolve<ChatNotificationsViewModel>(),
                CommunityPopup => session.Resolve<CommunityViewModel>(),
                CommunityRequestsPopup => session.Resolve<CommunityRequestsViewModel>(),
                CreateChatPhotoPopup => session.Resolve<CreateChatPhotoViewModel>(),
                PromoPopup => session.Resolve<PromoViewModel>(),
                StarsPage => session.Resolve<StarsViewModel>(),
                GiftMarketPage giftMarketPage => session.Resolve<GiftMarketViewModel, IGiftMarketDelegate>(giftMarketPage),
                ResoldGiftsPopup resoldGiftsPopup => session.Resolve<GiftMarketViewModel, IGiftMarketDelegate>(resoldGiftsPopup),
                BuyPopup => session.Resolve<BuyViewModel>(),
                PayPopup => session.Resolve<PayViewModel>(),
                StoryInteractionsPopup => session.Resolve<StoryInteractionsViewModel>(),
                BackgroundsPopup => session.Resolve<SettingsBackgroundsViewModel>(),
                BackgroundPopup backgroundPopup => session.Resolve<BackgroundViewModel, IBackgroundDelegate>(backgroundPopup),
                _ => null
            };
        }
    }
}
