//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Foundation.History;
using Telegram.Foundation.Logging;
using Telegram.Foundation.Settings;
using Telegram.Services.Settings;

namespace Telegram.Services
{
    public sealed class FeatureSettingsService : Telegram.Foundation.Settings.FeatureSettingsService
    {
        public FeatureSettingsService(ISettingsService settings)
            : base(
                new SettingsStoreFeatureSettingsStorage(settings.Session),
                FeatureSettingsCatalog.Empty,
                FeatureInfrastructureLogger.Instance)
        {
        }
    }

    public interface IHistoryDatabaseService
    {
        Task<int> GetSchemaVersionAsync();
        Task<string> CheckIntegrityAsync();
        Task<int> PurgeExpiredIndexEntriesAsync(DateTimeOffset utcNow);
    }

    public sealed class HistoryDatabaseService : IHistoryDatabaseService
    {
        private readonly string _path;

        public HistoryDatabaseService(ISettingsService settings)
        {
            _path = HistoryDatabase.GetAccountDatabasePath(AppPaths.LocalPath, settings.Session);
        }

        public Task<int> GetSchemaVersionAsync() =>
            RunAsync(database => database.SchemaVersion);

        public Task<string> CheckIntegrityAsync() =>
            RunAsync(database => database.CheckIntegrity());

        public Task<int> PurgeExpiredIndexEntriesAsync(DateTimeOffset utcNow) =>
            RunAsync(database => database.DeleteExpiredRecordIndexes(utcNow));

        private Task<T> RunAsync<T>(Func<HistoryDatabase, T> operation)
        {
            return Task.Run(() =>
            {
                SqliteProviderInitializer.Initialize();
                using var database = HistoryDatabase.Open(_path, FeatureInfrastructureLogger.Instance);
                return operation(database);
            });
        }
    }

    internal sealed class SettingsStoreFeatureSettingsStorage : IFeatureSettingsStorage
    {
        private const string DocumentKey = "Document";
        private static readonly object Lock = new object();
        private readonly ISettingsStore _global;
        private readonly ISettingsStore _account;

        public SettingsStoreFeatureSettingsStorage(int session)
        {
            _global = SettingsStore.Local.GetContainer("AdvancedFeatures");
            _account = SettingsStore.Local.GetContainer(session.ToString(CultureInfo.InvariantCulture))
                .GetContainer("AdvancedFeatures");
        }

        public object SyncRoot => Lock;

        public string Read(FeatureSettingsScope scope)
        {
            var container = GetContainer(scope);
            return container.TryGet(DocumentKey, out string value) ? value : null;
        }

        public void Write(FeatureSettingsScope scope, string value)
        {
            GetContainer(scope).SetValue(DocumentKey, value);
        }

        private ISettingsStore GetContainer(FeatureSettingsScope scope) =>
            scope switch
            {
                FeatureSettingsScope.Global => _global,
                FeatureSettingsScope.Account => _account,
                _ => throw new ArgumentOutOfRangeException(nameof(scope))
            };
    }

    internal sealed class FeatureInfrastructureLogger : IFoundationLogger
    {
        public static FeatureInfrastructureLogger Instance { get; } = new FeatureInfrastructureLogger();

        private FeatureInfrastructureLogger()
        {
        }

        public void Write(
            FoundationLogLevel level,
            string eventName,
            IReadOnlyDictionary<string, string> properties,
            Exception exception = null)
        {
            var message = new StringBuilder("event=").Append(eventName);
            foreach (var property in properties)
            {
                message.Append(' ')
                    .Append(property.Key)
                    .Append('=')
                    .Append(Uri.EscapeDataString(property.Value));
            }

            var text = message.ToString();
            if (exception is not null)
            {
                Logger.Error(text, exception);
                return;
            }

            switch (level)
            {
                case FoundationLogLevel.Information:
                    Logger.Info(text);
                    break;
                case FoundationLogLevel.Warning:
                    Logger.Warning(text);
                    break;
                case FoundationLogLevel.Error:
                    Logger.Error(text);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(level));
            }
        }
    }
}
