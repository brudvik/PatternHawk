# PatternHawk

A modern player for tracker modules — MOD, S3M, XM, IT, MPTM, 669, MTM, MED, OKT, AHX, HVL and
everything else libopenmpt understands — for Windows, Linux and macOS. Think Winamp, rebuilt for the
pattern view generation.

Design: https://claude.ai/artifact/Qoj3SJ4rXBDHWZL1ZLkTX8

## Features

- Live pattern view (playing row centred), per-channel level meters, oscilloscope and spectrum
- Click a channel header (or press 1–9) to mute it
- Playlist with repeat (all/one/off) and shuffle, saved between runs
- Library with folder import and instant search (FTS5) over title, artist, file name, sample names and song message;
  views for favourites, recently and most played; filter by format
- Sample/instrument names and song message — where the scene hid its greetings
- Resampling (none/linear/cubic/sinc), Amiga filter emulation, stereo separation, loop
- Zip archives, Amiga-style names (`mod.songname`), drag and drop, mini mode (Ctrl+M)
- Self-updating releases with Velopack

## Architecture

```
src/
  PatternHawk.Domain            Playlist and LibraryModule (no dependencies)
  PatternHawk.Application       CQRS: commands, queries and handlers (source-generated Mediator),
                                ports (IModuleDecoder, IPlaybackEngine, IModuleRepository …)
  PatternHawk.Audio             PlaybackEngine (own audio thread), SDL3 output, spectrum analyzer
  PatternHawk.Decoding.OpenMpt  libopenmpt via P/Invoke (MOD/S3M/XM/IT and ~60 more formats)
  PatternHawk.Decoding.Hively   C# port of the HivelyTracker replayer (AHX, HVL), bit-exact with the C original
  PatternHawk.Infrastructure    SQLite library, zip-aware file reader, JSON playlist/settings
  PatternHawk.Desktop           Avalonia 12 UI (MVVM), Velopack bootstrap
tests/PatternHawk.Tests         xunit: decoders, engine, repository, domain, end-to-end through the mediator
```

User actions are commands and queries sent through the mediator. Realtime data (position, levels,
scope) deliberately bypasses it: the audio thread publishes an immutable `PlaybackSnapshot`, timed to
when its audio is actually heard, and the UI reads it each frame.

Decoders are chosen by priority and header probe: HivelyTracker (100) before libopenmpt (10).

## Building

Requires the .NET 10 SDK.

```powershell
./build/fetch-native.ps1          # Windows: downloads libopenmpt into native/
dotnet test
dotnet run --project src/PatternHawk.Desktop
```

Linux: `sudo apt install libopenmpt0` (or your distro's package). macOS: `brew install libopenmpt`.
SDL3 comes with the ppy.SDL3-CS package for every platform.

`PATTERNHAWK_DATA` overrides the data folder (default: `%LOCALAPPDATA%\PatternHawk`,
`~/.local/share/PatternHawk`, `~/Library/Application Support/PatternHawk`).

To try the generated test modules in the app:

```powershell
$env:PATTERNHAWK_EXPORT_SAMPLES = 'C:\temp\ph-samples'; dotnet test --filter SampleExport
```

## Releases (Velopack)

```powershell
./build/release.ps1 -Version 0.2.0
```

publishes self-contained for the current OS and packs it with `vpk` into `artifacts/releases/<rid>`
(installer, portable zip, full/delta packages, feed). Releases use Velopack's default channel per OS
(`win`, `linux`, `osx`).

To publish a release, push a tag:

```powershell
git tag v0.2.0; git push origin v0.2.0
```

`.github/workflows/release.yml` then tests, packs win-x64, linux-x64 and osx-arm64 on their own runners
(fetching the previous release first so delta updates are made), and uploads all three to one GitHub
release at https://github.com/brudvik/PatternHawk/releases.

Installed apps check https://github.com/brudvik/PatternHawk for updates at start-up and offer
"Update ready – restart". Another feed: build with `-UpdateFeed <url>` or set `PATTERNHAWK_UPDATE_URL`.
When run from the IDE (not installed by Velopack) updating is off.

## Licences

PatternHawk's code: see LICENSE (to be chosen). Third party:
libopenmpt (BSD-3, `native/licenses/libopenmpt`), HivelyTracker replayer (BSD-3, Pete Gordon,
`src/PatternHawk.Decoding.Hively/THIRD-PARTY-LICENSE.txt`), SDL3 (zlib), Avalonia (MIT), Velopack (MIT).
