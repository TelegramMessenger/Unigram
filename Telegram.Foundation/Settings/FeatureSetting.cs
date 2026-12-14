//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Telegram.Foundation.Settings
{
    public enum FeatureSettingsScope
    {
        Global,
        Account
    }

    public interface IFeatureSettingDefinition
    {
        string Key { get; }
        string Category { get; }
        FeatureSettingsScope Scope { get; }
        bool IsExportable { get; }
        Type ValueType { get; }
        bool TryValidateJson(string json, out string error);
    }

    public sealed class FeatureSetting<T> : IFeatureSettingDefinition
        where T : notnull
    {
        private readonly Func<T> _defaultFactory;
        private readonly Func<T, bool>? _validator;
        private readonly JsonTypeInfo<T> _jsonTypeInfo;

        public FeatureSetting(
            string key,
            string category,
            FeatureSettingsScope scope,
            Func<T> defaultFactory,
            JsonTypeInfo<T> jsonTypeInfo,
            bool isExportable = false,
            Func<T, bool>? validator = null)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("A setting key is required.", nameof(key));
            }

            if (string.IsNullOrWhiteSpace(category))
            {
                throw new ArgumentException("A setting category is required.", nameof(category));
            }

            if (scope != FeatureSettingsScope.Global && scope != FeatureSettingsScope.Account)
            {
                throw new ArgumentOutOfRangeException(nameof(scope));
            }

            Key = key;
            Category = category;
            Scope = scope;
            IsExportable = isExportable;
            _defaultFactory = defaultFactory ?? throw new ArgumentNullException(nameof(defaultFactory));
            _jsonTypeInfo = jsonTypeInfo ?? throw new ArgumentNullException(nameof(jsonTypeInfo));
            _validator = validator;
        }

        public string Key { get; }

        public string Category { get; }

        public FeatureSettingsScope Scope { get; }

        public bool IsExportable { get; }

        public Type ValueType => typeof(T);

        public T DefaultValue
        {
            get
            {
                var value = _defaultFactory();
                if (value is null || !IsValid(value))
                {
                    throw new InvalidOperationException($"The default for setting '{Key}' is invalid.");
                }

                return value;
            }
        }

        public bool IsValid(T value) => _validator?.Invoke(value) ?? true;

        public string Serialize(T value) => JsonSerializer.Serialize(value, _jsonTypeInfo);

        public bool TryDeserialize(string json, out T value)
        {
            value = JsonSerializer.Deserialize(json, _jsonTypeInfo)!;
            return value is not null && IsValid(value);
        }

        bool IFeatureSettingDefinition.TryValidateJson(string json, out string error)
        {
            try
            {
                if (TryDeserialize(json, out _))
                {
                    error = string.Empty;
                    return true;
                }

                error = "The value is null or fails its setting validator.";
                return false;
            }
            catch (JsonException exception)
            {
                error = exception.Message;
                return false;
            }
        }
    }

    public interface IFeatureSettingsMigration
    {
        int FromVersion { get; }
        void Migrate(IDictionary<string, string> values);
    }

    public sealed class FeatureSettingsCatalog
    {
        private readonly Dictionary<string, IFeatureSettingDefinition> _definitions;
        private readonly Dictionary<int, IFeatureSettingsMigration> _migrations;

        public FeatureSettingsCatalog(
            IEnumerable<IFeatureSettingDefinition> definitions,
            IEnumerable<IFeatureSettingsMigration> migrations)
        {
            if (definitions is null)
            {
                throw new ArgumentNullException(nameof(definitions));
            }

            if (migrations is null)
            {
                throw new ArgumentNullException(nameof(migrations));
            }

            _definitions = new Dictionary<string, IFeatureSettingDefinition>(StringComparer.Ordinal);
            foreach (var definition in definitions)
            {
                if (definition is null)
                {
                    throw new ArgumentException("A setting definition cannot be null.", nameof(definitions));
                }

                if (_definitions.ContainsKey(definition.Key))
                {
                    throw new ArgumentException($"Duplicate setting key '{definition.Key}'.", nameof(definitions));
                }

                _definitions.Add(definition.Key, definition);
            }

            _migrations = new Dictionary<int, IFeatureSettingsMigration>();
            foreach (var migration in migrations)
            {
                if (migration is null || migration.FromVersion < 0 || _migrations.ContainsKey(migration.FromVersion))
                {
                    throw new ArgumentException("Migrations must have unique, non-negative source versions.", nameof(migrations));
                }

                _migrations.Add(migration.FromVersion, migration);
            }

            for (var version = 0; version < _migrations.Count; version++)
            {
                if (!_migrations.ContainsKey(version))
                {
                    throw new ArgumentException("Migrations must form a continuous sequence starting at version 0.", nameof(migrations));
                }
            }

            CurrentSchemaVersion = _migrations.Count;
        }

        public static FeatureSettingsCatalog Empty { get; } =
            new FeatureSettingsCatalog(Array.Empty<IFeatureSettingDefinition>(), Array.Empty<IFeatureSettingsMigration>());

        public int CurrentSchemaVersion { get; }

        internal IReadOnlyDictionary<string, IFeatureSettingDefinition> Definitions => _definitions;

        internal IFeatureSettingsMigration GetMigration(int fromVersion) => _migrations[fromVersion];

        internal bool TryGetDefinition(string key, out IFeatureSettingDefinition definition) =>
            _definitions.TryGetValue(key, out definition!);
    }
}
