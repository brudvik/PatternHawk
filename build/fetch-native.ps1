<#
.SYNOPSIS
  Downloads the native libopenmpt binaries for Windows into native/runtimes/<rid>/native.
  Linux and macOS use the system library (apt/dnf: libopenmpt, brew: libopenmpt).
#>
param(
    [string]$Version = '0.8.10'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$tmp = Join-Path ([IO.Path]::GetTempPath()) "patternhawk-openmpt-$Version"
New-Item -ItemType Directory -Force $tmp | Out-Null

$zip = Join-Path $tmp 'dev.zip'
if (-not (Test-Path $zip)) {
    $url = "https://lib.openmpt.org/files/libopenmpt/dev/libopenmpt-$Version+release.dev.windows.vs2022.zip"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $zip
}
$extract = Join-Path $tmp 'dev'
if (Test-Path $extract) { Remove-Item -Recurse -Force $extract }
Expand-Archive -Path $zip -DestinationPath $extract

$map = @{ 'win-x64' = 'amd64'; 'win-arm64' = 'arm64'; 'win-x86' = 'x86' }
foreach ($rid in $map.Keys) {
    $src = Join-Path $extract "bin/$($map[$rid])"
    if (-not (Test-Path $src)) { continue }
    $dst = Join-Path $root "native/runtimes/$rid/native"
    New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item (Join-Path $src '*.dll') $dst -Force
    Write-Host "Copied $rid -> $dst"
}
$lic = Join-Path $root 'native/licenses/libopenmpt'
New-Item -ItemType Directory -Force $lic | Out-Null
Copy-Item (Join-Path $extract 'LICENSE.txt') $lic -Force
Copy-Item (Join-Path $extract 'Licenses/*') $lic -Force
