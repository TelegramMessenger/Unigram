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
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsShortcutsPage : LoomHostedPage, ISearchablePage
    {
        public SettingsShortcutsPage()
        {
            Transition = PageTransition.Entrance;
            Title = Strings.ShortcutsTitle;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsShortcutsView>();

        public void Search() => (DataContext as SettingsShortcutsView)?.Search();
    }

    [LoomPage("SettingsShortcutsPage.loom")]
    public sealed partial class SettingsShortcutsView : LoomPageBase
    {
        private readonly IShortcutsService _shortcutsService;

        // The header of a group, or a command.
        private sealed class ShortcutItem
        {
            public ShortcutItem(long key, string header, ShortcutInfo? info)
            {
                Key = key;
                Header = header;
                Info = info;
            }

            public long Key { get; }

            public string Header { get; }

            public ShortcutInfo? Info { get; }
        }

        // Every row, unfiltered, and the same instances throughout: an edit changes the row in place.
        private readonly List<ShortcutItem> _source = new();
        private readonly DiffObservableCollection<ShortcutItem> _items = new();

        private string _query = string.Empty;
        private bool _isEmpty;

        public SettingsShortcutsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IShortcutsService shortcutsService)
            : base(clientService, settingsService, aggregator)
        {
            _shortcutsService = shortcutsService;
        }

        // shortcuts.json is applied asynchronously, so a snapshot taken in the constructor can be
        // the defaults on an install that has customised them.
        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            await _shortcutsService.InitializeAsync();

            if (_source.Count > 0)
            {
                Refresh();
                return;
            }

            var groups = _shortcutsService.GetShortcuts();

            for (int i = 0; i < groups.Count; i++)
            {
                _source.Add(new ShortcutItem(-1 - i, groups[i].Key, null));

                foreach (var info in groups[i])
                {
                    _source.Add(new ShortcutItem((long)info.Command, string.Empty, info));
                }
            }

            Filter();
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            StopRecording();

            // A window that closes on UWP ends its thread, and with it the turn that would do this.
            if (suspending)
            {
                ReleaseKeyboard();
            }
        }

        protected override void OnClosing()
        {
            StopRecording();
            ReleaseKeyboard();
        }

        #region States

        private DiffObservableCollection<ShortcutItem> Shortcuts => _items;

        private bool IsEmpty => _isEmpty;

        private string Query
        {
            get => _query;
            set => SetQuery(value);
        }

        private void SetQuery(string value)
        {
            if (Set(ref _query, value ?? string.Empty, nameof(Query)))
            {
                var count = Filter();

                // The list says nothing to a screen reader when it shrinks, so the row count is the
                // only feedback it has that the query did anything.
                Announce(Locale.Declension(Strings.R.ShortcutsResults, count), "ShortcutsFiltered");
            }
        }

        private int Filter()
        {
            var query = _query.Trim();
            var compact = ShortcutInfo.Compact(query);

            var result = new List<ShortcutItem>();
            var count = 0;

            ShortcutItem? header = null;

            foreach (var item in _source)
            {
                if (item.Info == null)
                {
                    header = item;
                }
                else if (query.Length == 0 || item.Info.Matches(query, compact))
                {
                    // Only once the group has a match, so that none is left with its header alone.
                    if (header != null)
                    {
                        result.Add(header);
                        header = null;
                    }

                    result.Add(item);
                    count++;
                }
            }

            _items.ReplaceDiff(result);
            Set(ref _isEmpty, query.Length > 0 && count == 0, nameof(IsEmpty));

            return count;
        }

        private void Write(ShortcutItem item, ref ShortcutRow row)
        {
            row.Key = item.Key;
            row.Header = item.Header;

            if (item.Info is not ShortcutInfo info)
            {
                return;
            }

            row.Title = ShortcutsService.GetLabel(info.Command);
            row.Name = NameOf(info);
            row.Conflict = ConflictOf(info.Conflict);
            row.Recording = info.IsRecording;

            // Three modifiers and a key at most.
            var keys = info.Shortcut?.Components ?? Array.Empty<string>();
            row.Key1 = keys.Length > 0 ? keys[0] : string.Empty;
            row.Key2 = keys.Length > 1 ? keys[1] : string.Empty;
            row.Key3 = keys.Length > 2 ? keys[2] : string.Empty;
            row.Key4 = keys.Length > 3 ? keys[3] : string.Empty;
        }

        // The keycaps say nothing to a screen reader, so the row says the chord.
        private static string NameOf(ShortcutInfo info)
        {
            return ShortcutsService.GetLabel(info.Command) + ", " + (info.Shortcut?.ToString() ?? Strings.ShortcutsUnbound);
        }

        private static string ConflictOf(ShortcutConflict conflict)
        {
            if (conflict.Kind == ShortcutConflictKind.None)
            {
                return string.Empty;
            }

            if (conflict.Kind == ShortcutConflictKind.Reserved)
            {
                return conflict.Owner switch
                {
                    ShortcutOwner.MessageEditor => Strings.ShortcutsReservedMessageEditor,
                    ShortcutOwner.TextEditing => Strings.ShortcutsReservedTextEditing,
                    _ => Strings.ShortcutsReservedNavigation
                };
            }

            return string.Format(Strings.ShortcutsConflict, ShortcutsService.GetLabel(conflict.Command));
        }

        private ShortcutInfo? Find(long key)
        {
            foreach (var item in _source)
            {
                if (item.Key == key)
                {
                    return item.Info;
                }
            }

            return null;
        }

        private void RefreshRow(ShortcutInfo info)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Info == info)
                {
                    if (ShortcutsRowHeld(i))
                    {
                        ShortcutsRowChanged(i);
                    }

                    return;
                }
            }
        }

        private void RefreshShortcut(ShortcutInfo info)
        {
            info.Shortcut = _shortcutsService.GetShortcut(info.Command);
            RefreshRow(info);
        }

        private void Refresh()
        {
            foreach (var item in _source)
            {
                if (item.Info is ShortcutInfo info)
                {
                    RefreshShortcut(info);
                }
            }
        }

        #endregion

        #region Recording

        // The row listening for a chord. Only ever one: recording takes the keyboard from the whole app.
        private ShortcutInfo? _recording;

        private IShortcutRecording? _lease;
        private DispatcherTimer? _renew;

        // What the handlers below are attached to while the lease is held.
        private UIElement? _keyboard;
        private WindowContext? _window;

        private void Record(long key)
        {
            var info = Find(key);
            if (info == null || Presenter is not LoomPresenter presenter)
            {
                return;
            }

            // Not an early return when it is the same row: clicking one that is already recording
            // means "let me try again", and the refusal it is showing is what has to go.
            StopRecording();

            _recording = info;
            info.IsRecording = true;
            RefreshRow(info);

            HoldKeyboard(presenter.Element);

            // A click gives the page the keyboard but leaves the row without it, and a screen reader's
            // press gives neither.
            FocusShortcut(key);

            Announce(Strings.ShortcutsEditHint, "ShortcutRecording");
        }

        private void StopRecording()
        {
            if (_recording is not ShortcutInfo info)
            {
                return;
            }

            _recording = null;

            info.IsRecording = false;
            info.Conflict = ShortcutConflict.None;
            RefreshRow(info);

            // Not now: the app's own shortcuts may still have to see the key that ended the recording,
            // and Escape would then go back. Nor can the last handler of an event go while it is raised.
            DispatcherQueue.GetForCurrentThread().TryEnqueue(OnRecordingStopped);
        }

        private void OnRecordingStopped()
        {
            if (_recording == null)
            {
                ReleaseKeyboard();
            }
        }

        private void HoldKeyboard(UIElement keyboard)
        {
            if (_keyboard != null)
            {
                _lease?.Renew();
                return;
            }

            _lease = _shortcutsService.Record();

            _renew = new DispatcherTimer
            {
                // Comfortably inside the lease, so a UI thread busy for a moment costs a renewal
                // rather than the recording.
                Interval = TimeSpan.FromMilliseconds(ShortcutsService.RecordingLease / 3)
            };

            _renew.Tick += OnRenew;
            _renew.Start();

            _keyboard = keyboard;
            _keyboard.PreviewKeyDown += OnPreviewKeyDown;
            _keyboard.LosingFocus += OnLosingFocus;

            _window = Window;

            if (_window != null)
            {
                _window.Activated += OnWindowActivated;
            }
        }

        private void ReleaseKeyboard()
        {
            if (_keyboard != null)
            {
                _keyboard.PreviewKeyDown -= OnPreviewKeyDown;
                _keyboard.LosingFocus -= OnLosingFocus;
                _keyboard = null;
            }

            if (_window != null)
            {
                _window.Activated -= OnWindowActivated;
                _window = null;
            }

            if (_renew != null)
            {
                _renew.Stop();
                _renew.Tick -= OnRenew;
                _renew = null;
            }

            _lease?.Dispose();
            _lease = null;
        }

        private void OnRenew(object? sender, object e)
        {
            _lease?.Renew();
        }

        // Before the page's own handling of keys, which skips a handled one: Space and Enter don't press
        // the row, and the arrows don't leave it.
        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (_recording is not ShortcutInfo info)
            {
                return;
            }

            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                StopRecording();
                return;
            }

            // Tab is the other way out, and it has somewhere to go, so it keeps its own meaning.
            if (e.Key == VirtualKey.Tab)
            {
                StopRecording();
                return;
            }

            // Everything else belongs to the recording, and a modifier on its own is only the first
            // half of a chord.
            e.Handled = true;

            _lease?.Renew();

            if (_shortcutsService.TryGetShortcut(e, out Shortcut shortcut))
            {
                Commit(info, shortcut);
            }
        }

        // A refused chord leaves the row recording, so it costs nothing but another try.
        private async void Commit(ShortcutInfo info, Shortcut shortcut)
        {
            var conflict = _shortcutsService.GetConflict(shortcut, info.Command);
            if (conflict.Kind != ShortcutConflictKind.None)
            {
                info.Conflict = conflict;
                RefreshRow(info);

                Announce(shortcut + ". " + ConflictOf(conflict), "ShortcutRecording");
                return;
            }

            StopRecording();

            await _shortcutsService.UpdateAsync(shortcut, info.Command);
            RefreshShortcut(info);

            Announce(NameOf(info), "ShortcutRecording");
        }

        // The page's rows and buttons share one element, so the keyboard only leaves it for the search
        // field, which lies over the page, or for something outside.
        private void OnLosingFocus(UIElement sender, LosingFocusEventArgs args)
        {
            if (args.NewFocusedElement is not TextBox)
            {
                for (var parent = args.NewFocusedElement; parent != null; parent = VisualTreeHelper.GetParent(parent))
                {
                    if (parent == _keyboard)
                    {
                        return;
                    }
                }
            }

            StopRecording();
        }

        // The focus stays where it is in a window that is left, and the lease silences the others too.
        private void OnWindowActivated(object? sender, WindowActivatedEventArgs e)
        {
            if (!e.IsActive)
            {
                StopRecording();
            }
        }

        private void Announce(string text, string activityId)
        {
            if (Presenter is LoomPresenter presenter)
            {
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(presenter.Element);
                peer?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                    AutomationNotificationProcessing.MostRecent, text, activityId);
            }
        }

        #endregion

        #region Events

        private void Menu(long key, double x, double y)
        {
            var info = Find(key);
            if (info == null)
            {
                return;
            }

            var flyout = new MenuFlyout();

            if (info.Shortcut != null)
            {
                flyout.CreateFlyoutItem(Unbind, info, Strings.ShortcutsRemove, Icons.Delete, destructive: true);
            }

            flyout.CreateFlyoutItem(Reset, info, Strings.ShortcutsRestoreDefault, Icons.ArrowReset);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private async void Unbind(ShortcutInfo info)
        {
            StopRecording();

            await _shortcutsService.UnbindAsync(info.Command);
            RefreshShortcut(info);
        }

        private async void Reset(ShortcutInfo info)
        {
            StopRecording();

            await _shortcutsService.ResetAsync(info.Command);
            RefreshShortcut(info);
        }

        private async void Export()
        {
            StopRecording();

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = "shortcuts"
            };

            picker.FileTypeChoices.Add("JSON", new[] { ".json" });

            try
            {
                var file = await picker.PickSaveFileAsync(XamlRoot);
                if (file == null)
                {
                    return;
                }

                // FileItemIO rather than System.IO: a picked file is reachable through the broker that
                // granted it and nothing else.
                await FileItemIO.WriteTextAsync(file, _shortcutsService.Export());
            }
            catch
            {
                // A cancelled or unwritable picker is not worth a message.
            }
        }

        private async void Import()
        {
            StopRecording();

            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };

            picker.FileTypeFilter.Add(".json");

            string text;

            try
            {
                var file = await picker.PickSingleFileAsync(XamlRoot);
                if (file == null)
                {
                    return;
                }

                text = await FileItemIO.ReadTextAsync(file);
            }
            catch
            {
                return;
            }

            var result = await _shortcutsService.ImportAsync(text);
            if (!result.Valid)
            {
                ShowToast(Strings.ShortcutsImportInvalid, ToastPopupIcon.Error);
                return;
            }

            Refresh();

            var message = Locale.Declension(Strings.R.ShortcutsImported, result.Applied);

            // Said out loud rather than swallowed: an entry that was dropped is the only sign that
            // the file asked for something the editor would not allow either.
            if (result.Ignored > 0)
            {
                message += ", " + Locale.Declension(Strings.R.ShortcutsImportIgnored, result.Ignored);
            }

            ShowToast(message);
        }

        private async void ResetAll()
        {
            StopRecording();

            var confirm = await ShowPopupAsync(Strings.ShortcutsRestoreAllConfirm, Strings.ShortcutsRestoreAll, Strings.OK, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            await _shortcutsService.ResetAllAsync();
            Refresh();
        }

        #endregion
    }
}
