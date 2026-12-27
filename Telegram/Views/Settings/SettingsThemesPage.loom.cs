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
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Settings;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsThemesPage : LoomHostedPage
    {
        public SettingsThemesPage()
        {
            Title = Strings.ColorThemes;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsThemesView>();
    }

    [LoomPage("SettingsThemesPage.loom")]
    public sealed partial class SettingsThemesView : LoomPageBase
    {
        private readonly IThemeService _themeService;
        private readonly LoomThemeActions _actions;

        // The built-ins, then the installed theme files.
        private readonly List<ThemeData> _data = new();

        // Built once: each one loads its variants, backgrounds included.
        private ThemeData[]? _builtIns;

        private ThemeData? _selected;

        // Kept because NavigationService no longer has it once the window has closed.
        private WindowContext? _window;

        private int _refresh;
        private bool _isShown;

        public SettingsThemesView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IThemeService themeService)
            : base(clientService, settingsService, aggregator)
        {
            _themeService = themeService;
            _actions = new LoomThemeActions(this, themeService, RefreshAsync);

            Name = clientService.TryGetUser(clientService.Options.MyId, out User user)
                ? LoomChatName.Of(clientService, user)
                : LoomChatName.Of(clientService, 0, 0);
            ReplyTitle = user?.FullName() ?? string.Empty;
        }

        #region Preview

        private LoomChatLook Look { get; set; } = LoomChatLook.Of(null, null);

        private LoomChatName Name { get; }

        private LoomChatMessage Incoming { get; } = LoomChatMessage.Of(Strings.FontSizePreviewLine1, DateTime.Now.AddSeconds(-25), false);

        private LoomChatMessage Outgoing { get; } = LoomChatMessage.Of(Strings.FontSizePreviewLine2, DateTime.Now, true);

        private string ReplyTitle { get; }

        private double BubbleRadius => AppSettings.Appearance.BubbleRadius;

        private double MessageSize => AppSettings.Appearance.MessageFontSize;

        private void RefreshLook()
        {
            Look = LoomChatLook.Of(Window);
            RaisePropertyChanged(nameof(Look));
        }

        #endregion

        private sealed record ThemeVariant(string Id, string Name, string Tooltip, string Icon, string IconColor, string Color, string Dot, bool Selected);

        private IReadOnlyList<LoomThemePreview> Themes { get; set; } = Array.Empty<LoomThemePreview>();

        private string SelectedTheme => _selected != null ? LoomThemeCard.GetId(_selected.Info) : string.Empty;

        private IReadOnlyList<ThemeVariant> Variants { get; set; } = Array.Empty<ThemeVariant>();

        private string Footer => _selected?.SelectedAccent?.Name == ThemeData.SystemThemeId
            ? Strings.UseSystemAccentColorInfo
            : string.Empty;

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _isShown = true;

            ResetChatTheme();

            // Before the first await, so leaving the page while the built-ins load cannot run
            // OnNavigatedFrom ahead of it and leave the window holding this.
            if (_window == null && Window is WindowContext window)
            {
                _window = window;
                _window.ChatThemeChanged += OnChatThemeChanged;
            }

            RefreshLook();

            _builtIns ??= await Task.WhenAll(
                ThemeData.CreateAsync(ClientService, TelegramThemeType.Classic),
                ThemeData.CreateAsync(ClientService, TelegramThemeType.Day),
                ThemeData.CreateAsync(ClientService, TelegramThemeType.Tinted),
                ThemeData.CreateAsync(ClientService, TelegramThemeType.Night));

            await RefreshAsync();
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _isShown = false;

            if (_window != null)
            {
                _window.ChatThemeChanged -= OnChatThemeChanged;
                _window = null;
            }
        }

        // The page shows what the app wears, so the theme of the chat opened last goes away.
        private void ResetChatTheme()
        {
            if (Window is WindowContext window && Host != null && window.UpdateChatTheme(Host.ActualTheme, null, null, null, null))
            {
                Aggregator.Publish(new UpdateDefaultBackground(false, ClientService.GetDefaultBackground(false)));
                Aggregator.Publish(new UpdateDefaultBackground(true, ClientService.GetDefaultBackground(true)));
            }
        }

        private async Task RefreshAsync()
        {
            if (_builtIns == null)
            {
                return;
            }

            var refresh = ++_refresh;
            var files = await _themeService.GetCustomThemesAsync();

            if (refresh != _refresh || !_isShown)
            {
                return;
            }

            _data.Clear();
            _data.AddRange(_builtIns);
            _data.AddRange(files.OfType<ThemeCustomInfo>().Select(x => new ThemeData(ClientService, x)));

            _selected = FindWorn();
            ShowThemes();
        }

        private void ShowThemes()
        {
            var themes = new List<LoomThemePreview>(_data.Count);

            for (int i = 0; i < _data.Count; i++)
            {
                var theme = _data[i];
                var settings = theme.SelectedAccent;

                var info = settings != null ? ThemeAccentInfo.FromSettings(theme.RequestedTheme, settings) : theme.Info;
                themes.Add(new LoomThemePreview(LoomThemeCard.GetId(theme.Info), theme.Info.Name ?? string.Empty, theme == _selected, i, info, settings ?? theme.File?.Settings));
            }

            Themes = themes;
            Variants = _selected is { HasVariants: true }
                ? _selected.Items.Select(x => CreateVariant(x, x == _selected.SelectedAccent)).ToList()
                : Array.Empty<ThemeVariant>();

            // At once, so that the variants of one theme are never drawn under another.
            RaisePropertyChanged(string.Empty);

            for (int i = 0; i < _data.Count; i++)
            {
                RefreshGivenWallpaper(i);
            }
        }

        private static ThemeVariant CreateVariant(ThemeSettingsData settings, bool selected)
        {
            var system = settings.Name == ThemeData.SystemThemeId;

            return new ThemeVariant(settings.Name,
                GetName(settings),
                system ? Strings.UseSystemAccentColor : string.Empty,
                system ? "\uE977" : string.Empty,
                ColorEx.UseBlackText([settings.AccentColor]) ? "#000000" : "#ffffff",
                LoomColors.ToHex(settings.AccentColor.ToColor()),
                LoomColors.ToHex(settings.GetOutgoingMessageAccentColor()),
                selected);
        }

        // For screen readers: a seeded variant goes by its emoji, and one made with "+" has no name.
        private static string GetName(ThemeSettingsData settings)
        {
            if (settings.Name == ThemeData.SystemThemeId)
            {
                return Strings.UseSystemAccentColor;
            }

            return ThemeVariantStore.IsCreated(settings.Name) ? Strings.Theme : settings.Name;
        }

        protected override LoomWallpaper GetGivenWallpaper(long key, bool dark)
        {
            if (key < 0 || key >= _data.Count)
            {
                return default;
            }

            var theme = _data[(int)key];
            var background = (theme.SelectedAccent ?? theme.File?.Settings)?.Background;

            // A theme file's wallpaper or pattern has no document when the search for it failed.
            if (background == null || (background.Document == null && background.Type is BackgroundTypeWallpaper or BackgroundTypePattern))
            {
                background = AppearanceSettings.GetDefaultBackground(theme.File?.Parent == TelegramTheme.Dark ? TelegramThemeType.Night : TelegramThemeType.Day);
            }

            return new LoomWallpaper(background, IsThumbnail: true);
        }

        private ThemeData? FindWorn()
        {
            var requested = NightModeService.Current.GetCalculatedTelegramTheme();
            var worn = AppSettings.Appearance.GetWorn(requested);

            if (worn.Kind == ThemeKind.File)
            {
                return _data.FirstOrDefault(x => x.File != null && AppearanceSettings.GetThemeFileId(x.File.Path) == worn.Id);
            }

            var type = AppSettings.Appearance.GetBuiltIn(requested);
            return _data.FirstOrDefault(x => x.File == null && x.Type == type);
        }

        private ThemeData? FindTheme(string id)
        {
            return _data.FirstOrDefault(x => LoomThemeCard.GetId(x.Info) == id);
        }

        private ThemeSettingsData? FindVariant(string id)
        {
            return _selected?.Items.FirstOrDefault(x => x.Name == id);
        }

        #region Themes

        private void SetTheme(string id)
        {
            var theme = FindTheme(id);
            if (theme == null || theme == _selected)
            {
                return;
            }

            _selected = theme;

            if (theme.File != null)
            {
                _themeService.SetTheme(theme.File, true, XamlRoot);
            }
            else
            {
                // Picking a built-in wears the variant it was last worn with.
                if (theme.SelectedAccent == null)
                {
                    var last = AppSettings.Appearance.GetLastVariant(theme.Type);
                    theme.Select(theme.Items.FirstOrDefault(x => x.Name == last) ?? theme.Items.FirstOrDefault());
                }

                Wear(theme);
            }

            AfterNextFrame(ShowSelection);
        }

        private void ShowSelection()
        {
            if (_isShown)
            {
                ShowThemes();
            }
        }

        private void Wear(ThemeData theme)
        {
            if (theme.SelectedAccent is ThemeSettingsData settings)
            {
                AppSettings.Appearance.WearVariant(theme.Type, settings.Name, settings, true);
                NightModeService.Current.Show(theme.RequestedTheme, XamlRoot);

                ThemeData.SendDefaultBackground(ClientService, settings.Background, theme.RequestedTheme == TelegramTheme.Dark);
            }
        }

        private void Menu(string id, double x, double y)
        {
            if (FindTheme(id) is ThemeData theme)
            {
                _actions.CreateMenu(theme.Info).ShowAt(Presenter!.Element, new Point((float)x, (float)y));
            }
        }

        private void NewTheme()
        {
            var requested = NightModeService.Current.GetCalculatedTelegramTheme();
            var existing = _themeService.GetThemes().FirstOrDefault(x => x.Parent == requested);

            if (existing != null)
            {
                _actions.Create(existing);
            }
        }

        #endregion

        #region Variants

        private void SetVariant(string id)
        {
            if (_selected is not ThemeData theme || FindVariant(id) is not ThemeSettingsData settings)
            {
                return;
            }

            if (settings != theme.SelectedAccent)
            {
                theme.Select(settings);

                Wear(theme);
                AfterNextFrame(ShowSelection);
            }
            else if (settings.Name != ThemeData.SystemThemeId)
            {
                Edit(theme, settings, settings.Name);
            }
        }

        // "+": the editor on a copy of the selected variant. The variant itself is created only if
        // the editor saves.
        private void CreateVariant()
        {
            if (_selected is { File: null } theme && (theme.SelectedAccent ?? theme.Items.FirstOrDefault()) is ThemeSettingsData source)
            {
                Edit(theme, source, null);
            }
        }

        // A copy: the editor changes what it is given as you go, and cancelling must leave the card as
        // it was.
        private void Edit(ThemeData theme, ThemeSettingsData settings, string? name)
        {
            ShowPopup(new BackgroundPopup(NavigationService, true), new BackgroundParameters(theme.Type, name, ThemeSettingsStore.Copy(settings)));
        }

        // Reset puts a seeded one back, Delete removes one made with "+".
        private void VariantMenu(string id, double x, double y)
        {
            if (_selected is not ThemeData theme || FindVariant(id) is not ThemeSettingsData settings)
            {
                return;
            }

            var flyout = new MenuFlyout();

            if (theme.CanReset(settings))
            {
                flyout.CreateFlyoutItem(ResetVariant, settings, Strings.Reset, Icons.ArrowReset);
            }

            if (theme.CanDelete(settings))
            {
                flyout.CreateFlyoutItem(DeleteVariant, settings, Strings.Delete, Icons.Delete, destructive: true);
            }

            if (flyout.Items.Count > 0)
            {
                flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
            }
        }

        private async void ResetVariant(ThemeSettingsData settings)
        {
            if (_selected is not ThemeData theme || !theme.CanReset(settings))
            {
                return;
            }

            var confirm = await ShowPopupAsync(Strings.ResetThemeAlert, Strings.ChatResetTheme, Strings.Reset, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var worn = AppSettings.Appearance.GetWorn(theme.RequestedTheme) == ThemeIdentity.Variant(theme.Type, settings.Name);

            AppSettings.Appearance.ResetVariant(theme.Type, settings.Name, theme.GetSeed(settings.Name));
            await theme.RefreshAsync(settings.Name);

            if (worn)
            {
                ShowWorn(theme);
            }

            if (_isShown)
            {
                ShowThemes();
            }
        }

        private async void DeleteVariant(ThemeSettingsData settings)
        {
            if (_selected is not ThemeData theme || !theme.CanDelete(settings))
            {
                return;
            }

            var confirm = await ShowPopupAsync(Strings.DeleteThemeAlert, Strings.DeleteThemeTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var changed = AppSettings.Appearance.DeleteVariant(theme.Type, settings.Name);
            theme.Remove(settings);

            // Its base fell back to the built-in's own variant.
            if (changed)
            {
                ShowWorn(theme);
            }

            if (_isShown)
            {
                ShowThemes();
            }
        }

        // A change to what a base wears that is not a switch: redrawn if on screen, and its background
        // handed to TDLib either way, since TDLib keeps one per base.
        private void ShowWorn(ThemeData theme)
        {
            if (NightModeService.Current.GetCalculatedTelegramTheme() == theme.RequestedTheme)
            {
                NightModeService.Current.Update(updateBackground: false);
            }

            var id = AppSettings.Appearance.GetWorn(theme.RequestedTheme).Id;
            var settings = theme.Items.FirstOrDefault(x => x.Name == id);

            if (settings != null)
            {
                ThemeData.SendDefaultBackground(ClientService, settings.Background, theme.RequestedTheme == TelegramTheme.Dark);
            }
        }

        // The editor saves the variant and wears it before showing the change, and showing it is what
        // raises this: the moment a variant's stored copy can be new. The title bar's switch, automatic
        // night mode and another window change what is worn behind this page too.
        private async void OnChatThemeChanged(object? sender, EventArgs e)
        {
            RefreshLook();

            if (SelectWorn())
            {
                ShowThemes();
            }

            var light = await RefreshWornAsync(TelegramTheme.Light);
            var dark = await RefreshWornAsync(TelegramTheme.Dark);

            if (_isShown && (SelectWorn() || light || dark))
            {
                ShowThemes();
            }
        }

        private bool SelectWorn()
        {
            // Empty until the themes have loaded, which selects by itself.
            if (_data.Count == 0)
            {
                return false;
            }

            var theme = FindWorn();
            var changed = theme != _selected;

            _selected = theme;

            if (theme is { File: null })
            {
                var worn = AppSettings.Appearance.GetWorn(theme.RequestedTheme);
                var settings = theme.Items.FirstOrDefault(x => x.Name == worn.Id);

                if (settings != null && settings != theme.SelectedAccent)
                {
                    theme.Select(settings);
                    changed = true;
                }
            }

            return changed;
        }

        private async Task<bool> RefreshWornAsync(TelegramTheme requested)
        {
            var worn = AppSettings.Appearance.GetWorn(requested);
            var theme = worn.Kind == ThemeKind.Variant
                ? _builtIns?.FirstOrDefault(x => x.Type == worn.Type)
                : null;

            if (theme == null)
            {
                return false;
            }

            return await theme.RefreshAsync(worn.Id);
        }

        #endregion
    }
}
