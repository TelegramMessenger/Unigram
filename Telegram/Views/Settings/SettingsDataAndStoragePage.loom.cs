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
using System.Text;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.Views.Host;
using Windows.Storage.Pickers;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsDataAndStoragePage : LoomHostedPage
    {
        public SettingsDataAndStoragePage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = Strings.DataSettings;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SettingsDataAndStorageView>();
    }

    [LoomPage("SettingsDataAndStoragePage.loom")]
    public sealed partial class SettingsDataAndStorageView : LoomPageBase
    {
        private const long MAX_FILE_SIZE = 1024L * 1024L * 2000L;

        private readonly IStorageService _storageService;

        private string _storageUsage = string.Empty;
        private string _networkUsage = string.Empty;
        private DownloadFolder? _downloadFolder;
        private readonly AutoDownloadOptions[] _autoDownloads;

        public SettingsDataAndStorageView(IClientService clientService, ISettingsService settingsService, IStorageService storageService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _storageService = storageService;
            _autoDownloads = new AutoDownloadOptions[]
            {
                OptionsOf(AutoDownloadType.Photos),
                OptionsOf(AutoDownloadType.Videos),
                OptionsOf(AutoDownloadType.Documents)
            };
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            ClientService.Send(new GetStorageStatisticsFast(), result =>
            {
                if (result is StorageStatisticsFast statistics)
                {
                    BeginOnUIThread(() => SetStorageUsage(FileSizeConverter.Convert(statistics.FilesSize, true)));
                }
            });

            ClientService.Send(new GetNetworkStatistics(false), result =>
            {
                if (result is NetworkStatistics statistics)
                {
                    var sum = statistics.Entries
                        .OfType<NetworkStatisticsEntryFile>()
                        .Sum(x => x.ReceivedBytes + x.SentBytes);

                    BeginOnUIThread(() => SetNetworkUsage(FileSizeConverter.Convert(sum, true)));
                }
            });

            if (IsDownloadFolderEnabled)
            {
                SetDownloadFolder(await _storageService.GetDownloadFolderAsync());
            }
        }

        private string StorageUsage => _storageUsage;

        private string NetworkUsage => _networkUsage;

        private void SetStorageUsage(string value)
        {
            _storageUsage = value;
            RaisePropertyChanged(nameof(StorageUsage));
        }

        private void SetNetworkUsage(string value)
        {
            _networkUsage = value;
            RaisePropertyChanged(nameof(NetworkUsage));
        }

        #region Automatic media download

        private Services.Settings.AutoDownloadSettings AutoDownload => Settings.AutoDownload;

        private bool AutoDownloadDefault => AutoDownload.IsDefault;

        private bool AutoDownloadEnabled
        {
            get => !AutoDownload.Disabled;
            set
            {
                Settings.AutoDownload = AutoDownload.UpdateDisabled(!value);
                RaiseAutoDownload();
            }
        }

        private IReadOnlyList<AutoDownloadOptions> AutoDownloads => _autoDownloads;

        private AutoDownloadOptions OptionsOf(AutoDownloadType type)
        {
            var preferences = AutoDownload;
            var mode = type == AutoDownloadType.Photos
                ? preferences.Photos
                : type == AutoDownloadType.Videos
                ? preferences.Videos
                : preferences.Documents;
            var limit = type == AutoDownloadType.Photos
                ? 0
                : type == AutoDownloadType.Videos
                ? preferences.MaximumVideoSize
                : preferences.MaximumDocumentSize;

            var title = type == AutoDownloadType.Photos
                ? Strings.AutoDownloadPhotos
                : type == AutoDownloadType.Videos
                ? Strings.AutoDownloadVideos
                : Strings.AutoDownloadFiles;
            var icon = type == AutoDownloadType.Photos
                ? nameof(Icons.Image)
                : type == AutoDownloadType.Videos
                ? nameof(Icons.Video)
                : nameof(Icons.Document);

            var size = FileSizeConverter.Convert(limit, true);

            return new AutoDownloadOptions(
                (int)type,
                title,
                icon,
                DescribeAutoDownload(type, mode, limit),
                mode.HasFlag(AutoDownloadMode.WifiContacts),
                mode.HasFlag(AutoDownloadMode.WifiPrivateChats),
                mode.HasFlag(AutoDownloadMode.WifiGroups),
                mode.HasFlag(AutoDownloadMode.WifiChannels),
                PositionOf(limit),
                size,
                preferences.PreloadLargeVideos,
                string.Format(Strings.AutoDownloadPreloadVideoInfo, size));
        }

        public void ToggleAutoDownload(int kind, int chats)
        {
            var preferences = AutoDownload;
            var flag = chats switch
            {
                0 => AutoDownloadMode.WifiContacts,
                1 => AutoDownloadMode.WifiPrivateChats,
                2 => AutoDownloadMode.WifiGroups,
                _ => AutoDownloadMode.WifiChannels
            };

            var type = (AutoDownloadType)kind;
            if (type == AutoDownloadType.Photos)
            {
                Settings.AutoDownload = preferences.UpdatePhotosMode(WifiOnly(preferences.Photos) ^ flag);
            }
            else if (type == AutoDownloadType.Videos)
            {
                Settings.AutoDownload = preferences.UpdateVideosMode(WifiOnly(preferences.Videos) ^ flag, preferences.MaximumVideoSize, preferences.PreloadLargeVideos);
            }
            else
            {
                Settings.AutoDownload = preferences.UpdateDocumentsMode(WifiOnly(preferences.Documents) ^ flag, preferences.MaximumDocumentSize);
            }

            UpdateAutoDownload(type);
        }

        public void SetLimit(int kind, LoomValue position)
        {
            var preferences = AutoDownload;
            var size = SizeAt(position.ToDouble());

            var type = (AutoDownloadType)kind;
            if (type == AutoDownloadType.Videos && size != preferences.MaximumVideoSize)
            {
                Settings.AutoDownload = preferences.UpdateVideosMode(preferences.Videos, size, preferences.PreloadLargeVideos);
                UpdateAutoDownload(type);
            }
            else if (type == AutoDownloadType.Documents && size != preferences.MaximumDocumentSize)
            {
                Settings.AutoDownload = preferences.UpdateDocumentsMode(preferences.Documents, size);
                UpdateAutoDownload(type);
            }
        }

        public void TogglePreload()
        {
            var preferences = AutoDownload;
            Settings.AutoDownload = preferences.UpdateVideosMode(WifiOnly(preferences.Videos), preferences.MaximumVideoSize, !preferences.PreloadLargeVideos);
            UpdateAutoDownload(AutoDownloadType.Videos);
        }

        public async void ResetAutoDownload()
        {
            var confirm = await ShowPopupAsync(Strings.ResetAutomaticMediaDownloadAlert, Strings.AppName, Strings.OK, Strings.Cancel);
            if (confirm == ModalPopupResult.Primary)
            {
                Settings.AutoDownload = Services.Settings.AutoDownloadSettings.Default;
                RaiseAutoDownload();
            }
        }

        // A change from this page keeps only the Wi-Fi flags, the ones it shows.
        private static AutoDownloadMode WifiOnly(AutoDownloadMode mode)
        {
            return mode & (AutoDownloadMode.WifiContacts | AutoDownloadMode.WifiPrivateChats | AutoDownloadMode.WifiGroups | AutoDownloadMode.WifiChannels);
        }

        private void UpdateAutoDownload(AutoDownloadType type)
        {
            _autoDownloads[(int)type] = OptionsOf(type);
            RaisePropertyChanged(nameof(AutoDownloads));
            RaisePropertyChanged(nameof(AutoDownloadDefault));
        }

        private void RaiseAutoDownload()
        {
            UpdateAutoDownload(AutoDownloadType.Photos);
            UpdateAutoDownload(AutoDownloadType.Videos);
            UpdateAutoDownload(AutoDownloadType.Documents);
            RaisePropertyChanged(nameof(AutoDownloadEnabled));
        }

        private sealed record AutoDownloadOptions(int Kind, string Title, string Icon, string Description, bool Contacts, bool PrivateChats, bool Groups, bool Channels, double Position, string Limit, bool Preload, string PreloadInfo);

        private static string DescribeAutoDownload(AutoDownloadType type, AutoDownloadMode mode, long limit)
        {
            int count = 0;
            var builder = new StringBuilder();

            var mask = new int[4]
            {
                mode.HasFlag(AutoDownloadMode.WifiContacts) ? 0 : -1,
                mode.HasFlag(AutoDownloadMode.WifiPrivateChats) ? 1 : -1,
                mode.HasFlag(AutoDownloadMode.WifiGroups) ? 2 : -1,
                mode.HasFlag(AutoDownloadMode.WifiChannels) ? 3 : -1
            };

            for (int a = 0; a < mask.Length; a++)
            {
                if (mask[a] != -1)
                {
                    if (builder.Length != 0)
                    {
                        builder.Append(", ");
                    }
                    switch (a)
                    {
                        case 0:
                            builder.Append(Strings.AutodownloadContacts);
                            break;
                        case 1:
                            builder.Append(Strings.AutoDownloadPm);
                            break;
                        case 2:
                            builder.Append(Strings.AutoDownloadGroups);
                            break;
                        case 3:
                            builder.Append(Strings.AutodownloadChannels);
                            break;
                    }
                    count++;
                }
            }

            if (count == 4)
            {
                builder.Length = 0;

                if (type == AutoDownloadType.Photos)
                {
                    builder.Append(Strings.AutoDownloadOnAllChats);
                }
                else
                {
                    builder.AppendFormat(Strings.AutoDownloadUpToOnAllChats, FileSizeConverter.Convert(limit, true));
                }
            }
            else if (count == 0)
            {
                builder.Append(Strings.AutoDownloadOff);
            }
            else
            {
                if (type == AutoDownloadType.Photos)
                {
                    builder = new StringBuilder(string.Format(Strings.AutoDownloadOnFor, builder.ToString()));
                }
                else
                {
                    builder = new StringBuilder(string.Format(Strings.AutoDownloadOnUpToFor, FileSizeConverter.Convert(limit, true), builder.ToString()));
                }
            }

            return builder.ToString();
        }

        private static double PositionOf(long size)
        {
            var progress = 0.0d;
            size -= 500 * 1024;
            if (size < 524 * 1024)
            {
                progress = Math.Max(0, size / (double)(524 * 1024)) * 0.25f;
            }
            else
            {
                progress += 0.25f;
                size -= 524 * 1024;

                if (size < 1024 * 1024 * 9)
                {
                    progress += Math.Max(0, size / (double)(9 * 1024 * 1024)) * 0.25f;
                }
                else
                {
                    progress += 0.25f;
                    size -= 9 * 1024 * 1024;

                    if (size < 1024 * 1024 * 90)
                    {
                        progress += Math.Max(0, size / (double)(90 * 1024 * 1024)) * 0.25f;
                    }
                    else
                    {
                        progress += 0.25f;
                        size -= 90 * 1024 * 1024;

                        progress += Math.Max(0, size / (double)(MAX_FILE_SIZE - 100 * 1024 * 1024)) * 0.25f;
                    }
                }
            }

            return progress;
        }

        private static long SizeAt(double progress)
        {
            int size = 500 * 1024;
            if (progress <= 0.25f)
            {
                size += (int)(524 * 1024 * (progress / 0.25f));
            }
            else
            {
                progress -= 0.25f;
                size += 524 * 1024;

                if (progress < 0.25f)
                {
                    size += (int)(9 * 1024 * 1024 * (progress / 0.25f));
                }
                else
                {
                    progress -= 0.25f;
                    size += 9 * 1024 * 1024;

                    if (progress <= 0.25f)
                    {
                        size += (int)(90 * 1024 * 1024 * (progress / 0.25f));
                    }
                    else
                    {
                        progress -= 0.25f;
                        size += 90 * 1024 * 1024;

                        size += (int)((MAX_FILE_SIZE - size) * (progress / 0.25f));
                    }
                }
            }

            return size;
        }

        #endregion

        #region Download folder

        private bool HasDownloadFolder => ApiInfo.HasDownloadFolder;

        private bool IsDownloadFolderEnabled => AppSettings.IsDownloadFolderEnabled;

        private string DownloadFolder => _downloadFolder?.DisplayPath ?? string.Empty;

        private void SetDownloadFolder(DownloadFolder? folder)
        {
            _downloadFolder = folder;
            RaisePropertyChanged(nameof(DownloadFolder));
        }

        public async void EnableDownloadFolder(bool value)
        {
            if (AppSettings.IsDownloadFolderEnabled != value)
            {
                AppSettings.IsDownloadFolderEnabled = value;
                RaisePropertyChanged(nameof(IsDownloadFolderEnabled));

                DownloadFolder? folder = null;
                if (value)
                {
                    folder = await _storageService.GetDownloadFolderAsync();
                }

                SetDownloadFolder(folder);
            }
        }

        public async void ChooseDownloadFolder()
        {
            try
            {
                var picker = new FolderPicker();
                picker.SuggestedStartLocation = PickerLocationId.Downloads;
                picker.FileTypeFilter.Add("*");

                var folder = await picker.PickSingleFolderAsync(XamlRoot);
                if (folder != null)
                {
                    if (!AppSettings.IsDownloadFolderEnabled)
                    {
                        AppSettings.IsDownloadFolderEnabled = true;
                        RaisePropertyChanged(nameof(IsDownloadFolderEnabled));
                    }

                    SetDownloadFolder(await _storageService.SetDownloadFolderAsync(folder));
                }
            }
            catch
            {
                SetDownloadFolder(await _storageService.SetDownloadFolderAsync(null));
            }
        }

        #endregion

        private bool IsStreamingEnabled
        {
            get => AppSettings.IsStreamingEnabled;
            set
            {
                AppSettings.IsStreamingEnabled = value;
                RaisePropertyChanged();
            }
        }

        public async void ClearDrafts()
        {
            var confirm = await ShowPopupAsync(Strings.AreYouSureClearDrafts, Strings.AreYouSureClearDraftsTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            await ClientService.SendAsync(new ClearAllDraftMessages(true));
        }

        public void OpenStorage()
        {
            NavigationService.Navigate(typeof(SettingsStoragePage));
        }

        public void OpenStats()
        {
            NavigationService.Navigate(typeof(SettingsNetworkPage));
        }

        public void OpenProxy()
        {
            NavigationService.Navigate(typeof(SettingsProxyPage));
        }
    }
}
