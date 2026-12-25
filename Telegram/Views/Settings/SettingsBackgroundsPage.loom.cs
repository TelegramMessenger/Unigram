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
using Telegram.ViewModels;
using Telegram.ViewModels.Settings;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsBackgroundsPage : LoomHostedPage
    {
        public SettingsBackgroundsPage()
        {
            Title = Strings.ChatBackground;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsBackgroundsView>();
    }

    [LoomPage("SettingsBackgroundsPage.loom")]
    public sealed partial class SettingsBackgroundsView : LoomPageBase, IHandle
    {
        private readonly DiffObservableCollection<Background> _wallpapers = new(new BackgroundDiffHandler());

        private long? _chatId;
        private long? _selected;

        public SettingsBackgroundsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateDefaultBackground>(this, Handle);
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is long chatId)
            {
                _chatId = chatId;
            }

            await LoadAsync();
        }

        private DiffObservableCollection<Background> Wallpapers => _wallpapers;

        private void Write(Background background, ref WallpaperRow row)
        {
            row.Id = background.Id;
            row.Selected = background.Id == _selected;
        }

        protected override LoomWallpaper GetGivenWallpaper(long key, bool dark)
        {
            var background = Find(key);
            return background != null ? new LoomWallpaper(background, IsThumbnail: true) : default;
        }

        public void Handle(UpdateDefaultBackground update)
        {
            BeginOnUIThread(Reload);
        }

        private async void Reload()
        {
            await LoadAsync();
        }

        private async Task LoadAsync()
        {
            var dark = NightModeService.Current.IsDarkTheme();
            var freeform = dark ? new[] { 0x6C7FA6, 0x2E344B, 0x7874A7, 0x333258 } : new[] { 0xDBDDBB, 0x6BA587, 0xD5D88D, 0x88B884 };

            var background = ClientService.DefaultBackground;
            var predefined = new Background(Constants.WallpaperColorId, true, dark, string.Empty,
                new Document(string.Empty, "application/x-tgwallpattern", null, null, TdExtensions.GetLocalFile("Assets\\Background.tgv", "Background")),
                new BackgroundTypePattern(new BackgroundFillFreeformGradient(freeform), dark ? 100 : 50, dark, false));

            var items = new List<Background>
            {
                predefined
            };

            var response = await ClientService.SendAsync(new GetInstalledBackgrounds(dark));
            if (response is Backgrounds wallpapers)
            {
                items.AddRange(wallpapers.BackgroundsValue.Where(x => x.Type is not BackgroundTypePattern || x.Type is BackgroundTypePattern pattern && (pattern.IsInverted == dark || dark)));

                var selected = items.FirstOrDefault(x => x.Id == background?.Id);
                if (selected != null)
                {
                    items.Remove(selected);
                }

                if (background != null)
                {
                    items.Insert(0, background);
                }
            }
            else if (background != null)
            {
                items.Add(background);
            }

            var previous = _selected;
            _selected = (background ?? predefined).Id;

            _wallpapers.ReplaceDiff(items);

            // The diff keeps the old one of two with the same id, whose colors or blur may differ.
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(_wallpapers[i], items[i]))
                {
                    continue;
                }

                var same = _wallpapers[i].AreTheSame(items[i]);
                _wallpapers[i] = items[i];

                if (!same && items[i].Id != _selected)
                {
                    RefreshGivenWallpaper(items[i].Id);
                }
            }

            if (previous != _selected)
            {
                Refresh(previous);
            }

            Refresh(_selected);
            RefreshGivenWallpaper(_selected.Value);
        }

        private void Refresh(long? id)
        {
            for (int i = 0; i < _wallpapers.Count; i++)
            {
                if (_wallpapers[i].Id == id)
                {
                    WallpapersRowChanged(i);
                    break;
                }
            }
        }

        private Background? Find(long id)
        {
            foreach (var background in _wallpapers)
            {
                if (background.Id == id)
                {
                    return background;
                }
            }

            return null;
        }

        private async void ChangeToLocal()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.ViewMode = PickerViewMode.Thumbnail;
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                picker.FileTypeFilter.AddRange(Constants.PhotoTypes);

                var file = await picker.PickSingleFileAsync(XamlRoot);
                if (file != null)
                {
                    await file.CopyAsync(await AppPaths.GetTemporaryFolderAsync(), Constants.WallpaperLocalFileName, NameCollisionOption.ReplaceExisting);

                    var confirm = await ShowPopupAsync(new BackgroundPopup(NavigationService), new BackgroundParameters(Constants.WallpaperLocalFileName, _chatId));
                    if (confirm == ModalPopupResult.Primary)
                    {
                        await LoadAsync();
                    }
                }
            }
            catch { }
        }

        private async void ChangeToColor()
        {
            var confirm = await ShowPopupAsync(new BackgroundPopup(NavigationService), new BackgroundParameters(Constants.WallpaperColorFileName, _chatId));
            if (confirm == ModalPopupResult.Primary)
            {
                await LoadAsync();
            }
        }

        private async void Change(long id)
        {
            var background = Find(id);
            if (background == null)
            {
                return;
            }

            var confirm = await ShowPopupAsync(new BackgroundPopup(NavigationService), new BackgroundParameters(background, _chatId));
            if (confirm == ModalPopupResult.Primary)
            {
                await LoadAsync();
            }
        }

        private void Menu(long id, double x, double y)
        {
            var background = Find(id);
            if (background == null || background.Id == Constants.WallpaperLocalId)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Share, background, Strings.ShareFile, Icons.Share);
            flyout.CreateFlyoutItem(Delete, background, Strings.Delete, Icons.Delete, destructive: true);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private async void Share(Background background)
        {
            var response = await ClientService.SendAsync(new GetBackgroundUrl(background.Name, background.Type));
            if (response is HttpUrl url)
            {
                await ShowPopupAsync(new ChooseChatsPopup(), new ChooseChatsConfigurationPostLink(url));
            }
        }

        private async void Delete(Background background)
        {
            var confirm = await ShowPopupAsync(Strings.DeleteChatBackgroundsAlert, Locale.Declension(Strings.R.DeleteBackground, 1), Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new RemoveInstalledBackground(background.Id));
            if (response is Ok)
            {
                await LoadAsync();
            }
        }

        private async void Reset()
        {
            var confirm = await ShowPopupAsync(Strings.ResetChatBackgroundsAlert, Strings.ResetChatBackgroundsAlertTitle, Strings.Reset, Strings.Cancel);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new ResetInstalledBackgrounds());
            if (response is Ok)
            {
                await LoadAsync();
            }
        }
    }
}

namespace Telegram.ViewModels.Settings
{
    // What the XAML BackgroundsPopup still binds to, until it is a Loom popup too.
    public partial class SettingsBackgroundsViewModel : ViewModelBase, IHandle
    {
        private long? _chatId;

        public SettingsBackgroundsViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            Items = new DiffObservableCollection<Background>(new BackgroundDiffHandler());
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateDefaultBackground>(this, Handle);
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState? state)
        {
            if (parameter is long chatId)
            {
                _chatId = chatId;
            }

            var dark = NightModeService.Current.IsDarkTheme();
            var freeform = dark ? new[] { 0x6C7FA6, 0x2E344B, 0x7874A7, 0x333258 } : new[] { 0xDBDDBB, 0x6BA587, 0xD5D88D, 0x88B884 };

            var background = ClientService.DefaultBackground;
            var predefined = new Background(Constants.WallpaperColorId, true, dark, string.Empty,
                new Document(string.Empty, "application/x-tgwallpattern", null, null, TdExtensions.GetLocalFile("Assets\\Background.tgv", "Background")),
                new BackgroundTypePattern(new BackgroundFillFreeformGradient(freeform), dark ? 100 : 50, dark, false));

            var items = new List<Background>
            {
                predefined
            };

            var response = await ClientService.SendAsync(new GetInstalledBackgrounds(dark));
            if (response is Backgrounds wallpapers)
            {
                items.AddRange(wallpapers.BackgroundsValue.Where(x => x.Type is not BackgroundTypePattern || x.Type is BackgroundTypePattern pattern && (pattern.IsInverted == dark || dark)));

                var selected = items.FirstOrDefault(x => x.Id == background?.Id);
                if (selected != null)
                {
                    items.Remove(selected);
                }

                if (background != null)
                {
                    items.Insert(0, background);
                }

                selected = background ?? predefined;

                SelectedItem = selected;
                Items.ReplaceDiff(items);
            }
            else
            {
                if (background != null)
                {
                    items.Add(background);
                    SelectedItem = background;
                }
                else
                {
                    SelectedItem = predefined;
                }

                Items.ReplaceDiff(items);
            }
        }

        private Background? _selectedItem;
        public Background? SelectedItem
        {
            get => _selectedItem;
            set => Set(ref _selectedItem, value);
        }

        public DiffObservableCollection<Background> Items { get; private set; }

        public void Handle(UpdateDefaultBackground update)
        {
            this.BeginOnUIThread(Refresh);
        }

        private async void Refresh()
        {
            await OnNavigatedToAsync(null, NavigationMode.Refresh, null);
        }

        public async Task<ModalPopupResult> ChangeToLocalAsync(bool refresh)
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.ViewMode = PickerViewMode.Thumbnail;
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                picker.FileTypeFilter.AddRange(Constants.PhotoTypes);

                var file = await picker.PickSingleFileAsync(XamlRoot);
                if (file != null)
                {
                    await file.CopyAsync(await AppPaths.GetTemporaryFolderAsync(), Constants.WallpaperLocalFileName, NameCollisionOption.ReplaceExisting);

                    var confirm = await ShowPopupAsync(new BackgroundPopup(NavigationService), new BackgroundParameters(Constants.WallpaperLocalFileName, _chatId));
                    if (confirm == ModalPopupResult.Primary && refresh)
                    {
                        await OnNavigatedToAsync(null, NavigationMode.Refresh, null);
                    }

                    return confirm;
                }
            }
            catch { }

            return ModalPopupResult.None;
        }

        public async Task<ModalPopupResult> ChangeToColorAsync(bool refresh)
        {
            var confirm = await ShowPopupAsync(new BackgroundPopup(NavigationService), new BackgroundParameters(Constants.WallpaperColorFileName, _chatId));
            if (confirm == ModalPopupResult.Primary && refresh)
            {
                await OnNavigatedToAsync(null, NavigationMode.Refresh, null);
            }

            return confirm;
        }

        public async Task<ModalPopupResult> ChangeAsync(Background background, bool refresh)
        {
            var confirm = await ShowPopupAsync(new BackgroundPopup(NavigationService), new BackgroundParameters(background, _chatId));
            if (confirm == ModalPopupResult.Primary && refresh)
            {
                await OnNavigatedToAsync(null, NavigationMode.Refresh, null);
            }

            return confirm;
        }

        public async void Share(Background background)
        {
            if (background == null)
            {
                return;
            }

            var response = await ClientService.SendAsync(new GetBackgroundUrl(background.Name, background.Type));
            if (response is HttpUrl url)
            {
                await ShowPopupAsync(new ChooseChatsPopup(), new ChooseChatsConfigurationPostLink(url));
            }
        }

        public async void Delete(Background background)
        {
            if (background == null)
            {
                return;
            }

            var confirm = await ShowPopupAsync(Strings.DeleteChatBackgroundsAlert, Locale.Declension(Strings.R.DeleteBackground, 1), Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new RemoveInstalledBackground(background.Id));
            if (response is Ok)
            {
                await OnNavigatedToAsync(null, NavigationMode.Refresh, null);
            }
            else if (response is Error error)
            {

            }
        }
    }
}
