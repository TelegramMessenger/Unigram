//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Common;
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
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views
{
    // What a host asks of the page it shows, without knowing its type.
    internal interface ILoomHosted
    {
        LoomHostedPage? Host { set; }

        bool StaysLoaded { get; }

        void Return();

        void OnAction();

        void OnBannerHeightChanged();
    }

    // A Loom page that is its own view model, with ViewModelBase's members copied, since the class
    // already derives from LoomView. The host sets it as its DataContext, so navigation drives it
    // through INavigable.
    public abstract class LoomPageBase : LoomViewBase, INavigable, INotifyPropertyChanged, ILoomHosted
    {
        private readonly IClientService _clientService;
        private readonly ISettingsService _settingsService;
        private readonly IEventAggregator _aggregator;

        protected LoomPageBase(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
        {
            _clientService = clientService;
            _settingsService = settingsService;
            _aggregator = aggregator;
        }

        public LoomHostedPage? Host { get; private set; }

        LoomHostedPage? ILoomHosted.Host
        {
            set => Host = value;
        }

        // Whether going back to the page, scrolled when it was left, finds this same instance with its
        // rows and what was typed. A page whose rows come after it opens needs it: made anew, it has
        // nothing to scroll yet.
        protected virtual bool StaysLoaded => false;

        bool ILoomHosted.StaysLoaded => StaysLoaded;

        private bool _returning;

        void ILoomHosted.Return() => _returning = true;

        // The header's action, which the host makes with UseAction.
        protected virtual void OnAction()
        {
        }

        void ILoomHosted.OnAction() => OnAction();

        // An update that brings a new theme animates only what has an .animation of its own, so a change that comes
        // with one, on either side of it, is left to the frame after.
        protected static void AfterNextFrame(Action action)
        {
            VisualUtilities.QueueCallbackForCompositionRendered(action);
        }

        // ShowMenuUnder, with the menu's right edge at the view's.
        protected bool ShowMenuUnderRight(MenuFlyout flyout, ReadOnlySpan<byte> id)
        {
            return Host != null && Bounds(id, out var bounds) && Host.ShowMenuAlignedRight(flyout, bounds);
        }

        // How much of the page's top the banner of the music or the call covers, for a page with UseStickyChrome.
        public double Banner => Host?.BannerHeight ?? 0;

        void ILoomHosted.OnBannerHeightChanged() => RaisePropertyChanged(nameof(Banner));

        protected override void OnFigureFailed()
        {
            base.OnFigureFailed();
            RaisePropertyChanged(nameof(FigureFailed));
        }

        // A page names the row that was moved and the one it now stands before, or none at the end. A
        // collection's Move wants places, and counts the second one without the moved row.
        protected static (int From, int To) PlacesOf<T>(IList<T> rows, Func<T, bool> isMoved, Func<T, bool>? isNext)
        {
            var from = -1;
            var next = isNext == null ? rows.Count : -1;

            for (int i = 0; i < rows.Count; i++)
            {
                if (isMoved(rows[i]))
                {
                    from = i;
                }
                else if (isNext != null && isNext(rows[i]))
                {
                    next = i;
                }
            }

            return (from, from >= 0 && next > from ? next - 1 : next);
        }

        #region Properties

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Set<TValue>(ref TValue storage, TValue value, [CallerMemberName] string? propertyName = null)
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
        public void RaisePropertyChanged([CallerMemberName] string? propertyName = null)
        {
            // A request can be answered after the page has closed, and what an update writes then is never freed.
            if (IsOpen)
            {
                Update(propertyName);
            }

            var handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        #endregion

        #region Navigation

        public virtual Task NavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (this is IHandle)
            {
                Subscribe();
            }

            if (_returning)
            {
                _returning = false;
                return OnReturnedAsync(parameter, mode, state);
            }

            return OnNavigatedToAsync(parameter, mode, state);
        }

        // Instead of OnNavigatedToAsync, for a page that stayed loaded. It got no updates meanwhile.
        protected virtual Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            return OnNavigatedToAsync(parameter, mode, state);
        }

        protected virtual Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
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

        // For a page that closes once a request is answered: it may have been left meanwhile, and going
        // back would then close the page shown now.
        protected void GoBack(bool clearForward = false)
        {
            if (!IsShown)
            {
                return;
            }

            NavigationService.GoBack();

            if (clearForward)
            {
                NavigationService.ClearForwardStack();
            }
        }

        // The same, replaying the navigation NavigatingFrom cancelled, if there was one.
        protected void GoBack(NavigatingEventArgs? args)
        {
            if (IsShown)
            {
                NavigationService.GoBack(args);
            }
        }

        private bool IsShown => Host != null && NavigationService?.Content == Host;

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

        public XamlRoot? XamlRoot => NavigationService?.XamlRoot ?? Host?.XamlRoot;

        public WindowContext? Window => NavigationService?.Window;

        public INavigationService NavigationService { get; set; } = null!;

        public IDispatcherContext? Dispatcher { get; set; }

        #region Popups

        public void HidePopup(Type popupType)
        {
            NavigationService.HidePopup(popupType);
        }

        public Task<ModalPopupResult> ShowPopupAsync(ModalPopup popup, object? parameter = null, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return NavigationService.ShowPopupAsync(popup, parameter, requestedTheme);
        }

        public void ShowPopup(ModalPopup popup, object? parameter = null, ElementTheme requestedTheme = ElementTheme.Default)
        {
            _ = NavigationService.ShowPopupAsync(popup, parameter, requestedTheme);
        }

        public Task<ModalPopupResult> ShowPopupAsync(string message, string? title = null, string? primary = null, string? secondary = null, string? tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            if (ModalPopup.IsAnyPopupOpen(XamlRoot))
            {
                return MessagePopup.ShowNestedAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
            }

            return MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public Task<ModalPopupResult> ShowPopupNestedAsync(string message, string? title = null, string? primary = null, string? secondary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return MessagePopup.ShowNestedAsync(XamlRoot, message, title, primary, secondary, null, destructive, requestedTheme);
        }

        public Task<ModalPopupResult> ShowPopupAsync(FormattedText message, string? title = null, string? primary = null, string? secondary = null, string? tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public void ShowPopup(string message, string? title = null, string? primary = null, string? secondary = null, string? tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            _ = MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public void ShowPopup(FormattedText message, string? title = null, string? primary = null, string? secondary = null, string? tertiary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            _ = MessagePopup.ShowAsync(XamlRoot, message, title, primary, secondary, tertiary, destructive, requestedTheme);
        }

        public Task<InputPopupResult> ShowInputAsync(InputPopupType type, string message, string? title = null, string? placeholderText = null, string? primary = null, string? secondary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
        {
            return InputPopup.ShowAsync(XamlRoot, type, message, title, placeholderText, primary, secondary, destructive, requestedTheme);
        }

        public Task<InputPopupResult> ShowInputNestedAsync(InputPopupType type, string message, string? title = null, string? placeholderText = null, string? primary = null, string? secondary = null, bool destructive = false, ElementTheme requestedTheme = ElementTheme.Default)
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
