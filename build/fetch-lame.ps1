<#
.SYNOPSIS
  Builds the LAME MP3 encoder library (libmp3lame.dll) for Windows from the official source into
  native/runtimes/<rid>/native, with the static C runtime so it needs nothing else. LAME has no official Windows
  binaries. Linux and macOS use the system library (apt: libmp3lame0, brew: lame).
  Needs the Visual Studio C++ build tools; an architecture whose compiler is missing is skipped.
#>
param(
    [string]$Version = '3.100',
    [string]$Sha256 = 'ddfe36cab873794038ae2c1210557ad34857a4b6bdc515785d1da9e175b1da1e',
    [string[]]$Rids = @('win-x64', 'win-arm64', 'win-x86')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$tmp = Join-Path ([IO.Path]::GetTempPath()) "patternhawk-lame-$Version"
New-Item -ItemType Directory -Force $tmp | Out-Null

$archive = Join-Path $tmp "lame-$Version.tar.gz"
if (-not (Test-Path $archive)) {
    $url = "https://downloads.sourceforge.net/project/lame/lame/$Version/lame-$Version.tar.gz"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $archive -UserAgent 'PatternHawk-build'
}
$hash = (Get-FileHash $archive -Algorithm SHA256).Hash
if ($hash -ne $Sha256) {
    Remove-Item $archive
    throw "lame-$Version.tar.gz has SHA-256 $hash, expected $Sha256"
}
$src = Join-Path $tmp "lame-$Version"
if (Test-Path $src) { Remove-Item -Recurse -Force $src }
tar -xzf $archive -C $tmp
if ($LASTEXITCODE -ne 0) { throw 'Could not unpack the LAME source' }
Copy-Item (Join-Path $src 'configMS.h') (Join-Path $src 'config.h')
# The export list without the mpg123-based decoder, which is not built.
Get-Content (Join-Path $src 'include\lame.def') | Where-Object { $_ -notmatch '^\s*(hip_|lame_decode)' } |
    Set-Content (Join-Path $src 'encoder.def') -Encoding ascii

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'The Visual Studio C++ build tools were not found' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvarsall.bat'
$env:PATH = "$(Split-Path $vswhere);$env:PATH" # vcvarsall calls vswhere itself

# The encoder library only: no frontend, no mpglib decoder.
$files = 'bitstream encoder fft gain_analysis id3tag lame mpglib_interface newmdct presets psymodel quantize ' +
    'quantize_pvt reservoir set_get tables takehiro util vbrquantize VbrTag version' -split ' ' |
    ForEach-Object { "libmp3lame\$_.c" }
$files += 'libmp3lame\vector\xmm_quantize_sub.c'

$host_ = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$arch = @{ 'win-x64' = 'x64'; 'win-arm64' = 'arm64'; 'win-x86' = 'x86' }
foreach ($rid in $Rids) {
    $target = $arch[$rid]
    $vcarch = if ($target -eq $host_) { $target } else { "${host_}_$target" }
    $out = Join-Path $tmp "out-$rid"
    New-Item -ItemType Directory -Force $out | Out-Null
    $cmd = "call `"$vcvars`" $vcarch >nul && cd /d `"$src`" && " +
        "cl /nologo /O2 /MT /LD /W0 /DHAVE_CONFIG_H /DNDEBUG /D_CRT_SECURE_NO_WARNINGS /I. /Iinclude /Ilibmp3lame " +
        "$($files -join ' ') /Fo`"$out\\`" /Fe`"$out\libmp3lame.dll`" /link /DEF:encoder.def /NOLOGO"
    # stderr is merged inside cmd, so Windows PowerShell does not turn compiler chatter into errors.
    cmd /c "$cmd 2>&1" | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path "$out\libmp3lame.dll")) {
        Write-Warning "Could not build libmp3lame for $rid (are the $target C++ tools and libraries installed?)"
        continue
    }
    $dst = Join-Path $root "native/runtimes/$rid/native"
    New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item "$out\libmp3lame.dll" $dst -Force
    Write-Host "Built $rid -> $dst"
}

exit 0 # an architecture that was skipped is not a failure
