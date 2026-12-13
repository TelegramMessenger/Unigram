//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Telegram.Foundation.Logging;
using Telegram.Foundation.Settings;
using Xunit;

namespace Telegram.Foundation.Tests.Settings;

public sealed class FeatureSettingsServiceTests
{
    private static readonly JsonTypeInfo<bool> BoolTypeInfo =
        (JsonTypeInfo<bool>)TestJsonContext.Default.GetTypeInfo(typeof(bool))!;

    private static readonly JsonTypeInfo<string> StringTypeInfo =
        (JsonTypeInfo<string>)TestJsonContext.Default.GetTypeInfo(typeof(string))!;

    private static readonly FeatureSetting<bool> GhostEnabled =
        new("privacy.ghost.enabled", "privacy", FeatureSettingsScope.Account, () => false, BoolTypeInfo, isExportable: true);

    private static readonly FeatureSetting<string> PrivateToken =
        new("private.token", "privacy", FeatureSettingsScope.Account, () => "default", StringTypeInfo, isExportable: false);

    private static readonly FeatureSetting<string> Theme =
        new("appearance.theme", "appearance", FeatureSettingsScope.Global, () => "system", StringTypeInfo, isExportable: true);

    [Fact]
    public void SettingsAreIsolatedByAccountWhileGlobalValuesAreShared()
    {
        var backend = new SharedSettingsBackend();
        var catalog = CreateCatalog();
        var accountOne = CreateService(backend, 1, catalog);
        var accountTwo = CreateService(backend, 2, catalog);

        accountOne.Set(GhostEnabled, true);
        accountOne.Set(Theme, "dark");

        Assert.True(accountOne.Get(GhostEnabled));
        Assert.False(accountTwo.Get(GhostEnabled));
        Assert.Equal("dark", accountTwo.Get(Theme));

        accountTwo.Set(GhostEnabled, false);
        Assert.False(accountTwo.Get(GhostEnabled));
        Assert.True(accountOne.Get(GhostEnabled));
    }

    [Fact]
    public void ExportImportIncludesOnlyExplicitlyExportableSettings()
    {
        var sourceBackend = new SharedSettingsBackend();
        var catalog = CreateCatalog();
        var source = CreateService(sourceBackend, 1, catalog);
        source.Set(GhostEnabled, true);
        source.Set(PrivateToken, "local-only");

        var exported = source.Export(FeatureSettingsScope.Account);
        Assert.Contains(GhostEnabled.Key, exported);
        Assert.DoesNotContain(PrivateToken.Key, exported);
        Assert.DoesNotContain("local-only", exported);

        var destination = CreateService(new SharedSettingsBackend(), 2, catalog);
        destination.Set(PrivateToken, "destination-only");
        destination.Import(FeatureSettingsScope.Account, exported);

        Assert.True(destination.Get(GhostEnabled));
        Assert.Equal("destination-only", destination.Get(PrivateToken));
    }

    [Fact]
    public void ResettingCategoryLeavesOtherCategoriesUntouched()
    {
        var service = CreateService(new SharedSettingsBackend(), 1, CreateCatalog());
        service.Set(GhostEnabled, true);
        service.Set(PrivateToken, "local-only");
        service.Set(Theme, "dark");

        service.Reset(FeatureSettingsScope.Account, "privacy");

        Assert.False(service.Get(GhostEnabled));
        Assert.Equal("default", service.Get(PrivateToken));
        Assert.Equal("dark", service.Get(Theme));

        service.Set(PrivateToken, "again");
        service.Reset(FeatureSettingsScope.Account);
        Assert.Equal("default", service.Get(PrivateToken));
        Assert.Equal("dark", service.Get(Theme));
    }

    [Fact]
    public void StoredSettingsAreMigratedAndPersistedBeforeRead()
    {
        var backend = new SharedSettingsBackend();
        var storage = new AccountSettingsStorage(1, backend);
        storage.Write(
            FeatureSettingsScope.Account,
            """{"Scope":"account","SchemaVersion":0,"Values":{"legacy.ghost.enabled":"true"}}""");
        var catalog = new FeatureSettingsCatalog(
            new IFeatureSettingDefinition[] { GhostEnabled },
            new IFeatureSettingsMigration[] { new RenameSettingMigration() });
        var service = new FeatureSettingsService(storage, catalog, new RecordingLogger());

        Assert.True(service.Get(GhostEnabled));
        Assert.Equal(1, service.GetSchemaVersion(FeatureSettingsScope.Account));
        Assert.Contains(GhostEnabled.Key, storage.Read(FeatureSettingsScope.Account));
    }

    [Fact]
    public void ImportedSettingsAreMigratedBeforeApplying()
    {
        var catalog = new FeatureSettingsCatalog(
            new IFeatureSettingDefinition[] { GhostEnabled },
            new IFeatureSettingsMigration[] { new RenameSettingMigration() });
        var service = CreateService(new SharedSettingsBackend(), 1, catalog);
        const string imported = """{"FormatVersion":1,"SchemaVersion":0,"Scope":"account","Values":{"legacy.ghost.enabled":"true"}}""";

        service.Import(FeatureSettingsScope.Account, imported);

        Assert.True(service.Get(GhostEnabled));
        Assert.Equal(1, service.GetSchemaVersion(FeatureSettingsScope.Account));
    }

    [Fact]
    public void FailedMigrationDoesNotPersistPartialChanges()
    {
        var backend = new SharedSettingsBackend();
        var storage = new AccountSettingsStorage(1, backend);
        const string original = """{"Scope":"account","SchemaVersion":0,"Values":{"legacy.ghost.enabled":"true"}}""";
        storage.Write(FeatureSettingsScope.Account, original);
        var catalog = new FeatureSettingsCatalog(
            new IFeatureSettingDefinition[] { GhostEnabled },
            new IFeatureSettingsMigration[] { new FailingMigration() });
        var service = new FeatureSettingsService(storage, catalog, new RecordingLogger());

        Assert.Throws<InvalidOperationException>(() => service.Get(GhostEnabled));
        Assert.Equal(original, storage.Read(FeatureSettingsScope.Account));
    }

    [Fact]
    public void ImportRejectsScopeMismatchAndNonExportableKeys()
    {
        var service = CreateService(new SharedSettingsBackend(), 1, CreateCatalog());
        var scopeMismatch = """{"FormatVersion":1,"SchemaVersion":0,"Scope":"global","Values":{}}""";
        var nonExportable = """{"FormatVersion":1,"SchemaVersion":0,"Scope":"account","Values":{"private.token":"\"stolen\""}}""";

        Assert.Throws<InvalidDataException>(() => service.Import(FeatureSettingsScope.Account, scopeMismatch));
        Assert.Throws<InvalidDataException>(() => service.Import(FeatureSettingsScope.Account, nonExportable));
    }

    [Fact]
    public void InvalidPersistedValueUsesDefaultAndEmitsStructuredDiagnostic()
    {
        var backend = new SharedSettingsBackend();
        var storage = new AccountSettingsStorage(1, backend);
        storage.Write(
            FeatureSettingsScope.Account,
            """{"Scope":"account","SchemaVersion":0,"Values":{"privacy.ghost.enabled":"\"not-a-boolean\""}}""");
        var logger = new RecordingLogger();
        var service = new FeatureSettingsService(storage, CreateCatalog(), logger);

        Assert.False(service.Get(GhostEnabled));
        Assert.Contains(logger.Events, item => item.Name == "feature_settings.invalid_value");
    }

    private static FeatureSettingsCatalog CreateCatalog() =>
        new(
            new IFeatureSettingDefinition[] { GhostEnabled, PrivateToken, Theme },
            Array.Empty<IFeatureSettingsMigration>());

    private static FeatureSettingsService CreateService(
        SharedSettingsBackend backend,
        int session,
        FeatureSettingsCatalog catalog) =>
        new(new AccountSettingsStorage(session, backend), catalog, new RecordingLogger());

    private sealed class RenameSettingMigration : IFeatureSettingsMigration
    {
        public int FromVersion => 0;

        public void Migrate(IDictionary<string, string> values)
        {
            if (values.Remove("legacy.ghost.enabled", out var value))
            {
                values[GhostEnabled.Key] = value;
            }
        }
    }

    private sealed class FailingMigration : IFeatureSettingsMigration
    {
        public int FromVersion => 0;

        public void Migrate(IDictionary<string, string> values)
        {
            values.Remove("legacy.ghost.enabled");
            throw new InvalidOperationException("migration failed");
        }
    }

    private sealed class SharedSettingsBackend
    {
        public object SyncRoot { get; } = new();
        public string? GlobalDocument { get; set; }
        public Dictionary<int, string> AccountDocuments { get; } = new();
    }

    private sealed class AccountSettingsStorage : IFeatureSettingsStorage
    {
        private readonly int _session;
        private readonly SharedSettingsBackend _backend;

        public AccountSettingsStorage(int session, SharedSettingsBackend backend)
        {
            _session = session;
            _backend = backend;
        }

        public object SyncRoot => _backend.SyncRoot;

        public string? Read(FeatureSettingsScope scope)
        {
            return scope switch
            {
                FeatureSettingsScope.Global => _backend.GlobalDocument,
                FeatureSettingsScope.Account => _backend.AccountDocuments.TryGetValue(_session, out var value) ? value : null,
                _ => throw new ArgumentOutOfRangeException(nameof(scope))
            };
        }

        public void Write(FeatureSettingsScope scope, string value)
        {
            switch (scope)
            {
                case FeatureSettingsScope.Global:
                    _backend.GlobalDocument = value;
                    break;
                case FeatureSettingsScope.Account:
                    _backend.AccountDocuments[_session] = value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(scope));
            }
        }
    }

    private sealed class RecordingLogger : IFoundationLogger
    {
        public List<(FoundationLogLevel Level, string Name)> Events { get; } = new();

        public void Write(
            FoundationLogLevel level,
            string eventName,
            IReadOnlyDictionary<string, string> properties,
            Exception? exception = null)
        {
            Events.Add((level, eventName));
        }
    }

}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string))]
internal partial class TestJsonContext : JsonSerializerContext
{
}
