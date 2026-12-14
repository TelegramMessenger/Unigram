//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Linq;
using System.Threading.Tasks;
using Telegram.Foundation.History;
using Telegram.Foundation.Logging;
using Xunit;

namespace Telegram.Foundation.Tests.History;

public sealed class HistoryDatabaseTests
{
    private static readonly RecordingLogger Logger = new();

    static HistoryDatabaseTests()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    [Fact]
    public void OpensPerAccountDatabaseWithVersionedSchemaAndIntegrityCheck()
    {
        using var root = new TemporaryDirectory();
        var accountOnePath = HistoryDatabase.GetAccountDatabasePath(root.Path, 1);
        var accountTwoPath = HistoryDatabase.GetAccountDatabasePath(root.Path, 2);

        Assert.NotEqual(accountOnePath, accountTwoPath);

        using var database = HistoryDatabase.Open(accountOnePath, Logger);
        Assert.Equal(1, database.SchemaVersion);
        Assert.Equal("ok", database.CheckIntegrity());
        Assert.Equal(0, database.DeleteExpiredRecordIndexes(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void RetentionCleanupDeletesOnlyExpiredIndexes()
    {
        using var root = new TemporaryDirectory();
        var path = HistoryDatabase.GetAccountDatabasePath(root.Path, 1);
        var now = DateTimeOffset.UtcNow;

        using (var initializedDatabase = HistoryDatabase.Open(path, Logger))
        {
            Assert.Equal(1, initializedDatabase.SchemaVersion);
        }

        InsertRecordIndex(path, 1, now.AddDays(-1));
        InsertRecordIndex(path, 2, now.AddDays(1));

        using var database = HistoryDatabase.Open(path, Logger);
        Assert.Equal(1, database.DeleteExpiredRecordIndexes(now));
        Assert.Equal(0, database.DeleteExpiredRecordIndexes(now));
        Assert.Equal("ok", database.CheckIntegrity());
    }

    [Fact]
    public async Task ConcurrentFirstOpenAppliesSchemaOnce()
    {
        using var root = new TemporaryDirectory();
        var path = HistoryDatabase.GetAccountDatabasePath(root.Path, 1);
        var opens = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() =>
            {
                using var database = HistoryDatabase.Open(path, Logger);
                return database.SchemaVersion;
            }));

        var versions = await Task.WhenAll(opens);

        Assert.All(versions, version => Assert.Equal(1, version));
    }

    [Fact]
    public void SchemaMigrationRollsBackOnFailure()
    {
        using var root = new TemporaryDirectory();
        var path = Path.Combine(root.Path, "history.db");
        var migration = new HistoryDatabaseMigration(1, new[]
        {
            "CREATE TABLE migration_probe (id INTEGER PRIMARY KEY)",
            "THIS IS NOT VALID SQL"
        });

        Assert.Throws<InvalidDataException>(() =>
            HistoryDatabase.Open(path, Logger, migrations: new[] { migration }));

        using var database = HistoryDatabase.Open(
            path,
            Logger,
            migrations: Array.Empty<HistoryDatabaseMigration>());
        Assert.Equal(0, database.SchemaVersion);
        Assert.Equal("ok", database.CheckIntegrity());
        Assert.Equal(0, CountMigrationProbeTables(path));
    }

    private static void InsertRecordIndex(string path, long messageId, DateTimeOffset expiresAt)
    {
        var result = SQLitePCL.raw.sqlite3_open(path, out var database);
        Assert.Equal(SQLitePCL.raw.SQLITE_OK, result);

        try
        {
            result = SQLitePCL.raw.sqlite3_prepare_v2(
                database,
                "INSERT INTO history_record_index (chat_id, message_id, message_type, observed_at_utc, expires_at_utc) VALUES (1, ?, 0, ?, ?)",
                out var statement);
            Assert.Equal(SQLitePCL.raw.SQLITE_OK, result);

            try
            {
                Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_bind_int64(statement, 1, messageId));
                Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_bind_int64(statement, 2, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_bind_int64(statement, 3, expiresAt.ToUnixTimeMilliseconds()));
                Assert.Equal(SQLitePCL.raw.SQLITE_DONE, SQLitePCL.raw.sqlite3_step(statement));
            }
            finally
            {
                Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_finalize(statement));
            }
        }
        finally
        {
            database.Dispose();
        }
    }

    private static int CountMigrationProbeTables(string path)
    {
        var result = SQLitePCL.raw.sqlite3_open(path, out var database);
        Assert.Equal(SQLitePCL.raw.SQLITE_OK, result);

        try
        {
            result = SQLitePCL.raw.sqlite3_prepare_v2(
                database,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'migration_probe'",
                out var statement);
            Assert.Equal(SQLitePCL.raw.SQLITE_OK, result);

            try
            {
                Assert.Equal(SQLitePCL.raw.SQLITE_ROW, SQLitePCL.raw.sqlite3_step(statement));
                return SQLitePCL.raw.sqlite3_column_int(statement, 0);
            }
            finally
            {
                Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_finalize(statement));
            }
        }
        finally
        {
            database.Dispose();
        }
    }

    private sealed class RecordingLogger : IFoundationLogger
    {
        public void Write(
            FoundationLogLevel level,
            string eventName,
            IReadOnlyDictionary<string, string> properties,
            Exception? exception = null)
        {
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "Unigram.Foundation.Tests",
                Guid.NewGuid().ToString("N"));
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
