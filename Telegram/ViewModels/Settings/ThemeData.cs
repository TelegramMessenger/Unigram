//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;

namespace Telegram.ViewModels.Settings
{
    // A base theme with its variants, or a theme file, as the themes page lists it.
    public class ThemeData
    {
        private readonly IClientService _clientService;

        private ThemeData(IClientService clientService, TelegramThemeType type, List<ThemeSettingsData> items)
        {
            _clientService = clientService;

            Type = type;
            Info = ThemeAccentInfo.IsAccent(type) ? ThemeAccentInfo.FromSettings(RequestedTheme, AppearanceSettings.GetHouse(type)) : new ThemeBundledInfo { Name = Strings.ThemeClassic, Parent = TelegramTheme.Light };
            Items = items;
        }

        public ThemeData(IClientService clientService, ThemeCustomInfo file)
        {
            _clientService = clientService;

            Type = TelegramThemeType.Custom;
            Info = file;
            Items = new List<ThemeSettingsData>();
        }

        /// <summary>
        /// The theme file this stands for, or null for a built-in.
        /// </summary>
        public ThemeCustomInfo File => Info as ThemeCustomInfo;

        public bool HasVariants => File == null;

        public TelegramThemeType Type { get; }

        public TelegramTheme RequestedTheme => File?.Parent ?? AppearanceSettings.GetBase(Type);

        public ThemeInfoBase Info { get; }

        public List<ThemeSettingsData> Items { get; }

        public ThemeSettingsData SelectedAccent { get; private set; }

        /// <summary>
        /// Moves the selection without wearing anything.
        /// </summary>
        public void Select(ThemeSettingsData value)
        {
            SelectedAccent = value;
        }

        // What each seeded variant starts as, and what Reset puts back.
        private Dictionary<string, ThemeSettings> _seeds;

        // The stored copy each card was drawn from: the store replaces the instance on every save,
        // so a different one is a change, and an unchanged card is never reloaded.
        private Dictionary<string, ThemeSettings> _sources;

        /// <summary>
        /// Whether a seeded variant was changed. Having a stored copy is not enough: wearing one
        /// stores it, because a window is themed before TDLib connects.
        /// </summary>
        public bool CanReset(ThemeSettingsData item)
        {
            // Not editable, so there is nothing to put back.
            if (item.Name == SystemThemeId)
            {
                return false;
            }

            var stored = AppSettings.Appearance.Variants.Get(Type, item.Name);
            return stored != null && GetSeed(item.Name) is ThemeSettings seed && !IsClean(stored, seed);
        }

        // Against what the store keeps, not what a card holds: BaseTheme is the variant's own by
        // construction, the background is only its link, and the bundled one is stored as none.
        private static bool IsClean(ThemeSettings stored, ThemeSettings seed)
        {
            return stored.AccentColor == seed.AccentColor
                && stored.HasOutgoingMessageAccentColor == seed.HasOutgoingMessageAccentColor
                && (!stored.HasOutgoingMessageAccentColor || stored.OutgoingMessageAccentColor == seed.OutgoingMessageAccentColor)
                && stored.AnimateOutgoingMessageFill == seed.AnimateOutgoingMessageFill
                && stored.OutgoingMessageFill.AreTheSame(seed.OutgoingMessageFill)
                && GetLink(stored.Background) == GetLink(seed.Background);
        }

        private static string GetLink(Background background)
        {
            return background == null || ThemeSettingsStore.IsBundledBackground(background)
                ? null
                : TdBackground.GetBackgroundLink(background.Name, background.Type);
        }

        public bool CanDelete(ThemeSettingsData item)
        {
            return ThemeVariantStore.IsCreated(item.Name);
        }

        public ThemeSettings GetSeed(string id)
        {
            // Not the one from when the page opened: the system accent may have changed since.
            if (id == SystemThemeId)
            {
                return AppearanceSettings.GetSystemVariant(Type, AppearanceSettings.GetDefaultBackground(Type));
            }

            return _seeds != null && _seeds.TryGetValue(id, out ThemeSettings seed) ? seed : null;
        }

        /// <summary>
        /// Redraws one variant's card if its stored copy changed, adding it if it is new. False when
        /// nothing changed.
        /// </summary>
        public async Task<bool> RefreshAsync(string id)
        {
            if (_sources == null)
            {
                return false;
            }

            var stored = AppSettings.Appearance.Variants.Get(Type, id);
            if (_sources.TryGetValue(id, out ThemeSettings source) && source == stored)
            {
                return false;
            }

            _sources[id] = stored;

            // Wearing a variant for the first time stores what its card already shows.
            var current = IndexOf(id);
            if (current >= 0 && stored != null && IsClean(stored, Items[current]))
            {
                return false;
            }

            var data = await LoadVariant(_clientService, Type, ThemeSettingsStore.ToBuiltInTheme(Type), id, GetSeed(id));
            if (data == null)
            {
                return false;
            }

            // Changed again, or deleted, while its background was searched for.
            if (!_sources.TryGetValue(id, out source) || source != stored)
            {
                return false;
            }

            var index = IndexOf(id);
            if (index < 0)
            {
                Items.Add(data);
            }
            else
            {
                var selected = Items[index] == SelectedAccent;
                Items[index] = data;

                if (!selected)
                {
                    return true;
                }
            }

            // The selection follows the card it was on, or moves to a new one being worn.
            if (index >= 0 || AppSettings.Appearance.GetLastVariant(Type) == id)
            {
                Select(data);
            }

            return true;
        }

        public void Remove(ThemeSettingsData item)
        {
            _sources?.Remove(item.Name);
            Items.Remove(item);

            if (item == SelectedAccent)
            {
                var variant = AppSettings.Appearance.GetLastVariant(Type);
                Select(Items.FirstOrDefault(x => x.Name == variant) ?? Items.FirstOrDefault());
            }
        }

        private int IndexOf(string id)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].Name == id)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// A built-in with all of its variants loaded, so nothing reads a list still filling up.
        /// </summary>
        public static async Task<ThemeData> CreateAsync(IClientService clientService, TelegramThemeType type)
        {
            var baseTheme = ThemeSettingsStore.ToBuiltInTheme(type);
            var light = type is TelegramThemeType.Classic or TelegramThemeType.Day;

            // Seeded variants first, each falling back to what it was seeded from until it has a
            // copy of its own; then the ones made with "+", which always have one.
            var seeds = new Dictionary<string, ThemeSettings>
            {
                [DefaultThemeId] = AppearanceSettings.GetHouse(type),
                [SystemThemeId] = AppearanceSettings.GetSystemVariant(type, AppearanceSettings.GetDefaultBackground(type))
            };

            var ids = new List<string> { DefaultThemeId, SystemThemeId };

            foreach (var theme in clientService.ChatThemes)
            {
                seeds[theme.Name] = light ? theme.LightSettings : theme.DarkSettings;
                ids.Add(theme.Name);
            }

            ids.AddRange(AppSettings.Appearance.Variants.GetCreated(type));

            // Side by side - each may wait on a background search - and kept in this order.
            var tasks = new Task<ThemeSettingsData>[ids.Count];
            var sources = new Dictionary<string, ThemeSettings>(ids.Count);

            for (int i = 0; i < ids.Count; i++)
            {
                seeds.TryGetValue(ids[i], out ThemeSettings seed);

                tasks[i] = LoadVariant(clientService, type, baseTheme, ids[i], seed);
                sources[ids[i]] = AppSettings.Appearance.Variants.Get(type, ids[i]);
            }

            var loaded = await Task.WhenAll(tasks);
            var data = new ThemeData(clientService, type, loaded.Where(x => x != null).ToList())
            {
                _seeds = seeds,
                _sources = sources
            };

            // The one picking this built-in would wear, whether or not it is worn right now.
            var variant = AppSettings.Appearance.GetLastVariant(type);
            data.SelectedAccent = data.Items.FirstOrDefault(x => x.Name == variant) ?? data.Items.FirstOrDefault();

            return data;

            //var backgrounds = await clientService.SendAsync(new GetInstalledBackgrounds(dark)) as Backgrounds;
            //var template = backgrounds.BackgroundsValue.FirstOrDefault(x => x.Type is BackgroundTypeFill { Fill: BackgroundFillFreeformGradient });

            //foreach (var accent in _defaultAccents[type])
            //{
            //    var color = accent.ToValue();
            //    var settings = new ThemeSettings(baseTheme, color, null, null, false, false, color);
            //    var baseColor = ColorEx.FromHex(dark ? 0xFF6C7FA6 : 0xFFDBDDBB);

            //    var colorizer = ThemeColorizer.FromTheme(type, baseColor, accent);
            //    var gradient1 = colorizer.Colorize(ColorEx.FromHex(dark ? 0xFF6C7FA6 : 0xFFDBDDBB)).ToValue();
            //    var gradient2 = colorizer.Colorize(ColorEx.FromHex(dark ? 0xFF2E344B : 0xFF6BA587)).ToValue();
            //    var gradient3 = colorizer.Colorize(ColorEx.FromHex(dark ? 0xFF7874A7 : 0xFFD5D88D)).ToValue();
            //    var gradient4 = colorizer.Colorize(ColorEx.FromHex(dark ? 0xFF333258 : 0xFF88B884)).ToValue();

            //    var freeform = new[] { gradient1, gradient2, gradient3, gradient4 };
            //    //settings.Background = new Background(0, true, dark, string.Empty,
            //    //    new Document(string.Empty, "application/x-tgwallpattern", null, null, TdExtensions.GetLocalFile("Assets\\Background.tgv", "Background")),
            //    //    new BackgroundTypePattern(new BackgroundFillFreeformGradient(freeform), dark ? 100 : 50, dark, false));
            //    settings.Background = new Background(0, true, dark, string.Empty, null, new BackgroundTypeFill(new BackgroundFillFreeformGradient(freeform)));

            //    Items.Add(settings);
            //}
        }

        public const string DefaultThemeId = "\U0001F3E0";
        public const string CustomThemeId = "\U0001F3A8";

        // Not an emoji, so no chat theme can share it, and no "+" either, so it is never a created one.
        public const string SystemThemeId = "system";

        private static Task<ThemeSettingsData> LoadVariant(IClientService clientService, TelegramThemeType type, BuiltInTheme baseTheme, string id, ThemeSettings seed)
        {
            return LoadThemeSettings(clientService, baseTheme, id, AppSettings.Appearance.Variants.Get(type, id), seed);
        }

        /// <summary>
        /// Hands TDLib the background of a theme being switched to. <paramref name="background"/>
        /// must come through <see cref="LoadThemeSettings(IClientService, BuiltInTheme, string, ThemeSettings, ThemeSettings)"/>:
        /// a stored one has no document.
        /// </summary>
        /// <remarks>
        /// No pending marker: the background is already the theme's own, so the update it produces
        /// has nothing to write.
        /// </remarks>
        public static void SendDefaultBackground(IClientService clientService, Background background, bool forDarkTheme)
        {
            if (background != null && background.Id != 0)
            {
                var input = background.Document != null
                    ? new InputBackgroundRemote(background.Id)
                    : null;

                clientService.Send(new SetDefaultBackground(input, background.Type, forDarkTheme));
            }
            else
            {
                clientService.Send(new DeleteDefaultBackground(forDarkTheme));
            }
        }

        /// <summary>
        /// Stored settings made drawable: the store keeps a wallpaper or pattern as its link alone,
        /// so the document is searched for unless <paramref name="target"/> already has it.
        /// </summary>
        public static async Task<ThemeSettingsData> LoadThemeSettings(IClientService clientService, BuiltInTheme baseTheme, string name, ThemeSettings settings, ThemeSettings target)
        {
            var source = settings ?? target;
            if (source == null)
            {
                return null;
            }

            var background = source.Background;

            // Only a stored one needs resolving: a target came from TDLib with its document.
            if (settings != null && background is { Type: BackgroundTypeWallpaper or BackgroundTypePattern })
            {
                if (background.AreTheSame(target?.Background))
                {
                    background = target.Background;
                }
                else
                {
                    var response = await clientService.SendAsync(new SearchBackground(background.Name));
                    if (response is Background resolved)
                    {
                        // A theme file's header keeps only the link, so its id is the search's: without one
                        // the background could only ever be sent as a delete.
                        var id = background.Id != 0 ? background.Id : resolved.Id;
                        background = new Background(id, background.IsDefault, background.IsDark, background.Name, resolved.Document, background.Type);
                    }
                }
            }

            // Never null, so every card can be drawn and switched to. Only on the copy this returns:
            // a stored copy without a background is what lets the next updateDefaultBackground be
            // adopted, so the default must not reach it.
            background ??= AppearanceSettings.GetDefaultBackground(ThemeSettingsStore.ToThemeType(baseTheme, TelegramTheme.Light /* TODO */));

            return new ThemeSettingsData(name, baseTheme, source.AccentColor, background, source.OutgoingMessageFill, source.AnimateOutgoingMessageFill, source.HasOutgoingMessageAccentColor, source.OutgoingMessageAccentColor);
        }
    }

    public class ThemeSettingsData : ThemeSettings
    {
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Describes theme settings
        /// </summary>
        /// <param name="baseTheme">Base theme for this theme</param>
        /// <param name="accentColor">Theme accent color in ARGB format</param>
        /// <param name="background">The background to be used in chats; may be null</param>
        /// <param name="outgoingMessageFill">The fill to be used as a background for outgoing messages; may be null if the fill from the base theme must be used instead</param>
        /// <param name="animateOutgoingMessageFill">If true, the freeform gradient fill needs to be animated on every sent message</param>
        /// <param name="hasOutgoingMessageAccentColor">True, if there is chosen accent color for outgoing messages; otherwise, the color must be deduced from other theme settings</param>
        /// <param name="outgoingMessageAccentColor">Accent color of outgoing messages in ARGB format; must be ignored if has_outgoing_message_accent_color is false</param>
        public ThemeSettingsData(string name, BuiltInTheme baseTheme, int accentColor, Background? background, BackgroundFill? outgoingMessageFill, bool animateOutgoingMessageFill, bool hasOutgoingMessageAccentColor, int outgoingMessageAccentColor)
        {
            Name = name;
            BaseTheme = baseTheme;
            AccentColor = accentColor;
            Background = background;
            OutgoingMessageFill = outgoingMessageFill;
            AnimateOutgoingMessageFill = animateOutgoingMessageFill;
            HasOutgoingMessageAccentColor = hasOutgoingMessageAccentColor;
            OutgoingMessageAccentColor = outgoingMessageAccentColor;
        }
    }
}
