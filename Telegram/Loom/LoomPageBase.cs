//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Streams;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views
{
    // What a host asks of the page it shows, without knowing its type.
    internal interface ILoomHosted
    {
        LoomHostedPage Host { set; }

        void OnAction();
    }

    // A Loom page that is its own view model, with ViewModelBase's members copied, since the class
    // already derives from LoomView. The host sets it as its DataContext, so navigation drives it
    // through INavigable. T is the class itself: the generator finds the states on it, so
    // LoomView's view model is null.
    public abstract class LoomPageBase<T> : LoomViewBase<T>, INavigable, INotifyPropertyChanged, ILoomHosted where T : LoomPageBase<T>
    {
        private readonly IClientService _clientService;
        private readonly ISettingsService _settingsService;
        private readonly IEventAggregator _aggregator;

        protected LoomPageBase(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(null)
        {
            _clientService = clientService;
            _settingsService = settingsService;
            _aggregator = aggregator;
        }

        public LoomHostedPage Host { get; private set; }

        LoomHostedPage ILoomHosted.Host
        {
            set => Host = value;
        }

        // The header's action, which the host makes with UseAction.
        protected virtual void OnAction()
        {
        }

        void ILoomHosted.OnAction() => OnAction();

        #region Properties

        public event PropertyChangedEventHandler PropertyChanged;

        public bool Set<TValue>(ref TValue storage, TValue value, [CallerMemberName] string propertyName = null)
        {
            if (Equals(storage, value))
            {
                return false;
            }

            storage = value;
            RaisePropertyChanged(propertyName);
            return true;
        }

        // Updates the page's state of that name, and tells the XAML the page hosts as content. On the
        // UI thread only.
        public void RaisePropertyChanged([CallerMemberName] string propertyName = null)
        {
            Update(propertyName);

            var handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        #endregion

        #region Navigation

        public virtual Task NavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (this is IHandle)
            {
                Subscribe();
            }

            return OnNavigatedToAsync(parameter, mode, state);
        }

        protected virtual Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            return Task.CompletedTask;
        }

        public virtual void NavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            if (this is IHandle)
            {
                Unsubscribe();
            }

            OnNavigatedFrom(suspensionState, suspending);
        }

        protected virtual void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
        }

        public virtual void NavigatingFrom(NavigatingEventArgs args)
        {
        }

        public virtual void Subscribe()
        {
        }

        public void Unsubscribe()
        {
            Aggregator.Unsubscribe(this);
        }

        #endregion

        public override IClientService ClientService => _clientService;

        public ISettingsService Settings => _settingsService;

        public IEventAggregator Aggregator => _aggregator;

        public ISession Session => _clientService.Session;

        public bool IsPremium => _clientService.IsPremium;

        public bool IsPremiumAvailable => _clientService.IsPremiumAvailable;

        private bool _isLoading;
        public virtual bool IsLoading
        {
            get => _isLoading;
            set => Set(ref _isLoading, value);
        }

        public XamlRoot XamlRoot => NavigationService?.XamlRoot ?? Host?.XamlRoot;

        public WindowContext Window => NavigationService?.Window;

        public INavigationService NavigationService { get; set; }

        public IDispatcherContext Dispatcher { get; set; }

        #region Popups

        public void HidePopup(Type popupType)
        {
            NavigationService.HidePopup(popupType);
        }

        public Task<ModalPopupResult> ShowPopupAsync(ModalPopup popup, object parameter = null, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return NavigationService.ShowPopupAsync(popup, parameter, requestedTheme);
        }

        public void ShowPopup(ModalPopup popup, object parameter = null, ElementTheme requestedTheme = ElementTheme.Default)
        {
            _ = NavigationService.ShowPopupAsync(popup, parameter, requestedTheme);
        }

        public Task<ModalPopupResult> ShowPopupAsync(string message, string title = null, string primary = null, string secondary = null, string tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            if (ModalPopup.IsAnyPopupOpen(XamlRoot))
            {
                return MessagePopup.ShowNestedAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
            }

            return MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public Task<ModalPopupResult> ShowPopupNestedAsync(string message, string title = null, string primary = null, string secondary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return MessagePopup.ShowNestedAsync(XamlRoot, message, title, primary, secondary, null, destructive, requestedTheme);
        }

        public Task<ModalPopupResult> ShowPopupAsync(FormattedText message, string title = null, string primary = null, string secondary = null, string tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public void ShowPopup(string message, string title = null, string primary = null, string secondary = null, string tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            _ = MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public void ShowPopup(FormattedText message, string title = null, string primary = null, string secondary = null, string tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            _ = MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public Task<InputPopupResult> ShowInputAsync(InputPopupType type, string message, string title = null, string placeholderText = null, string primary = null, string secondary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return InputPopup.ShowAsync(XamlRoot, type, message, title, placeholderText, primary, secondary, destructive, requestedTheme);
        }

        public Task<InputPopupResult> ShowInputNestedAsync(InputPopupType type, string message, string title = null, string placeholderText = null, string primary = null, string secondary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return InputPopup.ShowNestedAsync(XamlRoot, type, message, title, placeholderText, primary, secondary, destructive, requestedTheme);
        }

        public ToastPopup ShowToast(string text, ElementTheme requestedTheme = ElementTheme.Dark, TimeSpan? dismissAfter = null)
        {
            return ToastPopup.Show(XamlRoot, ClientEx.ParseMarkdown(text), null, requestedTheme, dismissAfter);
        }

        public ToastPopup ShowToast(string text, ToastPopupIcon icon, ElementTheme requestedTheme = ElementTheme.Dark, TimeSpan? dismissAfter = null)
        {
            return ToastPopup.Show(XamlRoot, ClientEx.ParseMarkdown(text), icon, requestedTheme, dismissAfter);
        }

        public ToastPopup ShowToast(string text, AnimatedImageSource icon, ElementTheme requestedTheme = ElementTheme.Dark, TimeSpan? dismissAfter = null)
        {
            return ToastPopup.Show(XamlRoot, ClientEx.ParseMarkdown(text), icon, requestedTheme, dismissAfter);
        }

        public void ShowToast(Error error)
        {
            ToastPopup.ShowError(XamlRoot, error);
        }

        #endregion

        public void BeginOnUIThread(DispatcherQueueHandler action)
        {
            var dispatcher = Dispatcher;
            dispatcher ??= BootStrapper.Current.Dispatcher;

            if (dispatcher != null)
            {
                dispatcher.Dispatch(action);
            }
            else
            {
                try
                {
                    action();
                }
                catch { }
            }
        }
    }
}
