<#
.SYNOPSIS
  Publishes PatternHawk self-contained for one runtime and packs it with Velopack.

.EXAMPLE
  ./build/release.ps1 -Version 0.1.0                       # win-x64 on Windows
  ./build/release.ps1 -Version 0.1.0 -Rid linux-x64        # on Linux
  ./build/release.ps1 -Version 0.1.0 -Rid osx-arm64        # on macOS
  ./build/release.ps1 -Version 0.1.0 -UpdateFeed https://example.org/patternhawk/   # another feed

  Output goes to artifacts/releases/<rid>: installer, portable zip, full/delta nupkg and the
  releases feed. The update feed defaults to https://github.com/brudvik/PatternHawk (see the Desktop csproj).
  Releases use Velopack's default channel per OS (win, linux, osx), which is what the app looks for.

  Velopack can only pack for the OS it runs on, so each OS is packed on its own machine (see
  .github/workflows/release.yml).
#>
param(
    [Parameter(Mandatory)] [string]$Version,
    [string]$Rid,
    [string]$UpdateFeed = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not $Rid) {
    $arch = if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'arm64' } else { 'x64' }
    $Rid = if ($IsLinux) { "linux-$arch" } elseif ($IsMacOS) { "osx-$arch" } else { "win-$arch" }
}

$publish = Join-Path $root "artifacts/publish/$Rid"
$releases = Join-Path $root "artifacts/releases/$Rid"
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }

if ($Rid -like 'win-*' -and -not (Test-Path (Join-Path $root "native/runtimes/$Rid/native/libopenmpt.dll"))) {
    & (Join-Path $PSScriptRoot 'fetch-native.ps1')
}
if ($Rid -like 'win-*' -and -not (Test-Path (Join-Path $root "native/runtimes/$Rid/native/libmp3lame.dll"))) {
    & (Join-Path $PSScriptRoot 'fetch-lame.ps1') -Rids $Rid
}
if ($Rid -like 'win-*' -and -not (Test-Path (Join-Path $root "native/runtimes/$Rid/native/libgme.dll"))) {
    & (Join-Path $PSScriptRoot 'fetch-gme.ps1') -Rids $Rid
}

$feedArg = if ($UpdateFeed) { "-p:PatternHawkUpdateFeed=$UpdateFeed" } else { $null }
dotnet publish src/PatternHawk.Desktop -c Release -r $Rid --self-contained true $feedArg `
    -p:Version=$Version -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Linux/macOS: bundle the system libopenmpt next to the app when the build machine has it.
if ($Rid -like 'linux-*') {
    $so = @('/usr/lib/x86_64-linux-gnu/libopenmpt.so.0', '/usr/lib/aarch64-linux-gnu/libopenmpt.so.0', '/usr/lib64/libopenmpt.so.0', '/usr/lib/libopenmpt.so.0') |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($so) { Copy-Item (Resolve-Path $so) (Join-Path $publish 'libopenmpt.so.0') } else { Write-Warning 'libopenmpt not found: users must install it (apt install libopenmpt0).' }
    # LAME for MP3 export; without it the app offers FLAC and WAV only.
    $lame = @('/usr/lib/x86_64-linux-gnu/libmp3lame.so.0', '/usr/lib/aarch64-linux-gnu/libmp3lame.so.0', '/usr/lib64/libmp3lame.so.0', '/usr/lib/libmp3lame.so.0') |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($lame) { Copy-Item (Resolve-Path $lame) (Join-Path $publish 'libmp3lame.so.0') } else { Write-Warning 'libmp3lame not found: MP3 export needs apt install libmp3lame0.' }
    # libgme for game music; without it those formats are not offered.
    $gme = @('/usr/lib/x86_64-linux-gnu/libgme.so.0', '/usr/lib/aarch64-linux-gnu/libgme.so.0', '/usr/lib64/libgme.so.0', '/usr/lib/libgme.so.0') |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($gme) { Copy-Item (Resolve-Path $gme) (Join-Path $publish 'libgme.so.0') } else { Write-Warning 'libgme not found: game music needs apt install libgme0.' }
}
if ($Rid -like 'osx-*') {
    $dylib = @('/opt/homebrew/lib/libopenmpt.0.dylib', '/usr/local/lib/libopenmpt.0.dylib') | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($dylib -and (Get-Command dylibbundler -ErrorAction SilentlyContinue)) {
        Copy-Item $dylib (Join-Path $publish 'libopenmpt.0.dylib')
        dylibbundler -of -b -x (Join-Path $publish 'libopenmpt.0.dylib') -d (Join-Path $publish 'libs') -p '@loader_path/libs/'
    } else { Write-Warning 'libopenmpt/dylibbundler not found: users must run "brew install libopenmpt".' }
    $lame = @('/opt/homebrew/lib/libmp3lame.0.dylib', '/usr/local/lib/libmp3lame.0.dylib') | Where-Object { Test-Path $_ } | Select-Object -First 1
    # The app loads it by path, so its install name and signature stay as Homebrew made them.
    if ($lame) { Copy-Item $lame (Join-Path $publish 'libmp3lame.0.dylib') } else { Write-Warning 'libmp3lame not found: MP3 export needs brew install lame.' }
    $gme = @('/opt/homebrew/lib/libgme.0.dylib', '/usr/local/lib/libgme.0.dylib') | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($gme) { Copy-Item $gme (Join-Path $publish 'libgme.0.dylib') } else { Write-Warning 'libgme not found: game music needs brew install game-music-emu.' }
}

$exe = if ($Rid -like 'win-*') { 'PatternHawk.exe' } else { 'PatternHawk' }
# Brand assets come from assets/ via build/tools/import-brand.ps1.
$assets = 'src/PatternHawk.Desktop/Assets'
$icon = if ($Rid -like 'win-*') { "$assets/patternhawk.ico" } elseif ($Rid -like 'osx-*') { "$assets/patternhawk.icns" } else { "$assets/patternhawk.png" }
# The Windows installer shows the hawk while it installs.
$extra = if ($Rid -like 'win-*') { @('--splashImage', "$assets/splash.png") } else { @() }

dotnet tool restore | Out-Null
dotnet vpk pack `
    --packId PatternHawk `
    --packVersion $Version `
    --packDir $publish `
    --mainExe $exe `
    --packTitle 'PatternHawk' `
    --packAuthors 'Kjell Arne Brudvik' `
    --icon $icon `
    --outputDir $releases `
    @extra
if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed' }
Write-Host "Release written to $releases"
