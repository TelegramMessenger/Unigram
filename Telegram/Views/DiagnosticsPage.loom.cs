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
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Composition;
using Telegram.Controls;
using Telegram.Converters;
using Telegram.Native;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.ApplicationModel.Core;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.System.Power;
using Windows.UI.Composition;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views
{
    public sealed partial class DiagnosticsPage : LoomHostedPage
    {
        public DiagnosticsPage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            Title = "Diagnostics";
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<DiagnosticsView>();
    }

    [LoomPage("DiagnosticsPage.loom")]
    public sealed partial class DiagnosticsView : LoomPageBase
    {
        private readonly ObservableCollection<DiagnosticsOption> _options = new();
        private readonly ObservableCollection<DiagnosticsModule> _modules = new();
        private readonly IReadOnlyList<LoomSpan> _logsFooter = LoomMarkdown.Spans("**Warning**: TDLib Logs will contain **private data** if Verbosity Level was ever set to VERBOSE or higher value.\n\nUsing high Verbosity Level will dramatically slow down the app as well.");

        public DiagnosticsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            ReadDeserialization();
            ReadFileUpdates();
            ReadGarbageCollection();
            ReadPowerSaving();

            PowerSavingPolicy.Changed += OnPowerSavingChanged;

            LogCallsSize = await GetSizeAsync("tgcalls.txt");
            LogGroupCallsSize = await GetSizeAsync("tgcalls_group.txt");
            LogSize = await GetSizeAsync("tdlib_log.txt");
            LogOldSize = await GetSizeAsync("tdlib_log.txt.old");
            AppLogSize = await GetSizeAsync(Logger.LogFileName);
            AppLogOldSize = await GetSizeAsync(Logger.OldLogFileName);

            _options.Clear();

            var properties = typeof(IOptionsService).GetProperties();

            foreach (var prop in properties)
            {
                if (string.Equals(prop.Name, "Values", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = prop.GetValue(ClientService.Options);
                if (value != null)
                {
                    _options.Add(Flag(prop.Name, value));
                }
            }

            foreach (var item in ClientService.Options.Values)
            {
                _options.Add(new DiagnosticsOption(item.Key, item.Value switch
                {
                    OptionValueBoolean boolean => boolean.Value ? "true" : "false",
                    OptionValueInteger integer => integer.Value.ToString(),
                    OptionValueString strong => strong.Value,
                    _ => string.Empty
                }));
            }

            _modules.Clear();

            if (Client.Execute(new GetLogTags()) is LogTags tags)
            {
                foreach (var tag in tags.Tags)
                {
                    var level = Client.Execute(new GetLogTagVerbosityLevel(tag)) as LogVerbosityLevel;
                    _modules.Add(new DiagnosticsModule(tag, level?.VerbosityLevel ?? AppSettings.VerbosityLevel));
                }
            }
        }

        private static async Task<string> GetSizeAsync(string fileName)
        {
            var item = await AppPaths.LocalFolder.TryGetItemAsync(fileName);
            if (item is FileItem file)
            {
                var basic = await file.GetBasicPropertiesAsync();
                return FileSizeConverter.Convert((long)basic.Size);
            }

            return FileSizeConverter.Convert(0);
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            // Static event: this outlives the page otherwise.
            PowerSavingPolicy.Changed -= OnPowerSavingChanged;
        }

        private ObservableCollection<DiagnosticsOption> Options => _options;

        private void Write(DiagnosticsOption option, ref OptionRow row)
        {
            row.Name = option.Name;
            row.Value = option.Value;
        }

        private ObservableCollection<DiagnosticsModule> Modules => _modules;

        private void Write(DiagnosticsModule module, ref ModuleRow row)
        {
            row.Name = module.Name;
            row.Verbosity = AppSettings.Diagnostics.GetValueOrDefault(module.Name, -1) + 1;
        }

        private IReadOnlyList<LoomSpan> LogsFooter => _logsFooter;

        private IReadOnlyList<DiagnosticsOption> _powerSaving = Array.Empty<DiagnosticsOption>();
        private IReadOnlyList<DiagnosticsOption> PowerSaving
        {
            get => _powerSaving;
            set => Set(ref _powerSaving, value);
        }

        private void OnPowerSavingChanged(object? sender, EventArgs e)
        {
            BeginOnUIThread(ReadPowerSaving);
        }

        /// <summary>
        /// What the policy reads, what it decided, and what each flag ends up as. A flag that does
        /// not match the setting behind it says so, since that is the question this answers.
        /// </summary>
        private void ReadPowerSaving()
        {
            var items = new List<DiagnosticsOption>
            {
                Flag("Mode", PowerSavingPolicy.Mode),
                Flag("Status", PowerSavingPolicy.Status),
                Flag("IsSupported", PowerSavingPolicy.IsSupported),
                Flag("IsDisabledByPolicy", PowerSavingPolicy.IsDisabledByPolicy),
            };

            // The three inputs UpdatePolicy actually reads, plus the one AreSmoothTransitionsEnabled
            // reads on its own.
            try
            {
                items.Add(Flag("EnergySaverStatus", PowerManager.EnergySaverStatus));
                items.Add(Flag("BatteryStatus", PowerManager.BatteryStatus));
            }
            catch
            {
                items.Add(Flag("EnergySaverStatus", "unavailable"));
            }

            var capabilities = CompositionCapabilities.GetForCurrentView();
            var uiSettings = new UISettings();

            items.Add(Flag("AreEffectsFast", capabilities.AreEffectsFast()));
            items.Add(Flag("AreEffectsSupported", capabilities.AreEffectsSupported()));
            items.Add(Flag("AdvancedEffectsEnabled", uiSettings.AdvancedEffectsEnabled));
            items.Add(Flag("AnimationsEnabled", uiSettings.AnimationsEnabled));

            PowerSaving = items;
        }

        private static DiagnosticsOption Flag(string name, object value)
        {
            return new DiagnosticsOption(name, value is bool boolean ? boolean ? "true" : "false" : value.ToString() ?? string.Empty);
        }

        private bool IsPointerOverEnabled
        {
            get => AppSettings.Stickers.IsPointerOverEnabled;
            set => AppSettings.Stickers.IsPointerOverEnabled = value;
        }

        private bool LegacyScrollBars
        {
            get => AppSettings.Diagnostics.LegacyScrollBars;
            set
            {
                AppSettings.Diagnostics.LegacyScrollBars = value;
                Window?.Theme.UpdateScrolls();
            }
        }

        private bool AllowRightToLeft
        {
            get => AppSettings.Diagnostics.AllowRightToLeft;
            set => AppSettings.Diagnostics.AllowRightToLeft = value;
        }

        private bool EditorMeter
        {
            get => AppSettings.Diagnostics.EditorMeter;
            set => AppSettings.Diagnostics.EditorMeter = value;
        }

        private bool AnalyzerTextLayout
        {
            get => AppSettings.Diagnostics.AnalyzerTextLayout;
            set => AppSettings.Diagnostics.AnalyzerTextLayout = value;
        }

        private bool ShowMemoryUsage
        {
            get => AppSettings.Diagnostics.ShowMemoryUsage;
            set => AppSettings.Diagnostics.ShowMemoryUsage = value;
        }

        private bool HidePhoneNumber
        {
            get => AppSettings.Diagnostics.HidePhoneNumber;
            set => AppSettings.Diagnostics.HidePhoneNumber = value;
        }

        private bool ForceRawAudio
        {
            get => AppSettings.Diagnostics.ForceRawAudio;
            set => AppSettings.Diagnostics.ForceRawAudio = value;
        }

        private bool DisableHardwareVideoEncoding
        {
            get => AppSettings.Diagnostics.DisableHardwareVideoEncoding;
            set => AppSettings.Diagnostics.DisableHardwareVideoEncoding = value;
        }

        private bool EnableWebViewDevTools
        {
            get => AppSettings.Diagnostics.EnableWebViewDevTools;
            set => AppSettings.Diagnostics.EnableWebViewDevTools = value;
        }

        private bool ForceEdgeHtml
        {
            get => AppSettings.Diagnostics.ForceEdgeHtml;
            set => AppSettings.Diagnostics.ForceEdgeHtml = value;
        }

        private bool DisableXamlGcCollect
        {
            get => AppSettings.Diagnostics.DisableXamlGcCollect;
            set => AppSettings.Diagnostics.DisableXamlGcCollect = value;
        }

        private bool DisableMemoryPressure
        {
            get => AppSettings.Diagnostics.DisableMemoryPressure;
            set => AppSettings.Diagnostics.DisableMemoryPressure = value;
        }

        private bool DisablePackageManager
        {
            get => AppSettings.Diagnostics.DisablePackageManager;
            set => AppSettings.Diagnostics.DisablePackageManager = value;
        }

        private bool LayoutCycleTracing
        {
            get => AppSettings.Diagnostics.LayoutCycleTracing;
            set => AppSettings.Diagnostics.LayoutCycleTracing = value;
        }

        private bool ForumTabsDebug
        {
            get => AppSettings.Diagnostics.ForumTabsDebug;
            set => AppSettings.Diagnostics.ForumTabsDebug = value;
        }

        private bool BubbleElevationDebug
        {
            get => AppSettings.Diagnostics.BubbleElevationDebug;
            set => AppSettings.Diagnostics.BubbleElevationDebug = value;
        }

        private bool BubbleRecyclingDebug
        {
            get => AppSettings.Diagnostics.BubbleRecyclingDebug;
            set => AppSettings.Diagnostics.BubbleRecyclingDebug = value;
        }

        private bool BubbleContentRecyclingDebug
        {
            get => AppSettings.Diagnostics.BubbleContentRecyclingDebug;
            set => AppSettings.Diagnostics.BubbleContentRecyclingDebug = value;
        }

        private bool WindowResizeDebug
        {
            get => AppSettings.Diagnostics.WindowResizeDebug;
            set => AppSettings.Diagnostics.WindowResizeDebug = value;
        }

        private bool DeleteFilesDebug
        {
            get => AppSettings.Diagnostics.DeleteFilesDebug;
            set => AppSettings.Diagnostics.DeleteFilesDebug = value;
        }

        private bool AlbumPreloadDebug
        {
            get => AppSettings.Diagnostics.AlbumPreloadDebug;
            set => AppSettings.Diagnostics.AlbumPreloadDebug = value;
        }

        private bool DirectTextDebug
        {
            get => AppSettings.Diagnostics.DirectTextDebug;
            set => AppSettings.Diagnostics.DirectTextDebug = value;
        }

        private bool MeasureDeserialization
        {
            get => AppSettings.Diagnostics.MeasureDeserialization;
            set => AppSettings.Diagnostics.MeasureDeserialization = value;
        }

        private bool PreferIpv6
        {
            get => ClientService.Options.PreferIpv6;
            set => ClientService.Options.PreferIpv6 = value;
        }

        private bool CanUseTestDC => ClientService.AuthorizationState is not AuthorizationStateReady;

        private bool IsDatabaseDisabled => AppSettings.Diagnostics.DisableDatabase;

#if WINUI3
        private bool CanTraceLayoutCycles => true;
#else
        private bool CanTraceLayoutCycles => false;
#endif

        private bool UseTestDC
        {
            get => Settings.UseTestDC;
            set => Settings.UseTestDC = value;
        }

        private string _logCallsSize = string.Empty;
        private string LogCallsSize
        {
            get => _logCallsSize;
            set => Set(ref _logCallsSize, value);
        }

        private string _logGroupCallsSize = string.Empty;
        private string LogGroupCallsSize
        {
            get => _logGroupCallsSize;
            set => Set(ref _logGroupCallsSize, value);
        }

        private string _logSize = string.Empty;
        private string LogSize
        {
            get => _logSize;
            set => Set(ref _logSize, value);
        }

        private string _logOldSize = string.Empty;
        private string LogOldSize
        {
            get => _logOldSize;
            set => Set(ref _logOldSize, value);
        }

        private string _appLogSize = string.Empty;
        private string AppLogSize
        {
            get => _appLogSize;
            set => Set(ref _appLogSize, value);
        }

        private string _appLogOldSize = string.Empty;
        private string AppLogOldSize
        {
            get => _appLogOldSize;
            set => Set(ref _appLogOldSize, value);
        }

        private IReadOnlyList<string> VerbosityTitles { get; } = new[]
        {
            nameof(VerbosityLevel.Assert),
            nameof(VerbosityLevel.Error),
            nameof(VerbosityLevel.Warning),
            nameof(VerbosityLevel.Info),
            nameof(VerbosityLevel.Debug),
            nameof(VerbosityLevel.Verbose),
        };

        private int Verbosity
        {
            get => AppSettings.VerbosityLevel;
            set
            {
                if (value >= 0 && value < VerbosityTitles.Count && AppSettings.VerbosityLevel != value)
                {
                    Client.Execute(new SetLogVerbosityLevel(AppSettings.VerbosityLevel = value));
                }
            }
        }

        private IReadOnlyList<string> ModuleTitles { get; } = new[]
        {
            "Default",
            nameof(VerbosityLevel.Assert),
            nameof(VerbosityLevel.Error),
            nameof(VerbosityLevel.Warning),
            nameof(VerbosityLevel.Info),
            nameof(VerbosityLevel.Debug),
            nameof(VerbosityLevel.Verbose),
        };

        private void SetModuleVerbosity(string name, LoomValue verbosity)
        {
            var index = (int)verbosity.ToDouble();

            for (int i = 0; i < _modules.Count; i++)
            {
                var module = _modules[i];
                if (module.Name == name)
                {
                    AppSettings.Diagnostics.AddOrUpdateValue(name, index - 1);
                    Client.Execute(new SetLogTagVerbosityLevel(name, index > 0 ? index - 1 : module.Default));
                    ModulesRowChanged(i);
                    return;
                }
            }
        }

        private readonly MessageDustEffect[] _messageDustIndexer = new[]
        {
            MessageDustEffect.Disabled,
            MessageDustEffect.Particles,
            MessageDustEffect.Layers,
        };

        private IReadOnlyList<string> MessageDustTitles { get; } = new[]
        {
            nameof(MessageDustEffect.Disabled),
            nameof(MessageDustEffect.Particles),
            nameof(MessageDustEffect.Layers),
        };

        private int MessageDust
        {
            get => Array.IndexOf(_messageDustIndexer, AppSettings.Diagnostics.MessageDust);
            set => AppSettings.Diagnostics.MessageDust = _messageDustIndexer[value];
        }

        private readonly CallIndicatorStyle[] _callIndicatorIndexer = new[]
        {
            CallIndicatorStyle.Lens,
            CallIndicatorStyle.LayeredLens,
        };

        private IReadOnlyList<string> CallIndicatorTitles { get; } = new[]
        {
            "Lens",
            "Lens, layered",
        };

        private int CallIndicator
        {
            get => Array.IndexOf(_callIndicatorIndexer, AppSettings.Diagnostics.CallIndicator);
            set => AppSettings.Diagnostics.CallIndicator = _callIndicatorIndexer[value];
        }

        private void ResetToolTips()
        {
            AppSettings.ToolTip.Reset();
        }

        #region Send logs

        private void SendCalls()
        {
            SendFile("tgcalls.txt", false);
        }

        private void SendGroupCalls()
        {
            SendFile("tgcalls_group.txt", false);
        }

        private void SendLog()
        {
            SendFile("tdlib_log.txt", true);
        }

        // Posted as a plain document, unlike the TDLib log: the verbosity dance that comes with
        // logs only silences TDLib, which does not write this file.
        private void SendAppLog()
        {
            SendFile(Logger.LogFileName, false);
        }

        private void SendAppLogOld()
        {
            SendFile(Logger.OldLogFileName, false);
        }

        // Read when the page is opened rather than bound live: the counters are written on the
        // TDLib thread, and a ticking readout would be a second observer of the thing it measures.
        private string _garbageCollection = string.Empty;
        private string GarbageCollection
        {
            get => _garbageCollection;
            set => Set(ref _garbageCollection, value);
        }

        /// <summary>
        /// What the collector has been doing. Every pause suspends every managed thread, so the
        /// time here is time the UI did not exist; and what survived the last collection is what
        /// the next pause has to walk, which is where a live set shows up.
        /// </summary>
        /// <remarks>
        /// Read when the page is opened rather than ticking: the numbers are cumulative, and one
        /// that moves while being read tells you less than one that does not.
        /// </remarks>
        private void ReadGarbageCollection()
        {
            var builder = new StringBuilder();

            builder.AppendFormat("Collections: {0:N0} gen0, {1:N0} gen1, {2:N0} gen2\n",
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

#if NET9_0_OR_GREATER
            var info = GC.GetGCMemoryInfo();
            var paused = GC.GetTotalPauseDuration();
            var pauses = 0d;

            for (int i = 0; i < info.PauseDurations.Length; i++)
            {
                pauses += info.PauseDurations[i].TotalMilliseconds;
            }

            // Three denominators, because only the last two answer "did anyone see it". Wall clock
            // counts the hours the app sat in the background with nothing rendering and nobody
            // watching, which dilutes every freeze to a rounding error.
            AppendPause(builder, "Paused", paused, TimeSpan.FromSeconds(MonotonicUnixTime.Now - WatchDog.LaunchTime), "since launch");
            AppendPause(builder, null, ActiveTime.Visible.Paused, ActiveTime.Visible.Elapsed, "on screen");
            AppendPause(builder, null, ActiveTime.Focused.Paused, ActiveTime.Focused.Elapsed, "in focus");

            // A forced collection is blocking and covers every generation, which is what XAML asks
            // for through the reference tracker - so gen2 count times this is the whole answer if
            // it comes out near the total above.
            builder.AppendFormat("Last: gen{0}, {1}, {2}, {3:N1} ms\n",
                info.Generation,
                info.Concurrent ? "background" : "blocking",
                info.Compacted ? "compacted" : "swept",
                pauses);

            var gen2 = GC.CollectionCount(2);
            if (gen2 > 0)
            {
                builder.AppendFormat("Per gen2: {0:N0} ms if every one of them stopped the world\n",
                    paused.TotalMilliseconds / gen2);
            }

            builder.AppendLine();
            builder.AppendFormat("Heap: {0:N1} MB, {1:N1} MB fragmented, {2:N1} MB committed\n",
                info.HeapSizeBytes / 1048576d, info.FragmentedBytes / 1048576d, info.TotalCommittedBytes / 1048576d);
            builder.AppendFormat("Allocated: {0:N0} MB since launch\n", GC.GetTotalAllocatedBytes() / 1048576d);
            builder.AppendFormat("Pinned: {0:N0}, awaiting finalization: {1:N0}\n",
                info.PinnedObjectsCount, info.FinalizationPendingCount);

            builder.AppendLine();

            for (int i = 0; i < info.GenerationInfo.Length; i++)
            {
                var generation = info.GenerationInfo[i];

                builder.AppendFormat("{0}: {1:N1} MB -> {2:N1} MB, {3:N1} MB fragmented\n",
                    GenerationName(i),
                    generation.SizeBeforeBytes / 1048576d,
                    generation.SizeAfterBytes / 1048576d,
                    generation.FragmentationAfterBytes / 1048576d);
            }

            builder.AppendFormat("Machine: {0:N0} MB in use of {1:N0} MB",
                info.MemoryLoadBytes / 1048576d, info.TotalAvailableMemoryBytes / 1048576d);
#else
            builder.Append("The rest of it needs a runtime this build does not have.");
#endif

            GarbageCollection = builder.ToString();
        }

        private void RefreshGarbageCollection()
        {
            ReadGarbageCollection();
        }

        private void CopyGarbageCollection()
        {
            MessageHelper.CopyText(XamlRoot, GarbageCollection);
        }

        /// <summary>
        /// One line of "n ms of <paramref name="window"/> <paramref name="of"/> (n%)", padded so
        /// the three of them line up under the one label they share.
        /// </summary>
        private static void AppendPause(StringBuilder builder, string? label, TimeSpan paused, TimeSpan window, string of)
        {
            builder.AppendFormat("{0,-7} {1:N0} ms of {2} {3} ({4:N2}%)\n",
                label != null ? label + ":" : string.Empty,
                paused.TotalMilliseconds,
                Duration(window),
                of,
                window > TimeSpan.Zero ? paused.TotalMilliseconds / window.TotalMilliseconds * 100 : 0);
        }

        private static string Duration(TimeSpan value)
        {
            if (value.TotalHours >= 1)
            {
                return string.Format("{0}h {1:D2}m", (int)value.TotalHours, value.Minutes);
            }
            else if (value.TotalMinutes >= 1)
            {
                return string.Format("{0}m {1:D2}s", value.Minutes, value.Seconds);
            }

            return string.Format("{0:N0}s", value.TotalSeconds);
        }

        private static string GenerationName(int generation)
        {
            return generation switch
            {
                0 => "Gen0",
                1 => "Gen1",
                2 => "Gen2",
                3 => "Large",
                4 => "Pinned",
                _ => "Gen" + generation
            };
        }

        private string _deserialization = string.Empty;
        private string Deserialization
        {
            get => _deserialization;
            set => Set(ref _deserialization, value);
        }

        private void ReadDeserialization()
        {
            var payloads = TdThroughput.Payloads;
            if (payloads == 0)
            {
                Deserialization = TdThroughput.Enabled ? "Nothing yet." : "Off.";
                return;
            }

            var builder = new StringBuilder();

            var megabytes = TdThroughput.Bytes / 1048576d;
            var seconds = TdThroughput.Seconds;

            // Rates are over the parse with file handling taken out, because that is the part the
            // benchmark is comparable to. The total is still what an update costs.
            var handler = TdThroughput.HandlerSeconds;
            var parsing = seconds - handler;

            builder.AppendFormat("Parsed: {0:N0} updates, {1:N1} MB\n", payloads, megabytes);
            builder.AppendFormat("Throughput: {0:N1} MB/s, {1:N1} µs each of {2:N1}\n",
                megabytes / parsing, parsing * 1000000d / payloads, seconds * 1000000d / payloads);
            builder.AppendFormat("File handling: {0:N2}s, {1:N0}% of the parse\n",
                handler, handler * 100 / seconds);

            var checks = TdThroughput.FileChecks;
            if (checks == 0)
            {
                builder.Append("File checks (off-thread): none\n");
            }
            else
            {
                builder.AppendFormat("File checks (off-thread): {0:N0} checks, {1:N2}s, {2:N0} µs each\n",
                    checks, TdThroughput.FileCheckSeconds, TdThroughput.FileCheckSeconds * 1000000d / checks);
            }

            builder.AppendFormat("Share of wall clock: {0:N2}% of {1:N0}s",
                seconds * 100 / TdThroughput.WallSeconds, TdThroughput.WallSeconds);

            Deserialization = builder.ToString();
        }

        private void ResetDeserialization()
        {
            TdThroughput.Reset();
            ReadDeserialization();
        }

        private string _fileUpdates = string.Empty;
        private string FileUpdates
        {
            get => _fileUpdates;
            set => Set(ref _fileUpdates, value);
        }

        private void ReadFileUpdates()
        {
            var publishes = UpdateManager.Publishes;
            if (publishes == 0)
            {
                FileUpdates = "Nothing yet.";
                return;
            }

            var deliveries = UpdateManager.Deliveries;
            var seconds = UpdateManager.WallSeconds;

            var builder = new StringBuilder();

            builder.AppendFormat("Received: {0:N0} updates over {1:N0}s, {2:N1}/s\n", publishes, seconds, publishes / seconds);

            // Under one call per update is the bus doing its job: either nothing on screen is
            // showing the file, or a burst for it collapsed into a single call. What was absorbed
            // is what the old path would have delivered on top, so the two together are the before
            // and after of the same run.
            builder.AppendFormat("Delivered: {0:N0} calls, {1:N2} per update, {2:N0} absorbed, {3:N0} hops",
                deliveries, deliveries / (double)publishes, UpdateManager.Collapsed, UpdateManager.Hops);

            FileUpdates = builder.ToString();
        }

        private void ResetFileUpdates()
        {
            UpdateManager.ResetCounters();
            ReadFileUpdates();
        }

        private void SendLogOld()
        {
            SendFile("tdlib_log.txt.old", true);
        }

        private async void SendFile(string fileName, bool logs)
        {
            var file = await AppPaths.LocalFolder.TryGetItemAsync(fileName) as FileItem;
            if (file != null)
            {
                ChooseChatsConfiguration configuration = logs
                    ? new ChooseChatsConfigurationPostLogs(file.Path)
                    : new ChooseChatsConfigurationPostMessage(new InputMessageDocument(new InputDocument(new InputFileLocal(file.Path), null, true), null));

                await ShowPopupAsync(new ChooseChatsPopup(), configuration);
            }
        }

        #endregion

        private async void VideoInfo()
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            var builder = new StringBuilder();

            foreach (var device in devices)
            {
                builder.AppendLine(string.Format("- {0}:", device.Id));
                builder.AppendLine(string.Format("    name: {0}", device.Name));

                FillVideoCaptureCapabilityFromDeviceProfiles(builder, device.Id);
                await FillVideoCaptureCapabilityFromDeviceWithoutProfiles(builder, device.Id);
            }

            MessageHelper.CopyText(XamlRoot, builder.ToString());

            try
            {
                var file = await AppPaths.LocalFolder.CreateFileAsync("video_info.txt", CreationCollisionOption.ReplaceExisting);

                await FileItemIO.WriteTextAsync(file, builder.ToString());
                await ShowPopupAsync(new ChooseChatsPopup(), new ChooseChatsConfigurationPostMessage(new InputMessageDocument(new InputDocument(new InputFileLocal(file.Path), null, true), null)));
            }
            catch { }
        }

        private static void FillVideoCaptureCapabilityFromDeviceProfiles(StringBuilder builder, string deviceId)
        {
            builder.AppendLine("    video_profiles:");

            foreach (var profile in MediaCapture.FindAllVideoProfiles(deviceId))
            {
                var profile_description_list = profile.SupportedRecordMediaDescription;
                var profile_id = profile.Id;

                foreach (var description in profile_description_list)
                {
                    var width = description.Width;
                    var height = description.Height;
                    var framerate = description.FrameRate;
                    var sub_type = description.Subtype;

                    builder.AppendLine(string.Format("    - size: {0}x{1}, fps: {2}, subtype: {3}", width, height, framerate, sub_type));
                }
            }
        }

        private static async Task FillVideoCaptureCapabilityFromDeviceWithoutProfiles(StringBuilder builder, string deviceId)
        {
            var settings = new MediaCaptureInitializationSettings();
            settings.VideoDeviceId = deviceId;
            settings.StreamingCaptureMode = StreamingCaptureMode.AudioAndVideo;
            settings.MemoryPreference = MediaCaptureMemoryPreference.Cpu;

            builder.AppendLine("    video_properties:");

            var mediaCapture = new MediaCapture();
            await mediaCapture.InitializeAsync(settings);

            var availableProperties = mediaCapture.VideoDeviceController.GetAvailableMediaStreamProperties(MediaStreamType.VideoRecord);

            foreach (var profile in availableProperties.OfType<VideoEncodingProperties>())
            {
                var width = profile.Width;
                var height = profile.Height;
                var framerate = (profile.FrameRate.Denominator != 0) ? profile.FrameRate.Numerator / profile.FrameRate.Denominator : 0;
                var sub_type = profile.Subtype;

                builder.AppendLine(string.Format("    - size: {0}x{1}, fps: {2}, subtype: {3}", width, height, framerate, sub_type));
            }
        }

        private async void DisableDatabase()
        {
            if (AppSettings.Diagnostics.DisableDatabase)
            {
                AppSettings.Diagnostics.DisableDatabase = false;
            }
            else
            {
                var confirm = await ShowPopupAsync("If you disable the messages database some **features** might **stop to work** as expected, **secret chats** will become **inaccessible** and app won't recognize downloaded files after download.\r\n\r\nAre you sure you want to proceed? You can re-enable messages database anytime from here.", Strings.Warning, Strings.OK, Strings.Cancel);
                if (confirm == ModalPopupResult.Primary)
                {
                    AppSettings.Diagnostics.DisableDatabase = true;
                }
                else
                {
                    return;
                }
            }

#if WINUI3
            await Telegram.Compat.AppModel.RequestRestartAsync(string.Empty);
#else
            await CoreApplication.RequestRestartAsync(string.Empty);
#endif
        }

        // Thrown from a XAML event, so that it reaches the app's handler of unhandled exceptions: one thrown
        // while the page calls the app ends the process.
        private void GenerateException()
        {
            var timer = new DispatcherTimer();
            timer.Tick += OnGenerateException;
            timer.Start();
        }

        private void OnGenerateException(object? sender, object e)
        {
            (sender as DispatcherTimer)?.Stop();
            ElementCompositionPreview.GetElementVisual(null);
        }

        private void Crash()
        {
            NativeUtils.Crash();
        }

        private void CrashLibrary()
        {
            Client.Execute(new AddLogMessage(0, "This should produce a stack trace"));
        }

        private void CopyAnonymousId()
        {
            MessageHelper.CopyText(XamlRoot, AppSettings.AnonymousUserId);
        }
    }

    public enum VerbosityLevel
    {
        Assert = 0,
        Error = 1,
        Warning = 2,
        Info = 3,
        Debug = 4,
        Verbose = 5
    }

    public sealed record DiagnosticsOption(string Name, string Value);

    public sealed record DiagnosticsModule(string Name, int Default);
}
