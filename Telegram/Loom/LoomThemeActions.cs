//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.Views.Host;
using Telegram.Views.Popups;
using Windows.Storage;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views
{
    // The menu of a theme's card and what its items do, for the pages that list themes.
    public sealed class LoomThemeActions
    {
        private readonly LoomPageBase _page;
        private readonly IThemeService _themeService;
        private readonly Func<Task> _changed;

        // changed runs after the themes, or the one worn, may have changed.
        public LoomThemeActions(LoomPageBase page, IThemeService themeService, Func<Task> changed)
        {
            _page = page;
            _themeService = themeService;
            _changed = changed;
        }

        public MenuFlyout CreateMenu(ThemeInfoBase theme)
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Create, theme, Strings.CreateNewThemeMenu, Icons.Color);

            if (theme is ThemeCustomInfo custom)
            {
                flyout.CreateFlyoutSeparator();
                flyout.CreateFlyoutItem(Share, custom, Strings.ShareFile, Icons.Share);
                flyout.CreateFlyoutItem(Edit, custom, Strings.Edit, Icons.Edit);
                flyout.CreateFlyoutItem(Delete, custom, Strings.Delete, Icons.Delete, destructive: true);
            }

            return flyout;
        }

        public async void Create(ThemeInfoBase theme)
        {
            if (theme is ThemeCustomInfo custom)
            {
                theme = Read(custom);
            }

            // A built-in copies what picking it would wear; bundled Classic has nothing to copy.
            ThemeSettings? settings = null;
            if (theme is ThemeAccentInfo { Type: not TelegramThemeType.Custom } accent)
            {
                settings = AppSettings.Appearance.Variants.Get(accent.Type, AppSettings.Appearance.GetLastVariant(accent.Type))
                    ?? AppearanceSettings.GetHouse(accent.Type);
            }

            await _themeService.CreateThemeAsync(_page.NavigationService, theme, settings);
            await _changed();
        }

        private void Share(ThemeCustomInfo theme)
        {
            _page.ShowPopup(new ChooseChatsPopup(), new ChooseChatsConfigurationPostMessage(new InputMessageDocument(new InputDocument(new InputFileLocal(theme.Path), null, false), null)));
        }

        private async void Edit(ThemeCustomInfo theme)
        {
            // Put on screen even by a page that only configures its base, or the editor would show
            // none of the changes.
            _themeService.SetTheme(theme, true, _page.XamlRoot);
            await _changed();

            if (_page.XamlRoot is { } xamlRoot && xamlRoot.TryGetContent(out RootWindow root))
            {
                root.ShowEditor(Read(theme));
            }
        }

        // The editor writes the file and not the card's copy: opened again on the copy, its next save
        // would undo the ones before.
        private static ThemeCustomInfo Read(ThemeCustomInfo theme)
        {
            return ThemeCustomInfo.FromFile(theme.Path) ?? theme;
        }

        private async void Delete(ThemeCustomInfo theme)
        {
            var confirm = await _page.ShowPopupAsync(Strings.DeleteThemeAlert, Strings.DeleteThemeTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            try
            {
                var file = await FileItem.GetFileFromPathAsync(theme.Path);
                await file.DeleteAsync();
            }
            catch
            {
                // Already gone, or in use: the page lists what is there.
            }

            // Its base fell back to the built-in's own variant.
            if (AppSettings.Appearance.DeleteThemeFile(theme.Path))
            {
                if (NightModeService.Current.GetCalculatedTelegramTheme() == theme.Parent)
                {
                    NightModeService.Current.Update(updateBackground: false);
                }

                _themeService.SendDefaultBackground(theme.Parent);
            }

            await _changed();
        }

        // A built-in is worn whichever of its variants is on; a theme file only as itself.
        public static bool IsWorn(ThemeInfoBase theme)
        {
            if (theme is ThemeCustomInfo custom)
            {
                return AppSettings.Appearance.GetWorn(theme.Parent) == ThemeIdentity.File(AppearanceSettings.GetThemeFileId(custom.Path));
            }
            else if (theme is ThemeAccentInfo accent)
            {
                return AppSettings.Appearance.GetBuiltIn(theme.Parent) == accent.Type;
            }

            return AppSettings.Appearance.GetBuiltIn(theme.Parent) == (theme.Parent == TelegramTheme.Light ? TelegramThemeType.Classic : TelegramThemeType.Night);
        }
    }
}
