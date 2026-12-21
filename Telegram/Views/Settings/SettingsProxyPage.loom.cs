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
using Telegram.ViewModels;
using Telegram.ViewModels.Settings;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsProxyPage : LoomHostedPage, INavigablePage
    {
        public SettingsProxyPage()
        {
            Title = Strings.ProxySettings;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsProxyView>();

        public void OnBackRequested(BackRequestedRoutedEventArgs args)
        {
            if (DataContext is SettingsProxyView view && view.EndSelection())
            {
                args.Handled = true;
            }
        }
    }

    // A tap enables a connection until something is selected; from then on a tap selects. Ctrl and
    // Shift select from the start, as in any Windows list, and so do the menu's Select and a long press.
    [LoomPage("SettingsProxyPage.loom")]
    public sealed partial class SettingsProxyView : LoomPageBase, IHandle
    {
        private readonly IProxyService _proxyService;

        private readonly ObservableCollection<ProxyViewModel> _connections = new();
        private readonly HashSet<int> _selected = new();

        private int _anchor;
        private int _type;
        private bool _ready;

        public SettingsProxyView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IProxyService proxyService)
            : base(clientService, settingsService, aggregator)
        {
            _proxyService = proxyService;
            _type = AppSettings.EnabledProxyId;
        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            BridgeApplicationContext.LoopbackExempt(true);

            EndSelection();

            var response = await _proxyService.GetProxiesAsync();
            if (response is AddedProxies proxies)
            {
                _connections.Clear();

                foreach (var proxy in proxies.Proxies)
                {
                    _connections.Add(new ProxyViewModel(proxy));
                }

                foreach (var connection in _connections)
                {
                    _ = PingAsync(connection);
                }
            }

            _ready = true;
            Handle(ClientService.ConnectionState);
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateConnectionState>(this, Handle)
                .Subscribe<UpdateOption>(Handle);
        }

        private ObservableCollection<ProxyViewModel> Connections => _connections;

        private bool IsDisabled => _type == 0;

        private bool IsSystem => _type == -1;

        private bool Selecting => _selected.Count > 0;

        private int SelectedCount => _selected.Count;

        private bool CanCopy
        {
            get
            {
                foreach (var connection in _connections)
                {
                    if (_selected.Contains(connection.Id) && !IsShareable(connection))
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        private void Write(ProxyViewModel connection, ref ConnectionRow row)
        {
            row.Id = connection.Id;
            row.Name = connection.DisplayName;
            row.Enabled = connection.IsEnabled;
            row.Selected = _selected.Contains(connection.Id);

            switch (connection.Status)
            {
                case ConnectionStatusConnecting:
                    row.Status = Strings.Connecting;
                    row.Tone = 0;
                    break;
                case ConnectionStatusNotTested:
                    row.Status = Strings.ProxyNotTested;
                    row.Tone = 0;
                    break;
                case ConnectionStatusReady ready:
                    var ping = ready.Seconds != 0
                        ? ", " + string.Format(Strings.Ping, Math.Truncate(ready.Seconds * 1000))
                        : string.Empty;

                    row.Status = (ready.IsConnected ? Strings.Connected : Strings.Available) + ping;
                    row.Tone = ready.IsConnected ? 0 : 1;
                    break;
                case ConnectionStatusError:
                    row.Status = Strings.Unavailable;
                    row.Tone = 2;
                    break;
                default:
                    row.Status = Strings.Checking;
                    row.Tone = 0;
                    break;
            }
        }

        private static bool IsShareable(ProxyViewModel connection)
        {
            return connection.Type is ProxyTypeMtproto or ProxyTypeSocks5 or ProxyTypeWeb;
        }

        private async Task PingAsync(ProxyViewModel connection)
        {
            // A check would load the provider's page in a web view of its own for every saved proxy.
            // The enabled one reports through the connection state instead.
            if (connection.Type is ProxyTypeWeb)
            {
                return;
            }

            var status = await ClientService.SendAsync(new PingProxy(connection.Proxy));
            BeginOnUIThread(() =>
            {
                if (status is Seconds seconds)
                {
                    connection.Seconds = seconds.SecondsValue;
                    connection.Error = null;
                    connection.Status = new ConnectionStatusReady(connection.IsEnabled, seconds.SecondsValue);
                }
                else if (status is Error error)
                {
                    connection.Seconds = 0;
                    connection.Error = error;
                    connection.Status = new ConnectionStatusError(error);
                }

                Refresh(connection);
            });
        }

        public void Handle(UpdateConnectionState update)
        {
            BeginOnUIThread(() => Handle(update.State));
        }

        public void Handle(UpdateOption update)
        {
            if (update.Name == OptionsService.R.EnabledProxyId)
            {
                BeginOnUIThread(() => Handle(ClientService.ConnectionState));
            }
        }

        private void Handle(ConnectionState state)
        {
            if (_ready is false)
            {
                return;
            }

            var enabledProxyId = AppSettings.EnabledProxyId;
            SetType(enabledProxyId);

            for (int i = 0; i < _connections.Count; i++)
            {
                var connection = _connections[i];
                connection.IsEnabled = connection.Id == enabledProxyId;

                if (connection.IsEnabled)
                {
                    switch (state)
                    {
                        case ConnectionStateConnecting:
                        case ConnectionStateConnectingToProxy:
                            connection.Status = new ConnectionStatusConnecting();
                            break;
                        case ConnectionStateUpdating:
                        case ConnectionStateReady:
                            connection.Status = new ConnectionStatusReady(true, connection.Seconds);
                            break;
                    }
                }
                else if (connection.Error != null)
                {
                    connection.Status = new ConnectionStatusError(connection.Error);
                }
                else if (connection.Seconds > 0)
                {
                    connection.Status = new ConnectionStatusReady(false, connection.Seconds);
                }
                else if (connection.Type is ProxyTypeWeb)
                {
                    connection.Status = new ConnectionStatusNotTested();
                }
                else
                {
                    connection.Status = new ConnectionStatusChecking();
                }

                ConnectionsRowChanged(i);
            }
        }

        private void SetType(int value)
        {
            if (_type != value)
            {
                _type = value;
                RaisePropertyChanged(nameof(IsDisabled));
                RaisePropertyChanged(nameof(IsSystem));
            }
        }

        private void Refresh(ProxyViewModel connection)
        {
            var index = _connections.IndexOf(connection);
            if (index >= 0)
            {
                ConnectionsRowChanged(index);
            }
        }

        private ProxyViewModel Find(long id)
        {
            foreach (var connection in _connections)
            {
                if (connection.Id == id)
                {
                    return connection;
                }
            }

            return null;
        }

        private void Disable()
        {
            if (_ready && _type != 0)
            {
                SetType(0);
                _proxyService.DisableProxy();
                Handle(ClientService.ConnectionState);
            }
        }

        private void UseSystem()
        {
            if (_ready && _type != -1)
            {
                SetType(-1);
                _proxyService.EnableSystemProxy();
                Handle(ClientService.ConnectionState);
            }
        }

        private async void Add()
        {
            EndSelection();

            var popup = new ProxyPopup(ClientService);

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = _proxyService.AddProxy(popup.Proxy, false);
            if (response is AddedProxy proxy)
            {
                var connection = new ProxyViewModel(proxy);
                _connections.Add(connection);
                Enable(connection);

                await PingAsync(connection);
            }
        }

        private void Enable(ProxyViewModel connection)
        {
            EndSelection();

            SetType(connection.Id);

            _proxyService.EnableProxy(connection.Id);
            Handle(ClientService.ConnectionState);
        }

        private void Tap(long id, bool control, bool shift)
        {
            var connection = Find(id);
            if (connection == null)
            {
                return;
            }

            if (shift && _anchor != 0 && Find(_anchor) is ProxyViewModel anchor)
            {
                var from = _connections.IndexOf(anchor);
                var to = _connections.IndexOf(connection);

                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                {
                    if (_selected.Add(_connections[i].Id))
                    {
                        ConnectionsRowChanged(i);
                    }
                }

                SelectionChanged();
            }
            else if (control || shift || Selecting)
            {
                Toggle(connection);
            }
            else
            {
                Enable(connection);
            }
        }

        private void Select(long id)
        {
            if (Find(id) is ProxyViewModel connection && !_selected.Contains(connection.Id))
            {
                Toggle(connection);
            }
        }

        private void Toggle(ProxyViewModel connection)
        {
            if (!_selected.Remove(connection.Id))
            {
                _selected.Add(connection.Id);
            }

            _anchor = connection.Id;

            Refresh(connection);
            SelectionChanged();
        }

        private void SelectAll()
        {
            for (int i = 0; i < _connections.Count; i++)
            {
                if (_selected.Add(_connections[i].Id))
                {
                    ConnectionsRowChanged(i);
                }
            }

            SelectionChanged();
        }

        private void ClearSelection()
        {
            EndSelection();
        }

        // True when there was a selection to end.
        public bool EndSelection()
        {
            _anchor = 0;

            if (_selected.Count == 0)
            {
                return false;
            }

            _selected.Clear();

            for (int i = 0; i < _connections.Count; i++)
            {
                ConnectionsRowChanged(i);
            }

            SelectionChanged();
            return true;
        }

        private void SelectionChanged()
        {
            RaisePropertyChanged(nameof(Selecting));
            RaisePropertyChanged(nameof(SelectedCount));
            RaisePropertyChanged(nameof(CanCopy));
        }

        private List<ProxyViewModel> Selection()
        {
            var selection = new List<ProxyViewModel>(_selected.Count);

            foreach (var connection in _connections)
            {
                if (_selected.Contains(connection.Id))
                {
                    selection.Add(connection);
                }
            }

            return selection;
        }

        private void Menu(long id, LoomValue x, LoomValue y)
        {
            var connection = Find(id);
            if (connection == null)
            {
                return;
            }

            var flyout = new MenuFlyout();

            if (_selected.Count > 1 && _selected.Contains(connection.Id))
            {
                if (CanCopy)
                {
                    flyout.CreateFlyoutItem(CopySelected, Strings.CopySelected, Icons.Copy, VirtualKey.C, VirtualKeyModifiers.Control);
                    flyout.CreateFlyoutItem(ShareSelected, Strings.ShareLinks, Icons.Share);
                }

                flyout.CreateFlyoutItem(DeleteSelected, Strings.DeleteSelected, Icons.Delete, destructive: true);
            }
            else
            {
                if (IsShareable(connection))
                {
                    flyout.CreateFlyoutItem(Share, connection, Strings.ShareFile, Icons.Share);
                    flyout.CreateFlyoutItem(Copy, connection, Strings.CopyLink, Icons.Copy);
                }

                flyout.CreateFlyoutItem(Edit, connection, Strings.Edit, Icons.Edit);
                flyout.CreateFlyoutItem(Delete, connection, Strings.Delete, Icons.Delete, destructive: true);

                flyout.CreateFlyoutSeparator();

                if (!_selected.Contains(connection.Id))
                {
                    flyout.CreateFlyoutItem(Toggle, connection, Strings.Select, Icons.CheckmarkCircle);
                }
            }

            flyout.ShowAt(Presenter.Element, new Point((float)x.ToDouble(), (float)y.ToDouble()));
        }

        private async void Edit(ProxyViewModel connection)
        {
            EndSelection();

            var popup = new ProxyPopup(ClientService, connection);

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = _proxyService.EditProxy(connection.Id, popup.Proxy);
            if (response is AddedProxy proxy)
            {
                var index = _connections.IndexOf(connection);
                var edited = new ProxyViewModel(proxy);

                if (index >= 0)
                {
                    _connections[index] = edited;
                }
                else
                {
                    _connections.Add(edited);
                }

                await PingAsync(edited);
            }

            Handle(ClientService.ConnectionState);
        }

        private async void Delete(ProxyViewModel connection)
        {
            EndSelection();

            var confirm = await ShowPopupAsync(Strings.DeleteProxyConfirm, Strings.DeleteProxyTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            Remove(connection);
            Handle(ClientService.ConnectionState);
        }

        private async void DeleteSelected()
        {
            var selection = Selection();
            if (selection.Count == 0)
            {
                return;
            }

            var message = selection.Count > 1 ? Strings.DeleteProxyMultiConfirm : Strings.DeleteProxyConfirm;

            var confirm = await ShowPopupAsync(message, Strings.DeleteProxyTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            EndSelection();

            foreach (var connection in selection)
            {
                Remove(connection);
            }

            Handle(ClientService.ConnectionState);
        }

        private void Remove(ProxyViewModel connection)
        {
            if (connection.Id == AppSettings.EnabledProxyId)
            {
                SetType(0);
            }

            _proxyService.RemoveProxy(connection.Id);
            _connections.Remove(connection);
        }

        private async void Share(ProxyViewModel connection)
        {
            EndSelection();

            var response = await ClientService.SendAsync(new GetInternalLink(new InternalLinkTypeProxy(connection.Proxy), true));
            if (response is HttpUrl httpUrl)
            {
                await ShowPopupAsync(new ChooseChatsPopup(), new ChooseChatsConfigurationPostLink(httpUrl));
            }
        }

        private async void Copy(ProxyViewModel connection)
        {
            EndSelection();

            var response = await ClientService.SendAsync(new GetInternalLink(new InternalLinkTypeProxy(connection.Proxy), true));
            if (response is HttpUrl httpUrl)
            {
                MessageHelper.CopyLink(XamlRoot, httpUrl.Url);
            }
        }

        private async Task<string> LinksAsync(List<ProxyViewModel> selection)
        {
            var builder = new StringBuilder();

            foreach (var connection in selection)
            {
                var response = await ClientService.SendAsync(new GetInternalLink(new InternalLinkTypeProxy(connection.Proxy), true));
                if (response is HttpUrl httpUrl)
                {
                    if (builder.Length > 0)
                    {
                        builder.Append('\n');
                    }

                    builder.Append(httpUrl.Url);
                }
            }

            return builder.ToString();
        }

        private async void CopySelected()
        {
            var selection = Selection();
            EndSelection();

            var links = await LinksAsync(selection);
            if (links.Length > 0)
            {
                MessageHelper.CopyLink(XamlRoot, links);
            }
        }

        private async void ShareSelected()
        {
            var selection = Selection();
            EndSelection();

            var links = await LinksAsync(selection);
            if (links.Length > 0)
            {
                await ShowPopupAsync(new ChooseChatsPopup(), new ChooseChatsConfigurationPostText(links));
            }
        }
    }
}

namespace Telegram.ViewModels.Settings
{
    // What the XAML SettingsProxyPopup still binds to, until it is a Loom popup too.
    public partial class SettingsProxyViewModel : ViewModelBase, IHandle
    {
        private readonly IProxyService _proxyService;
        private bool _ready;

        public SettingsProxyViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IProxyService proxyService)
            : base(clientService, settingsService, aggregator)
        {
            _proxyService = proxyService;
            _type = AppSettings.EnabledProxyId;

            Items = new RangeObservableCollection<ProxyViewModel>();
        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            BridgeApplicationContext.LoopbackExempt(true);

            var response = await _proxyService.GetProxiesAsync();
            if (response is AddedProxies proxies)
            {
                Items.ReplaceWith(proxies.Proxies.Select(x => new ProxyViewModel(x)));

                Parallel.ForEach(Items, async (item) =>
                {
                    await UpdateAsync(item);
                });
            }

            _ready = true;
            Handle(ClientService.ConnectionState);
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateConnectionState>(this, Handle)
                .Subscribe<UpdateOption>(Handle);
        }

        private async Task UpdateAsync(ProxyViewModel proxy)
        {
            var proxyId = proxy.Id;
            //if (proxy is SystemProxyViewModel && !HttpProxyWatcher.Current.IsEnabled)
            //{
            //    proxyId = 0;
            //}

            if (proxy.Type is ProxyTypeWeb)
            {
                // A check would load the provider's page in a web view of its own for every saved proxy.
                // The enabled one reports through the connection state instead.
                return;
            }

            var status = await ClientService.SendAsync(new PingProxy(proxy.Proxy));
            BeginOnUIThread(() =>
            {
                if (status is Seconds seconds)
                {
                    proxy.Seconds = seconds.SecondsValue;
                    proxy.Error = null;
                    proxy.Status = new ConnectionStatusReady(proxy.IsEnabled, seconds.SecondsValue);
                }
                else if (status is Error error)
                {
                    proxy.Seconds = 0;
                    proxy.Error = error;
                    proxy.Status = new ConnectionStatusError(error);
                }
            });
        }

        public void Handle(UpdateConnectionState update)
        {
            BeginOnUIThread(() => Handle(update.State));
        }

        public void Handle(UpdateOption update)
        {
            if (update.Name == OptionsService.R.EnabledProxyId)
            {
                BeginOnUIThread(() => Handle(ClientService.ConnectionState));
            }
        }

        private void Handle(ConnectionState state)
        {
            var enabledProxyId = AppSettings.EnabledProxyId;

            SetType(enabledProxyId, false);

            foreach (var item in Items)
            {
                item.IsEnabled = item.Id == enabledProxyId;

                if (!item.IsEnabled)
                {
                    if (item.Error != null)
                    {
                        item.Status = new ConnectionStatusError(item.Error);
                    }
                    else if (item.Seconds > 0)
                    {
                        item.Status = new ConnectionStatusReady(false, item.Seconds);
                    }
                    else if (item.Type is ProxyTypeWeb)
                    {
                        item.Status = new ConnectionStatusNotTested();
                    }
                    else
                    {
                        item.Status = new ConnectionStatusChecking();
                    }

                    continue;
                }

                switch (state)
                {
                    case ConnectionStateWaitingForNetwork:
                        //ShowStatus(Strings.WaitingForNetwork);
                        break;
                    case ConnectionStateConnecting:
                    case ConnectionStateConnectingToProxy:
                        item.Status = new ConnectionStatusConnecting();
                        break;
                    case ConnectionStateUpdating:
                    case ConnectionStateReady:
                        item.Status = new ConnectionStatusReady(true, item.Seconds);
                        break;
                }
            }
        }

        private int _type;
        public int Type
        {
            get => _type;
            set => SetType(value);
        }

        private async void SetType(int value, bool update = true)
        {
            if (_ready is false)
            {
                return;
            }

            if (value > 0 && update && Items.Empty())
            {
                Add();
                RaisePropertyChanged(nameof(IsDisabled));
                RaisePropertyChanged(nameof(IsSystem));
                //RaisePropertyChanged(nameof(IsCustom));

                return;
            }

            if (Set(ref _type, value, nameof(Type)))
            {
                RaisePropertyChanged(nameof(IsDisabled));
                RaisePropertyChanged(nameof(IsSystem));
                //RaisePropertyChanged(nameof(IsCustom));

                if (update)
                {
                    if (IsDisabled)
                    {
                        _proxyService.DisableProxy();
                    }
                    else if (IsSystem)
                    {
                        _proxyService.EnableSystemProxy();
                    }
                    Handle(ClientService.ConnectionState);
                }
            }
        }

        public bool IsDisabled
        {
            get => _type == 0;
            set
            {
                if (value)
                {
                    SetType(0);
                }
            }
        }

        public bool IsSystem
        {
            get => _type == -1;
            set
            {
                if (value)
                {
                    SetType(-1);
                }
            }
        }

        public RangeObservableCollection<ProxyViewModel> Items { get; private set; }

        public RangeObservableCollection<ProxyViewModel> SelectedItems { get; private set; } = new();

        public void Select(ProxyViewModel item)
        {
            SelectedItems.Add(item);
        }

        public async void Add()
        {
            var popup = new ProxyPopup(ClientService);

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = _proxyService.AddProxy(popup.Proxy, false);
            if (response is AddedProxy proxy)
            {
                var connection = new ProxyViewModel(proxy);
                Items.Add(connection);
                Enable(connection);

                await UpdateAsync(connection);
            }
        }

        public async void Enable(ProxyViewModel proxy)
        {
            SelectedItems.Clear();

            SetType(proxy.Id, false);

            _proxyService.EnableProxy(proxy.Id);
            Handle(ClientService.ConnectionState);
        }

        public async void Edit(ProxyViewModel connection)
        {
            SelectedItems.Clear();

            var popup = new ProxyPopup(ClientService, connection);

            var confirm = await ShowPopupAsync(popup);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = _proxyService.EditProxy(connection.Id, popup.Proxy);
            if (response is AddedProxy proxy)
            {
                var index = Items.IndexOf(connection);
                Items.Remove(connection);

                var edited = new ProxyViewModel(proxy);
                Items.Insert(index, edited);
                await UpdateAsync(edited);
            }

            Handle(ClientService.ConnectionState);
        }

        public async void Delete(ProxyViewModel proxy)
        {
            SelectedItems.Clear();

            var confirm = await ShowPopupAsync(Strings.DeleteProxyConfirm, Strings.DeleteProxyTitle, Strings.OK, Strings.Cancel);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            _proxyService.RemoveProxy(proxy.Id);
            Items.Remove(proxy);

            Handle(ClientService.ConnectionState);
        }

        public async void DeleteSelected()
        {
            var selected = SelectedItems.ToList();

            var confirm = await ShowPopupAsync(Strings.DeleteProxyMultiConfirm, Strings.DeleteProxyTitle, Strings.OK, Strings.Cancel);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            SelectedItems.Clear();

            foreach (var proxy in selected)
            {
                if (proxy.Id == AppSettings.EnabledProxyId)
                {
                    SetType(0, false);
                }

                _proxyService.RemoveProxy(proxy.Id);
                Items.Remove(proxy);
            }

            Handle(ClientService.ConnectionState);
        }
    }

    public partial class ProxyViewModel : BindableBase
    {
        private readonly AddedProxy _proxy;

        public ProxyViewModel(AddedProxy proxy)
        {
            _proxy = proxy;
            _enabled = proxy.IsEnabled;
        }

        public Proxy Proxy => _proxy.Proxy;
        public ProxyType Type => _proxy.Proxy.Type;

        private bool _enabled;
        public bool IsEnabled
        {
            get => _enabled;
            set => Set(ref _enabled, value);
        }

        public int LastUsedDate => _proxy.LastUsedDate;
        public int Port => _proxy.Proxy.Port;
        public string Server => _proxy.Proxy.Server;
        public int Id => _proxy.Id;

        public string DisplayName => Type is ProxyTypeWeb web
            ? string.IsNullOrEmpty(web.Path) ? Server : $"{Server}/{web.Path}"
            : $"{Server}:{Port}";

        private ConnectionStatus _status = new ConnectionStatusChecking();
        public ConnectionStatus Status
        {
            get => _status;
            set => Set(ref _status, value);
        }

        public double Seconds { get; set; }
        public Error Error { get; set; }
    }

    public interface ConnectionStatus
    {
    }

    public partial class ConnectionStatusChecking : ConnectionStatus
    {
    }

    public partial class ConnectionStatusConnecting : ConnectionStatus
    {
    }

    public partial class ConnectionStatusNotTested : ConnectionStatus
    {
    }

    public partial class ConnectionStatusReady : ConnectionStatus
    {
        public ConnectionStatusReady(bool connected, double seconds)
        {
            IsConnected = connected;
            Seconds = seconds;
        }

        public bool IsConnected { get; private set; }
        public double Seconds { get; private set; }
    }

    public partial class ConnectionStatusError : ConnectionStatus
    {
        public ConnectionStatusError(Error error)
        {
            Error = error;
        }

        public Error Error { get; private set; }
    }
}
