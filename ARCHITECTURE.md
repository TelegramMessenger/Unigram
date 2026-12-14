# Architecture

## Existing application

`Telegram.slnx` and `Telegram/Telegram.csproj` remain the primary, shipping UWP application and
`.NET Native` target. `Telegram.Msix/Telegram.Msix.wapproj` produces the package. The application
entry point is the UWP `Telegram.App` declared by `Telegram/App.xaml`; `App.xaml.cs` owns startup
and application lifetime.

The repository also contains `Telegram.Modern.slnx` and `Telegram.WinUI.slnx`. They build the same
application sources for separate Windows targets and have their own packaging/toolchain
requirements. They are alternatives, not replacements for the UWP baseline.

Telegram server communication is implemented by TDLib in `Libraries/tdlib` and the `tdjson`
wrapper. `Telegram/Services/ClientService.cs` owns the app-facing client integration. Native
components are separate C++ and Rust projects, including `Telegram.Native`,
`Telegram.Native.Calls`, `Telegram.Native.Widgets`, and `Telegram.Rust`.

Multiple accounts are represented by `SessionImpl` instances. The declarations in
`Telegram/Services/Session.Registrations.cs` are consumed by `Telegram.Generators` to create the
per-session resolver. Account settings are stored under the existing session-number container;
the account's TDLib database remains owned by TDLib. Global app settings and account settings use
different existing `ISettingsStore` containers.

## Shared feature foundation

`Telegram.Foundation` is a platform-neutral multi-target library (`netstandard2.0` for UWP and
`net11.0` for the modern projects). It contains shared settings and history-database primitives;
it does not contain UI, Telegram networking, or message-capture behavior.

### Typed feature settings

`FeatureSetting<T>` declares a stable key, category, explicit global/account scope, default-value
factory, source-generated `JsonTypeInfo<T>`, optional validator, and an opt-in export flag. The
app's `FeatureSettingsService` is registered as a per-session singleton by the existing resolver
and receives the account's `ISettingsService`. Its storage adapter uses:

- Global: the `AdvancedFeatures/Document` key below the app's local settings root.
- Account: the same key below the existing `"{session}/AdvancedFeatures"` account container.

Each scope is one versioned JSON document. Migrations run in order against an in-memory copy and
are persisted as one settings-store value only after all steps succeed. Invalid data is reported,
not silently reset. Missing or invalid individual typed values use the definition's safe default;
invalid documents and failed migrations remain errors.

Import/export operates on one scope at a time. Definitions are excluded from export unless they
explicitly opt in. Imports are size-limited, scope-checked, schema-migrated, validated against the
registered definitions, and cannot set non-exportable or unknown keys. Reset removes only feature
settings in the selected scope/category; it does not clear account authorization or existing
Unigram settings.

The application catalog is intentionally empty until a real feature setting is introduced. This
phase adds no placeholder settings or UI.

### History database groundwork

`HistoryDatabaseService` is also registered per session. It opens a distinct SQLite file at
`<LocalState>/FeatureData/History/history-{session}.db`; it never opens or changes TDLib's private
database. Its initial schema contains only an index/retention metadata table (chat/message
identifiers, type, observed time and optional expiry), with indexes for chat/date, type/date and
expiry. It does not store message bodies, observe messages, or implement an archive.

Schema upgrades use SQLite `user_version` and execute each ordered migration inside
`BEGIN IMMEDIATE`/`COMMIT`. A failed migration is rolled back and surfaced. The foundation exposes
`PRAGMA quick_check` integrity checking and an expiry-index cleanup operation. The app runs these
operations asynchronously on a worker thread. Connections use a bounded busy timeout so concurrent
first opens can serialize schema creation instead of failing immediately.

`IHistoryDatabaseEncryptionProvider` is the integration boundary for a future encrypted SQLite
provider. No provider is currently implemented or supplied by the app. The database is therefore
not encrypted; since this phase stores no message content, it must not be presented as an encrypted
message archive.

### Logging and tests

New foundation operations emit stable event names and structured key/value fields through
`IFoundationLogger`. The app adapter writes to Unigram's existing asynchronous `Logger`. Settings
values, message content, API credentials, and session secrets are not logged.

`Telegram.Foundation.Tests` tests the shared library without requiring Windows. It covers typed
settings scopes, per-account isolation/account switching, import/export allowlists, reset,
migrations, SQLite schema initialization, integrity checks, and transaction rollback. Its
`e_sqlite3` provider is test-only; the Windows app continues using the existing
`SQLitePCLRaw.bundle_winsqlite3` provider. The GitHub Actions workflow runs these tests on Linux;
it does not claim to build or package the UWP application.

## Build boundary and remaining verification

Use the x64 UWP instructions in [BUILD.md](BUILD.md). `Build.ps1` now passes a single platform to
the primary solution and verifies that a new bundle is produced. `Bootstrap.ps1 -Arch x64 -Target uwp`
is the documented preparation path; it avoids the custom XAML build needed by the WinUI solution.

A Linux test run cannot verify UWP XAML, .NET Native, C++/Rust Windows binaries, MSIX signing, or
installation. Those require the documented Windows toolchain, initialized submodules, local
Telegram API credentials, and a successful Windows x64 package build. Phase 4 should remain blocked
until that Windows baseline is verified.
