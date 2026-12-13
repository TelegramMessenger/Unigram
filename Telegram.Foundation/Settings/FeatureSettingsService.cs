//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Telegram.Foundation.Logging;

namespace Telegram.Foundation.Settings
{
    public interface IFeatureSettingsStorage
    {
        object SyncRoot { get; }
        string? Read(FeatureSettingsScope scope);
        void Write(FeatureSettingsScope scope, string value);
    }

    public interface IFeatureSettingsService
    {
        T Get<T>(FeatureSetting<T> setting) where T : notnull;
        void Set<T>(FeatureSetting<T> setting, T value) where T : notnull;
        void Reset(FeatureSettingsScope scope, string? category = null);
        string Export(FeatureSettingsScope scope);
        void Import(FeatureSettingsScope scope, string json);
        int GetSchemaVersion(FeatureSettingsScope scope);
    }

    public class FeatureSettingsService : IFeatureSettingsService
    {
        private const int ExportFormatVersion = 1;
        private const int MaximumImportSize = 1024 * 1024;
        private readonly IFeatureSettingsStorage _storage;
        private readonly FeatureSettingsCatalog _catalog;
        private readonly IFoundationLogger _logger;
        private readonly object _syncRoot;

        public FeatureSettingsService(
            IFeatureSettingsStorage storage,
            FeatureSettingsCatalog catalog,
            IFoundationLogger logger)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _syncRoot = _storage.SyncRoot ?? throw new ArgumentException("The storage synchronization root cannot be null.", nameof(storage));
        }

        public T Get<T>(FeatureSetting<T> setting)
            where T : notnull
        {
            EnsureRegistered(setting);

            lock (_syncRoot)
            {
                var document = ReadDocument(setting.Scope);
                if (!document.Values.TryGetValue(setting.Key, out var json))
                {
                    return setting.DefaultValue;
                }

                try
                {
                    if (setting.TryDeserialize(json, out var value))
                    {
                        return value;
                    }
                }
                catch (JsonException exception)
                {
                    Log(
                        FoundationLogLevel.Warning,
                        "feature_settings.invalid_value",
                        ("scope", ScopeName(setting.Scope)),
                        ("key", setting.Key),
                        exception);
                    return setting.DefaultValue;
                }

                Log(
                    FoundationLogLevel.Warning,
                    "feature_settings.invalid_value",
                    ("scope", ScopeName(setting.Scope)),
                    ("key", setting.Key));
                return setting.DefaultValue;
            }
        }

        public void Set<T>(FeatureSetting<T> setting, T value)
            where T : notnull
        {
            EnsureRegistered(setting);
            if (value is null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            if (!setting.IsValid(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), $"Value fails validation for setting '{setting.Key}'.");
            }

            lock (_syncRoot)
            {
                var document = ReadDocument(setting.Scope);
                document.Values[setting.Key] = setting.Serialize(value);
                WriteDocument(setting.Scope, document);
            }
        }

        public void Reset(FeatureSettingsScope scope, string? category = null)
        {
            if (category is not null && string.IsNullOrWhiteSpace(category))
            {
                throw new ArgumentException("Category cannot be empty.", nameof(category));
            }

            lock (_syncRoot)
            {
                var document = ReadDocument(scope);
                var keys = _catalog.Definitions.Values
                    .Where(definition => definition.Scope == scope && (category is null || definition.Category == category))
                    .Select(definition => definition.Key)
                    .ToArray();

                foreach (var key in keys)
                {
                    document.Values.Remove(key);
                }

                WriteDocument(scope, document);
            }
        }

        public string Export(FeatureSettingsScope scope)
        {
            lock (_syncRoot)
            {
                var document = ReadDocument(scope);
                var values = new Dictionary<string, string>(StringComparer.Ordinal);

                foreach (var definition in _catalog.Definitions.Values)
                {
                    if (definition.Scope == scope &&
                        definition.IsExportable &&
                        document.Values.TryGetValue(definition.Key, out var value))
                    {
                        values.Add(definition.Key, value);
                    }
                }

                return JsonSerializer.Serialize(new FeatureSettingsExport
                {
                    FormatVersion = ExportFormatVersion,
                    SchemaVersion = _catalog.CurrentSchemaVersion,
                    Scope = ScopeName(scope),
                    Values = values
                }, FeatureSettingsJsonContext.Default.FeatureSettingsExport);
            }
        }

        public void Import(FeatureSettingsScope scope, string json)
        {
            if (json is null)
            {
                throw new ArgumentNullException(nameof(json));
            }

            if (Encoding.UTF8.GetByteCount(json) > MaximumImportSize)
            {
                throw new InvalidDataException("Settings import exceeds the 1 MiB size limit.");
            }

            FeatureSettingsExport? imported;
            try
            {
                imported = JsonSerializer.Deserialize(json, FeatureSettingsJsonContext.Default.FeatureSettingsExport);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("Settings import is not valid JSON.", exception);
            }

            if (imported is null ||
                imported.FormatVersion != ExportFormatVersion ||
                imported.SchemaVersion < 0 ||
                imported.SchemaVersion > _catalog.CurrentSchemaVersion ||
                imported.Scope != ScopeName(scope) ||
                imported.Values is null)
            {
                throw new InvalidDataException("Settings import has an unsupported format, schema version, or scope.");
            }

            var importedValues = MigrateValues(
                scope,
                imported.Values,
                imported.SchemaVersion,
                out _);
            var validatedValues = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in importedValues)
            {
                if (!_catalog.TryGetDefinition(pair.Key, out var definition) ||
                    definition.Scope != scope ||
                    !definition.IsExportable ||
                    pair.Value is null ||
                    !definition.TryValidateJson(pair.Value, out _))
                {
                    throw new InvalidDataException($"Settings import contains an invalid or non-exportable key '{pair.Key}'.");
                }

                validatedValues.Add(pair.Key, pair.Value);
            }

            lock (_syncRoot)
            {
                var document = ReadDocument(scope);
                foreach (var definition in _catalog.Definitions.Values)
                {
                    if (definition.Scope == scope && definition.IsExportable)
                    {
                        document.Values.Remove(definition.Key);
                    }
                }

                foreach (var pair in validatedValues)
                {
                    document.Values.Add(pair.Key, pair.Value);
                }

                WriteDocument(scope, document);
            }
        }

        public int GetSchemaVersion(FeatureSettingsScope scope)
        {
            lock (_syncRoot)
            {
                return ReadDocument(scope).SchemaVersion;
            }
        }

        private FeatureSettingsDocument ReadDocument(FeatureSettingsScope scope)
        {
            var json = _storage.Read(scope);
            if (json is null)
            {
                return new FeatureSettingsDocument
                {
                    Scope = ScopeName(scope),
                    SchemaVersion = _catalog.CurrentSchemaVersion,
                    Values = new Dictionary<string, string>(StringComparer.Ordinal)
                };
            }

            FeatureSettingsDocument? document;
            try
            {
                document = JsonSerializer.Deserialize(json, FeatureSettingsJsonContext.Default.FeatureSettingsDocument);
            }
            catch (JsonException exception)
            {
                Log(
                    FoundationLogLevel.Error,
                    "feature_settings.document_invalid",
                    ("scope", ScopeName(scope)),
                    exception: exception);
                throw new InvalidDataException($"Stored {ScopeName(scope)} feature settings are invalid.", exception);
            }

            if (document?.Values is null ||
                document.Scope != ScopeName(scope) ||
                document.SchemaVersion < 0 ||
                document.SchemaVersion > _catalog.CurrentSchemaVersion)
            {
                throw new InvalidDataException($"Stored {ScopeName(scope)} feature settings have an unsupported scope or schema version.");
            }

            if (document.SchemaVersion == _catalog.CurrentSchemaVersion)
            {
                return document;
            }

            var originalVersion = document.SchemaVersion;
            document.Values = MigrateValues(scope, document.Values, document.SchemaVersion, out var migratedVersion);
            document.SchemaVersion = migratedVersion;
            WriteDocument(scope, document);
            Log(
                FoundationLogLevel.Information,
                "feature_settings.migrated",
                ("scope", ScopeName(scope)),
                ("from_version", originalVersion.ToString(CultureInfo.InvariantCulture)),
                ("to_version", document.SchemaVersion.ToString(CultureInfo.InvariantCulture)));
            return document;
        }

        private Dictionary<string, string> MigrateValues(
            FeatureSettingsScope scope,
            IDictionary<string, string> values,
            int version,
            out int migratedVersion)
        {
            var migrated = new Dictionary<string, string>(values, StringComparer.Ordinal);
            migratedVersion = version;
            while (migratedVersion < _catalog.CurrentSchemaVersion)
            {
                try
                {
                    _catalog.GetMigration(migratedVersion).Migrate(migrated);
                    migratedVersion++;
                }
                catch (Exception exception)
                {
                    Log(
                        FoundationLogLevel.Error,
                        "feature_settings.migration_failed",
                        ("scope", ScopeName(scope)),
                        ("from_version", migratedVersion.ToString(CultureInfo.InvariantCulture)),
                        ("to_version", (migratedVersion + 1).ToString(CultureInfo.InvariantCulture)),
                        exception);
                    throw;
                }
            }

            return migrated;
        }

        private void WriteDocument(FeatureSettingsScope scope, FeatureSettingsDocument document)
        {
            _storage.Write(scope, JsonSerializer.Serialize(document, FeatureSettingsJsonContext.Default.FeatureSettingsDocument));
        }

        private void EnsureRegistered<T>(FeatureSetting<T> setting)
            where T : notnull
        {
            if (setting is null)
            {
                throw new ArgumentNullException(nameof(setting));
            }

            if (!_catalog.TryGetDefinition(setting.Key, out var registered) || !ReferenceEquals(registered, setting))
            {
                throw new ArgumentException($"Setting '{setting.Key}' is not registered in this catalog.", nameof(setting));
            }
        }

        private void Log(
            FoundationLogLevel level,
            string eventName,
            (string Key, string Value) property,
            Exception? exception = null)
        {
            Log(level, eventName, new[] { property }, exception);
        }

        private void Log(
            FoundationLogLevel level,
            string eventName,
            (string Key, string Value) property1,
            (string Key, string Value) property2,
            Exception? exception = null)
        {
            Log(level, eventName, new[] { property1, property2 }, exception);
        }

        private void Log(
            FoundationLogLevel level,
            string eventName,
            (string Key, string Value) property1,
            (string Key, string Value) property2,
            (string Key, string Value) property3,
            Exception? exception = null)
        {
            Log(level, eventName, new[] { property1, property2, property3 }, exception);
        }

        private void Log(
            FoundationLogLevel level,
            string eventName,
            IReadOnlyList<(string Key, string Value)> properties,
            Exception? exception = null)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in properties)
            {
                fields.Add(property.Key, property.Value);
            }

            _logger.Write(level, eventName, fields, exception);
        }

        private static string ScopeName(FeatureSettingsScope scope) =>
            scope switch
            {
                FeatureSettingsScope.Global => "global",
                FeatureSettingsScope.Account => "account",
                _ => throw new ArgumentOutOfRangeException(nameof(scope))
            };
    }

    internal sealed class FeatureSettingsDocument
    {
        public string Scope { get; set; } = string.Empty;
        public int SchemaVersion { get; set; }
        public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal sealed class FeatureSettingsExport
    {
        public int FormatVersion { get; set; }
        public int SchemaVersion { get; set; }
        public string Scope { get; set; } = string.Empty;
        public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    [System.Text.Json.Serialization.JsonSourceGenerationOptions(
        GenerationMode = System.Text.Json.Serialization.JsonSourceGenerationMode.Metadata)]
    [System.Text.Json.Serialization.JsonSerializable(typeof(FeatureSettingsDocument))]
    [System.Text.Json.Serialization.JsonSerializable(typeof(FeatureSettingsExport))]
    internal partial class FeatureSettingsJsonContext : JsonSerializerContext
    {
    }
}
