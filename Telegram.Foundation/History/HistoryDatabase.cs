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
using SQLitePCL;
using Telegram.Foundation.Logging;

namespace Telegram.Foundation.History
{
    public interface IHistoryDatabaseEncryptionProvider
    {
        void Configure(sqlite3 database);
    }

    public sealed class HistoryDatabaseMigration
    {
        public HistoryDatabaseMigration(int version, IEnumerable<string> statements)
        {
            if (version < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(version), "Migration versions start at 1.");
            }

            Version = version;
            Statements = Array.AsReadOnly((statements ?? throw new ArgumentNullException(nameof(statements))).ToArray());
            if (Statements.Count == 0 || Statements.Any(string.IsNullOrWhiteSpace))
            {
                throw new ArgumentException("A migration must contain SQL statements.", nameof(statements));
            }
        }

        public int Version { get; }

        public IReadOnlyList<string> Statements { get; }
    }

    public sealed class HistoryDatabase : IDisposable
    {
        private static readonly IReadOnlyList<HistoryDatabaseMigration> DefaultMigrations =
            new[]
            {
                new HistoryDatabaseMigration(1, new[]
                {
                    "CREATE TABLE history_record_index (id INTEGER PRIMARY KEY, chat_id INTEGER NOT NULL, message_id INTEGER NOT NULL, message_type INTEGER NOT NULL, observed_at_utc INTEGER NOT NULL, expires_at_utc INTEGER NULL)",
                    "CREATE INDEX idx_history_retention ON history_record_index(expires_at_utc)",
                    "CREATE INDEX idx_history_chat_date ON history_record_index(chat_id, observed_at_utc DESC)",
                    "CREATE INDEX idx_history_type_date ON history_record_index(message_type, observed_at_utc DESC)"
                })
            };

        private readonly sqlite3 _database;
        private readonly IFoundationLogger _logger;
        private readonly object _syncRoot = new object();
        private bool _disposed;

        private HistoryDatabase(sqlite3 database, IFoundationLogger logger)
        {
            _database = database;
            _logger = logger;
        }

        public static string GetAccountDatabasePath(string localStatePath, int session)
        {
            if (string.IsNullOrWhiteSpace(localStatePath))
            {
                throw new ArgumentException("A local state path is required.", nameof(localStatePath));
            }

            return Path.Combine(
                localStatePath,
                "FeatureData",
                "History",
                string.Format(CultureInfo.InvariantCulture, "history-{0}.db", session));
        }

        public static HistoryDatabase Open(
            string path,
            IFoundationLogger logger,
            IHistoryDatabaseEncryptionProvider? encryptionProvider = null,
            IReadOnlyList<HistoryDatabaseMigration>? migrations = null)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A database path is required.", nameof(path));
            }

            if (logger is null)
            {
                throw new ArgumentNullException(nameof(logger));
            }

            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (directory is not null)
            {
                Directory.CreateDirectory(directory);
            }

            var result = raw.sqlite3_open(fullPath, out var database);
            if (result != raw.SQLITE_OK)
            {
                var error = database is null ? "SQLite could not open the database." : GetError(database);
                database?.Dispose();
                throw new InvalidDataException(error);
            }

            var instance = new HistoryDatabase(database, logger);
            try
            {
                encryptionProvider?.Configure(database);
                instance.Execute("PRAGMA foreign_keys = ON");
                instance.SetBusyTimeout(5000);
                instance.ExecuteScalarText("PRAGMA journal_mode = WAL");

                var orderedMigrations = ValidateMigrations(migrations ?? DefaultMigrations);
                instance.ApplyMigrations(orderedMigrations);
                return instance;
            }
            catch
            {
                instance.Dispose();
                throw;
            }
        }

        public int SchemaVersion
        {
            get
            {
                lock (_syncRoot)
                {
                    ThrowIfDisposed();
                    return ExecuteScalarInt("PRAGMA user_version");
                }
            }
        }

        public string CheckIntegrity()
        {
            lock (_syncRoot)
            {
                ThrowIfDisposed();
                var results = ExecuteTextRows("PRAGMA quick_check");
                var result = string.Join(Environment.NewLine, results);
                if (results.Count != 1 || !string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    Log(FoundationLogLevel.Warning, "history_database.integrity_failed", ("result", result));
                }

                return result;
            }
        }

        public int DeleteExpiredRecordIndexes(DateTimeOffset utcNow)
        {
            lock (_syncRoot)
            {
                ThrowIfDisposed();
                var statement = Prepare("DELETE FROM history_record_index WHERE expires_at_utc <= ?");
                int result;
                try
                {
                    result = raw.sqlite3_bind_int64(statement, 1, utcNow.ToUnixTimeMilliseconds());
                    if (result != raw.SQLITE_OK)
                    {
                        throw CreateStorageException(result, "Could not bind retention cutoff.");
                    }

                    result = raw.sqlite3_step(statement);
                    if (result != raw.SQLITE_DONE)
                    {
                        throw CreateStorageException(result, "Could not remove expired history indexes.");
                    }
                }
                catch
                {
                    var finalizeResult = raw.sqlite3_finalize(statement);
                    if (finalizeResult != raw.SQLITE_OK)
                    {
                        Log(FoundationLogLevel.Error, "history_database.statement_finalize_failed", ("sqlite_code", finalizeResult.ToString(CultureInfo.InvariantCulture)));
                    }

                    throw;
                }

                var changes = raw.sqlite3_changes(_database);
                var finalize = raw.sqlite3_finalize(statement);
                if (finalize != raw.SQLITE_OK)
                {
                    throw CreateStorageException(finalize, "Could not finalize retention cleanup.");
                }

                return changes;
            }
        }

        public void Dispose()
        {
            lock (_syncRoot)
            {
                if (_disposed)
                {
                    return;
                }

                _database.Dispose();
                _disposed = true;
            }
        }

        private void ApplyMigrations(IReadOnlyList<HistoryDatabaseMigration> migrations)
        {
            var currentVersion = ExecuteScalarInt("PRAGMA user_version");
            if (currentVersion > migrations.Count)
            {
                throw new InvalidDataException(
                    $"History database version {currentVersion} is newer than supported version {migrations.Count}.");
            }

            while (currentVersion < migrations.Count)
            {
                var migration = migrations[currentVersion];
                try
                {
                    Execute("BEGIN IMMEDIATE");
                    foreach (var statement in migration.Statements)
                    {
                        Execute(statement);
                    }

                    Execute($"PRAGMA user_version = {migration.Version.ToString(CultureInfo.InvariantCulture)}");
                    Execute("COMMIT");
                    currentVersion = migration.Version;
                    Log(
                        FoundationLogLevel.Information,
                        "history_database.migrated",
                        ("schema_version", currentVersion.ToString(CultureInfo.InvariantCulture)));
                }
                catch (Exception exception)
                {
                    try
                    {
                        Execute("ROLLBACK");
                    }
                    catch (Exception rollbackException)
                    {
                        Log(FoundationLogLevel.Error, "history_database.rollback_failed", ("schema_version", migration.Version.ToString(CultureInfo.InvariantCulture)), rollbackException);
                    }

                    Log(FoundationLogLevel.Error, "history_database.migration_failed", ("schema_version", migration.Version.ToString(CultureInfo.InvariantCulture)), exception);
                    throw;
                }
            }
        }

        private void Execute(string sql)
        {
            var statement = Prepare(sql);
            var result = raw.sqlite3_step(statement);
            var finalizeResult = raw.sqlite3_finalize(statement);
            if (result != raw.SQLITE_DONE)
            {
                throw CreateStorageException(result, $"SQLite statement failed: {sql}");
            }

            if (finalizeResult != raw.SQLITE_OK)
            {
                throw CreateStorageException(finalizeResult, "Could not finalize SQLite statement.");
            }
        }

        private int ExecuteScalarInt(string sql)
        {
            var statement = Prepare(sql);
            var result = raw.sqlite3_step(statement);
            var value = result == raw.SQLITE_ROW ? raw.sqlite3_column_int(statement, 0) : 0;
            var finalizeResult = raw.sqlite3_finalize(statement);
            if (result != raw.SQLITE_ROW)
            {
                throw CreateStorageException(result, $"SQLite query returned no result: {sql}");
            }

            if (finalizeResult != raw.SQLITE_OK)
            {
                throw CreateStorageException(finalizeResult, "Could not finalize SQLite query.");
            }

            return value;
        }

        private string ExecuteScalarText(string sql)
        {
            var statement = Prepare(sql);
            var result = raw.sqlite3_step(statement);
            var value = result == raw.SQLITE_ROW
                ? raw.sqlite3_column_text(statement, 0).utf8_to_string()
                : string.Empty;
            var finalizeResult = raw.sqlite3_finalize(statement);
            if (result != raw.SQLITE_ROW)
            {
                throw CreateStorageException(result, $"SQLite query returned no result: {sql}");
            }

            if (finalizeResult != raw.SQLITE_OK)
            {
                throw CreateStorageException(finalizeResult, "Could not finalize SQLite query.");
            }

            return value;
        }

        private IReadOnlyList<string> ExecuteTextRows(string sql)
        {
            var statement = Prepare(sql);
            var values = new List<string>();
            var result = raw.SQLITE_OK;
            while ((result = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
            {
                values.Add(raw.sqlite3_column_text(statement, 0).utf8_to_string());
            }

            var finalizeResult = raw.sqlite3_finalize(statement);
            if (result != raw.SQLITE_DONE)
            {
                throw CreateStorageException(result, $"SQLite query failed: {sql}");
            }

            if (finalizeResult != raw.SQLITE_OK)
            {
                throw CreateStorageException(finalizeResult, "Could not finalize SQLite query.");
            }

            if (values.Count == 0)
            {
                throw new InvalidDataException($"SQLite query returned no result: {sql}");
            }

            return values;
        }

        private sqlite3_stmt Prepare(string sql)
        {
            ThrowIfDisposed();
            var result = raw.sqlite3_prepare_v2(_database, sql, out var statement);
            if (result != raw.SQLITE_OK)
            {
                throw CreateStorageException(result, $"Could not prepare SQLite statement: {sql}");
            }

            return statement;
        }

        private void SetBusyTimeout(int milliseconds)
        {
            var result = raw.sqlite3_busy_timeout(_database, milliseconds);
            if (result != raw.SQLITE_OK)
            {
                throw CreateStorageException(result, "Could not configure SQLite busy timeout.");
            }
        }

        private InvalidDataException CreateStorageException(int result, string message) =>
            new InvalidDataException($"{message} SQLite error {result}: {GetError(_database)}");

        private static string GetError(sqlite3 database) => raw.sqlite3_errmsg(database).utf8_to_string();

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(HistoryDatabase));
            }
        }

        private void Log(
            FoundationLogLevel level,
            string eventName,
            (string Key, string Value) property,
            Exception? exception = null)
        {
            _logger.Write(
                level,
                eventName,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [property.Key] = property.Value
                },
                exception);
        }

        private static IReadOnlyList<HistoryDatabaseMigration> ValidateMigrations(
            IReadOnlyList<HistoryDatabaseMigration> migrations)
        {
            if (migrations is null)
            {
                throw new ArgumentNullException(nameof(migrations));
            }

            for (var index = 0; index < migrations.Count; index++)
            {
                if (migrations[index] is null || migrations[index].Version != index + 1)
                {
                    throw new ArgumentException("Database migrations must form a continuous sequence starting at version 1.", nameof(migrations));
                }
            }

            return Array.AsReadOnly(migrations.ToArray());
        }
    }
}
