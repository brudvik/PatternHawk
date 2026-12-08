<#
.SYNOPSIS
  Builds Game_Music_Emu (libgme.dll) for Windows from the official source into native/runtimes/<rid>/native, with
  the static C runtime so it needs nothing else. It plays NSF, NSFE, SPC, VGM, VGZ, GBS, GYM, HES, KSS, AY and SAP.
  The YM2612 emulator is Nuked (LGPL, like the rest), not MAME (GPL). Built without zlib: PatternHawk unpacks
  VGZ itself. Linux and macOS use the system library (apt: libgme0, brew: game-music-emu).
  Needs the Visual Studio C++ build tools; an architecture whose compiler is missing is skipped.
#>
param(
    [string]$Version = '0.6.6',
    [string]$Sha256 = 'e24407e28b0f9cff49fe725c9b5f71c0d6afd85176e907a3413188dc8dc142b7',
    [string[]]$Rids = @('win-x64', 'win-arm64', 'win-x86')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$tmp = Join-Path ([IO.Path]::GetTempPath()) "patternhawk-gme-$Version"
New-Item -ItemType Directory -Force $tmp | Out-Null

$archive = Join-Path $tmp "libgme-$Version-src.tar.gz"
if (-not (Test-Path $archive)) {
    $url = "https://github.com/libgme/game-music-emu/releases/download/$Version/libgme-$Version-src.tar.gz"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $archive -UserAgent 'PatternHawk-build'
}
$hash = (Get-FileHash $archive -Algorithm SHA256).Hash
if ($hash -ne $Sha256) {
    Remove-Item $archive
    throw "libgme-$Version-src.tar.gz has SHA-256 $hash, expected $Sha256"
}
$src = Join-Path $tmp "libgme-$Version"
if (Test-Path $src) { Remove-Item -Recurse -Force $src }
tar -xzf $archive -C $tmp
if ($LASTEXITCODE -ne 0) { throw 'Could not unpack the libgme source' }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'The Visual Studio C++ build tools were not found' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvarsall.bat'
$env:PATH = "$(Split-Path $vswhere);$env:PATH" # vcvarsall calls vswhere itself

# Every emulator, with the LGPL YM2612 core only.
$files = Get-ChildItem (Join-Path $src 'gme') -Filter *.cpp |
    Where-Object { $_.Name -notin 'Ym2612_MAME.cpp', 'Ym2612_GENS.cpp' } |
    ForEach-Object { "gme\$($_.Name)" }
$files += 'gme\ext\emu2413.c'

$host_ = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$arch = @{ 'win-x64' = 'x64'; 'win-arm64' = 'arm64'; 'win-x86' = 'x86' }
foreach ($rid in $Rids) {
    $target = $arch[$rid]
    $vcarch = if ($target -eq $host_) { $target } else { "${host_}_$target" }
    $out = Join-Path $tmp "out-$rid"
    New-Item -ItemType Directory -Force $out | Out-Null
    $cmd = "call `"$vcvars`" $vcarch >nul && cd /d `"$src`" && " +
        "cl /nologo /O2 /MT /LD /W0 /EHsc /DBLARGG_BUILD_DLL /DVGM_YM2612_NUKED /DBLARGG_LITTLE_ENDIAN=1 /DNDEBUG " +
        "/D_CRT_SECURE_NO_WARNINGS /Igme $($files -join ' ') /Fo`"$out\\`" /Fe`"$out\libgme.dll`" /link /NOLOGO"
    # stderr is merged inside cmd, so Windows PowerShell does not turn compiler chatter into errors.
    cmd /c "$cmd 2>&1" | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path "$out\libgme.dll")) {
        Write-Warning "Could not build libgme for $rid (are the $target C++ tools and libraries installed?)"
        continue
    }
    $dst = Join-Path $root "native/runtimes/$rid/native"
    New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item "$out\libgme.dll" $dst -Force
    Write-Host "Built $rid -> $dst"
}

exit 0 # an architecture that was skipped is not a failure
