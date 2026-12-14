# Reproducible Windows x64 build

The primary shipping target is the UWP application in `Telegram.slnx`, packaged by
`Telegram.Msix/Telegram.Msix.wapproj`. These instructions build a signed x64 sideload bundle;
they do not switch the application to the Modern or WinUI projects.

## Requirements

- Windows 11 and Visual Studio 2026 with .NET desktop development, Desktop development with C++,
  C++ Clang Compiler for Windows, UWP development, and Windows SDK `10.0.26100.0`.
- Git, Rust installed through rustup, CMake 4.4 or later, and PHP on `PATH`.
- vcpkg, either the Visual Studio component or a complete checkout beside this repository.
  `VCPKG_ROOT` may point to a different checkout. The required vcpkg baseline is in `vcpkg.json`.
- Telegram API credentials in an untracked `Telegram/Constants.Secret.cs`, as described in
  `Documentation/Build-instructions.md`.
- The package signing certificate `Telegram_TemporaryKey.pfx`. Bootstrap creates certificates
  required by its custom XAML build; it does not provision this app certificate.

## Clean checkout

```powershell
git clone --recursive https://github.com/TelegramMessenger/Unigram.git
cd Unigram
```

For an existing checkout, initialize exactly the pinned revisions:

```powershell
git submodule update --init --recursive
```

Create `Telegram/Constants.Secret.cs` locally using the documented template. Never commit that
file or API credentials. Install the requirements above, then open a Visual Studio 2026 Developer
PowerShell at the repository root and run:

```powershell
.\Bootstrap.ps1 -Arch x64 -Target uwp
.\Build.ps1 -Arch x64 -Mode SideloadOnly
```

Bootstrap prepares the submodules, vcpkg dependencies and x64 UWP TDLib binaries.
`Build.ps1` rejects non-Windows execution, missing local credentials/certificate, uninitialized or
changed submodules, missing x64 TDLib bootstrap outputs, and a missing Visual Studio MSBuild
command. It builds `Telegram_Msix` with `Platform=x64` and `AppxBundlePlatforms=x64`, rather than
passing a multi-platform string as a single MSBuild platform. It fails if MSBuild fails or does not
produce a new `.msixbundle`.

The package is written below `Telegram.Msix/AppPackages`. `UpdateManifest.ps1` derives the package
build number from Git and updates package identity/version metadata and the local
`Constants.Secret.cs`. Review those generated changes before committing anything.

For store submission, use `.\Build.ps1 -Arch x64 -Mode StoreUpload`. Store signing and submission
credentials are outside this local sideload procedure.

## Windows GitHub Actions build

The manual `Windows x64 UWP package` workflow uses GitHub-hosted `windows-2025-vs2026` x64. It sets
up .NET SDK 11, CMake 4.4, PHP 8.4 and Rust on the runner. The image must provide Visual Studio 2026
with the components listed above and `msbuild` on `PATH`. The runner must be able to access the
pinned submodule remotes and download vcpkg/NuGet dependencies; the workflow locates Visual Studio
with `vswhere` and puts its MSBuild binary on `PATH`. `Bootstrap.ps1` resolves/configures vcpkg and
builds the native TDLib dependencies. The recursive checkout intentionally skips the `test262`
submodules marked `update = none` in their own `.gitmodules`; these optional test fixtures are not
needed for the application package, and the build preflight honors that setting.

Configure repository secret `TELEGRAM_API_ID`, repository secret `TELEGRAM_API_HASH`, and optionally
repository variable `TELEGRAM_APP_CHANNEL` before manually dispatching the workflow from the
verification branch. It validates both required secrets before starting Bootstrap, runs the documented
Bootstrap and packaging commands, uploads the complete transcript even on failure, and uploads the
generated MSIX sideload package directory only after a successful package build. It does not run on
pull requests, which may originate from forks without access to the repository secrets.

## Validation and platform limitations

Run the platform-neutral regression suite with:

```powershell
dotnet test Telegram.Foundation.Tests/Telegram.Foundation.Tests.csproj --configuration Release
```

`Telegram.slnx` is a Windows/UWP and native C++ solution. A complete application/package build
requires Visual Studio MSBuild, the Windows SDK, UWP tooling, vcpkg native dependencies, TDLib
submodules and local Telegram API credentials. The .NET SDK's cross-platform `dotnet build` is not
a substitute for that build.

The Linux development environment can run platform-neutral foundation tests once restored, but it
cannot validate the UWP package. A Windows x64 build is considered verified only after the commands
above complete successfully and the generated bundle is inspected or installed on Windows.
