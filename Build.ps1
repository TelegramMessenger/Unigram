param (
  [ValidateSet("x64", "ARM64")]
  [string]$Arch = "x64",
  [ValidateSet("SideloadOnly", "StoreUpload")]
  [string]$Mode = "SideloadOnly"
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 3

if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
  throw "Build.ps1 packages the UWP application and must be run on Windows."
}

$root = $PSScriptRoot
$solution = Join-Path $root "Telegram.slnx"
$packageProject = Join-Path $root "Telegram.Msix"
$secrets = Join-Path $root "Telegram\Constants.Secret.cs"
$certificate = Join-Path $root "Telegram_TemporaryKey.pfx"
$triplet = "$($Arch.ToLowerInvariant())-uwp"
$tdlibArtifacts = @(
  (Join-Path $root "Libraries\tdjson\td_api.tl"),
  (Join-Path $root "Libraries\tdjson\$triplet\tdjson.dll")
)

if (-not (Get-Command msbuild -ErrorAction SilentlyContinue)) {
  throw "MSBuild was not found on PATH. Run this from a Visual Studio 2026 Developer PowerShell."
}

if (-not (Test-Path -LiteralPath $secrets -PathType Leaf)) {
  throw "Missing Telegram\Constants.Secret.cs. Create it using Documentation\Build-instructions.md; do not commit it."
}

$secretContent = Get-Content -LiteralPath $secrets -Raw
if ($secretContent -notmatch 'BuildNumber\s*=') {
  throw "Telegram\Constants.Secret.cs must assign BuildNumber; see Documentation\Build-instructions.md."
}

if (-not (Test-Path -LiteralPath $certificate -PathType Leaf)) {
  throw "Missing Telegram_TemporaryKey.pfx. Restore the repository's package-signing certificate or configure a local replacement."
}

$submodules = & git -C $root submodule status --recursive
if ($LASTEXITCODE -ne 0) {
  throw "Could not inspect submodules. Ensure Git is installed and this is a Git checkout."
}

function Test-SubmoduleUpdateDisabled([string]$path) {
  $target = [System.IO.Path]::GetFullPath((Join-Path $root $path))
  $directoryPath = Split-Path $path -Parent

  while ($true) {
    $directory = if ([string]::IsNullOrWhiteSpace($directoryPath)) {
      $root
    } else {
      Join-Path $root $directoryPath
    }
    $gitmodules = Join-Path $directory ".gitmodules"

    if (Test-Path -LiteralPath $gitmodules -PathType Leaf) {
      $entries = & git -C $root config --file $gitmodules --get-regexp '^submodule\..*\.path$' 2>$null
      foreach ($entry in $entries) {
        if ($entry -match '^(submodule\..+)\.path\s+(.+)$') {
          $section = $Matches[1]
          $configuredPath = $Matches[2].Trim()
          $configuredTarget = [System.IO.Path]::GetFullPath((Join-Path $directory $configuredPath))
          if ([string]::Equals($target, $configuredTarget, [System.StringComparison]::OrdinalIgnoreCase)) {
            $update = & git -C $root config --file $gitmodules --get "$section.update" 2>$null
            return $update -eq "none"
          }
        }
      }
    }

    if ([string]::IsNullOrWhiteSpace($directoryPath)) {
      break
    }
    $directoryPath = Split-Path $directoryPath -Parent
  }

  return $false
}

$uninitialized = @()
foreach ($submodule in $submodules) {
  if ($submodule -notmatch '^[-+U]') {
    continue
  }

  if ($submodule -match '^[-+U][0-9a-fA-F]{40}\s+(.+)$') {
    $submodulePath = $Matches[1].Trim()
    if (Test-SubmoduleUpdateDisabled $submodulePath) {
      Write-Host "Skipping submodule explicitly disabled by its .gitmodules: $submodulePath"
      continue
    }
  }

  $uninitialized += $submodule
}

if ($uninitialized.Count -gt 0) {
  throw "Submodules are missing or differ from the recorded revisions: $($uninitialized -join '; '). Run: git submodule update --init --recursive"
}

$missingArtifacts = @($tdlibArtifacts | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) })
if ($missingArtifacts.Count -gt 0) {
  throw "TDLib bootstrap outputs are missing: $($missingArtifacts -join ', '). Run .\Bootstrap.ps1 -Arch $Arch -Target uwp."
}

$started = [DateTime]::UtcNow
& (Join-Path $root "UpdateManifest.ps1") -path $packageProject -config "RELEASE" -mode $Mode

$previousErrorActionPreference = $ErrorActionPreference
try {
  $ErrorActionPreference = "Continue"
  & msbuild $solution `
    -restore `
    /target:Telegram_Msix `
    /p:Configuration=Release `
    "/p:Platform=$Arch" `
    "/p:UapAppxPackageBuildMode=$Mode" `
    "/p:AppxBundlePlatforms=$Arch" `
    /p:AppxBundle=Always `
    /p:AppxPackageSigningEnabled=True
  $msbuildExitCode = $LASTEXITCODE
}
finally {
  $ErrorActionPreference = $previousErrorActionPreference
}

if ($msbuildExitCode -ne 0) {
  throw "MSBuild failed with exit code $msbuildExitCode."
}

$bundle = Get-ChildItem (Join-Path $packageProject "AppPackages") -Recurse -Filter "*.msixbundle" -ErrorAction SilentlyContinue |
  Where-Object { $_.LastWriteTimeUtc -ge $started } |
  Sort-Object LastWriteTimeUtc |
  Select-Object -Last 1

if (-not $bundle) {
  throw "MSBuild completed without producing a new .msixbundle under Telegram.Msix\AppPackages."
}

Write-Host "Package: $($bundle.FullName)"
