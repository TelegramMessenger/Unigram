//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.Services.Settings
{
    public enum NewsLayout
    {
        Compact,
        Expanded
    }

    public partial class NewsSettings : SettingsServiceBase
    {
        public NewsSettings(ISettingsStore container)
            : base(container.GetContainer("News"))
        {

        }

        /// <summary>
        /// Whether Expanded was chosen on this device before the account kept the layout. It is sent
        /// to the account once, then removed.
        /// </summary>
        public bool HasExpandedLayout => GetValueOrDefault("Layout", (int)NewsLayout.Compact) == (int)NewsLayout.Expanded;

        public void RemoveLayout()
        {
            _container.Remove("Layout");
        }

        // The questions in the feed that need no more asking on this device.
        public bool IsArchiveAnswered
        {
            get => GetValueOrDefault("ArchiveAnswered", false);
            set => AddOrUpdateValue("ArchiveAnswered", value);
        }

        public bool AreFoldersAnswered
        {
            get => GetValueOrDefault("FoldersAnswered", false);
            set => AddOrUpdateValue("FoldersAnswered", value);
        }

        public bool IsTranslationAnswered
        {
            get => GetValueOrDefault("TranslationAnswered", false);
            set => AddOrUpdateValue("TranslationAnswered", value);
        }
    }
}
