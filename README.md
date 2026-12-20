<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/dark/patternhawk-combined-dark-1024w.png">
    <img alt="PatternHawk" src="assets/light/patternhawk-combined-light-1024w.png" width="420">
  </picture>
</p>

<p align="center">
  <a href="https://github.com/brudvik/PatternHawk/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/brudvik/PatternHawk?sort=semver"></a>
  <a href="https://github.com/brudvik/PatternHawk/actions/workflows/release.yml"><img alt="Release build" src="https://github.com/brudvik/PatternHawk/actions/workflows/release.yml/badge.svg"></a>
  <a href="https://github.com/brudvik/PatternHawk/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/brudvik/PatternHawk/total"></a>
  <a href="LICENSE"><img alt="Licence" src="https://img.shields.io/github/license/brudvik/PatternHawk"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Platforms" src="https://img.shields.io/badge/platforms-Windows%20%7C%20Linux%20%7C%20macOS-blue">
</p>

<p align="center"><a href="https://www.brudvik.org/prosjekter/patternhawk?utm_source=github.com">Project page on brudvik.org</a></p>

<p align="center">
  <b>A modern player for tracker music.</b><br>
  MOD, S3M, XM, IT, MPTM, AHX, HVL and everything else libopenmpt understands — and game music (NSF, SPC, VGM ...) —
  with a live pattern view,
  instant library search, a mini player — and a demoscene that plays along.<br>
  Think Winamp, rebuilt for the pattern view generation.
</p>

<p align="center">
  <img alt="PatternHawk playing a module: the pattern view with the scene behind it, smart playlists in the side bar and the waveform in the seek bar" src="docs/screenshots/player.png" width="860">
</p>

# PatternHawk

PatternHawk plays the music of the Amiga and PC demoscene the way it was written: you see every note, effect and
channel as it plays, centred on the playing row. Your modules go into a library you can search by title, artist,
file name, sample names and song message. And when you want the full experience, press F11: demo mode turns the
screen into a demo, with thirteen effects that follow the music.

Runs on Windows, Linux and macOS, and updates itself. Download it from
[Releases](https://github.com/brudvik/PatternHawk/releases/latest).

### New in 0.5.2

- Auto-DJ and the radio can run for days without the player growing slower: only the last 50 played
  modules stay in the playlist
- The scroller and scene effects stay smooth after days of music

### New in 0.5.1

- Far less processor time: the scene effects draw at most 60 frames a second, and when the music stops the scene
  behind the notes comes to rest and draws nothing until it starts again; idle, the player uses well under 1%
- Hidden scene effects give back their memory

### New in 0.5.0

- Make a music video (MP4) of a module, as the player shows it, and export each channel to a FLAC of its own
- The Samples tab plays each instrument alone, shows its shape and saves it as WAV
- A renewed mini player, the window opens where it was, and Discord can show what plays as your status
- Many fixes from a review: damaged SID files, the seek bar, keyboard focus in lists, HVSC downloads

### New in 0.4.2

- HVSC's song lengths and tune information (STIL) can be downloaded from the menu, so SID files anywhere get their
  real length and what is known about them
- SID tunes that were silent now play (about one in thirty of a random HVSC sample), $D418 digis on the 6581 are as
  loud as the music around them, and 8580 and 6581 tunes play at the same loudness

### New in 0.4.1

- More SID tunes written in BASIC: machine code that calls Commodore's BASIC routines, and BASIC extensions such
  as the C64 Speech System, now work; 876 of HVSC's 878 BASIC songs play

### New in 0.4.0

- **Commodore 64 SID tunes** (PSID and RSID, up to four SIDs in stereo) on PatternHawk's own cycle-exact C64, with
  the SID chip from Hermit's cRSID, adapted; song lengths from HVSC's Songlengths.md5
- **SID tunes written in BASIC**, which sidplayfp cannot play without Commodore's ROM: they run on Microsoft's
  open-source 6502 BASIC, built for the C64, with a screen editor of PatternHawk's own behind PRINT
- **Accessibility**: screen readers and the keyboard throughout the app
- The README lists every format PatternHawk plays, by where it comes from

### New in 0.3.0

- **Game music**: NSF, SPC, VGM/VGZ, GBS, HES, KSS, AY, SAP and more play next to the modules, through libgme
- **Modland radio**: random modules from all of Modland, nonstop, on a channel of your choice
- **Smart playlists and Auto-DJ**: playlists made from rules, kept filled as they play
- **Sound**: equalizer, reverb and crossfeed, with Amiga 500, Headphones and Living room presets
- **MP3 export** (LAME) next to FLAC and WAV, with tags and cover art, and **batch export** of a whole playlist,
  library view or folder, every track of a game music file as its own file if you like
- **Longest play**: a limit of 3, 5 or 10 minutes per module, with a fade, so looping chiptunes do not go on forever
- **Waveform in the seek bar**

See the [changelog](CHANGELOG.md) for everything.

## Features

### Pattern view, scopes and the scene behind it

<table>
  <tr>
    <td width="55%">
      <ul>
        <li>Live pattern view with the playing row centred, per-channel level meters, oscilloscope and spectrum</li>
        <li>Click a channel header (or press 1–9) to mute it; Shift-click (Shift+1–9) to hear it alone</li>
        <li>Click an entry in the order list to jump there; drag the seek bar and hear where you are as you go</li>
        <li>Modules with several songs (subsongs) get a song picker next to the order list</li>
        <li>A demoscene layer behind the pattern view — 3D starfield, a sine scroller with the module's sample names
            and song message, and the playing row lit like an Amiga copper bar — all following the music</li>
        <li>Off, subtle or strong, from the menu</li>
      </ul>
    </td>
    <td width="45%"><img alt="The menu: language, scene effects, scroller, transition, longest play, sound, MP3 quality and global keys" src="docs/screenshots/menu.png" width="300"></td>
  </tr>
</table>

### Demo mode (F11)

<p align="center">
  <img alt="Demo mode: the hawk swarm has gathered into the PatternHawk hawk" src="docs/screenshots/demo-hawk-swarm.jpg" width="860">
</p>

Full screen, thirteen parts, each with its own colour palette. It opens with the **hawk swarm**: three thousand
glowing particles riding a flow field, which fly together into the PatternHawk hawk, shimmer on the beat, and burst
apart again. ← → change part, P shows the pattern on top, Space pauses, Esc leaves.

<table>
  <tr>
    <td align="center"><img alt="Spectrum terrain" src="docs/screenshots/demo-spectrum-terrain.jpg" width="200"><br><sub>Spectrum terrain</sub></td>
    <td align="center"><img alt="Liquid chrome" src="docs/screenshots/demo-liquid-chrome.jpg" width="200"><br><sub>Liquid chrome</sub></td>
    <td align="center"><img alt="Warp tunnel" src="docs/screenshots/demo-warp-tunnel.jpg" width="200"><br><sub>Warp tunnel</sub></td>
    <td align="center"><img alt="Vector balls" src="docs/screenshots/demo-vector-balls.jpg" width="200"><br><sub>Vector balls</sub></td>
  </tr>
  <tr>
    <td align="center"><img alt="Twister" src="docs/screenshots/demo-twister.jpg" width="200"><br><sub>Twister</sub></td>
    <td align="center"><img alt="Rotozoomer" src="docs/screenshots/demo-rotozoomer.jpg" width="200"><br><sub>Rotozoomer</sub></td>
    <td align="center"><img alt="Metaballs" src="docs/screenshots/demo-metaballs.jpg" width="200"><br><sub>Metaballs</sub></td>
    <td align="center"><img alt="Interference rings" src="docs/screenshots/demo-interference.jpg" width="200"><br><sub>Interference rings</sub></td>
  </tr>
  <tr>
    <td align="center"><img alt="Plasma" src="docs/screenshots/demo-plasma.jpg" width="200"><br><sub>Plasma</sub></td>
    <td align="center"><img alt="Copper bars" src="docs/screenshots/demo-copper-bars.jpg" width="200"><br><sub>Copper bars</sub></td>
    <td align="center"><img alt="Fire" src="docs/screenshots/demo-fire.jpg" width="200"><br><sub>Fire</sub></td>
    <td align="center"><img alt="Kaleidoscope" src="docs/screenshots/demo-kaleidoscope.jpg" width="200"><br><sub>Kaleidoscope</sub></td>
  </tr>
</table>

- The **spectrum terrain** is a synthwave landscape made of the music's spectrum over the last few seconds;
  **liquid chrome** is ray marched drops of mirror metal. Both are PatternHawk originals.
- 90s looks, drawn the way today's machines can: full resolution and high DPI, shaders sampled several times per
  pixel for smooth edges, bloom, dithered gradients. Without a GPU it draws at a lower resolution.
- Seven colour palettes, all worked out from the PatternHawk amber and cyan, fading into each other.
- The sine scroller draws its letters from a font sheet, the way the old scrollers did — and you can paint your own
  (see [Demo mode: font and palettes](#demo-mode-font-and-palettes)).
- The scroller is smart by default: it reads out the song message and greetings hidden in the sample names, but
  when those are only instrument names or filler it just presents the module's title and facts. Switch it to
  everything or off from the menu, or with T in demo mode.

### Library, playlist and mini player

<table>
  <tr>
    <td width="55%">
      <ul>
        <li>Library with folder import and instant search (FTS5) over title, artist, file name, sample names and
            song message; views for favourites, recently and most played, best rated and duplicates; filter by format</li>
        <li>Watched folders: new and removed modules show up in the library by themselves</li>
        <li>Star ratings (Ctrl+1–5), statistics about what you have and what you play</li>
        <li>Find modules online: search all of Modland (or The Mod Archive, with your own API key) and play what you
            find; it is downloaded once and joins the library</li>
        <li>Modland radio: random modules nonstop on a channel (all formats, ProTracker, FastTracker 2, Impulse
            Tracker, Scream Tracker 3, OctaMED, AHX/HVL), narrowed by words if you like; two are always downloaded
            ahead, and each one joins the library</li>
        <li>Playlist with repeat (all/one/off) and shuffle, saved between runs; open and save .m3u playlists</li>
        <li>Smart playlists from rules (formats, artist, text, stars, favourites, never or not lately played,
            length), with Never played, Forgotten favourites and Short tunes to start with; play one shuffled, or let
            Auto-DJ keep the playlist filled from it without repeats</li>
        <li>Longest play: stop a module after 3, 5 or 10 minutes with a fade; with Loop on, short tunes repeat up to
            the limit</li>
        <li>Gapless playback, or a 3 or 8 second crossfade between modules</li>
        <li>Waveform in the seek bar: see the quiet and loud parts, and jump to them</li>
        <li>Sample and instrument names and the song message — where the scene hid its greetings</li>
        <li>Zip archives, Amiga-style names (<code>mod.songname</code>), drag and drop</li>
        <li>Mini player (Ctrl+M) that stays out of the way; click its picture for spectrum, scope, channel meters or
            the demo effect</li>
      </ul>
    </td>
    <td width="45%"><img alt="Mini player" src="docs/screenshots/mini-player.png" width="340"></td>
  </tr>
</table>

<p align="center">
  <img alt="Modland radio: a random Impulse Tracker module from Modland playing, with the RADIO bar over the playlist and the next modules downloaded" src="docs/screenshots/radio.png" width="860"><br>
  <sub>Modland radio: random modules from the whole archive, with the next ones already downloaded</sub>
</p>

<table>
  <tr>
    <td align="center" width="50%"><img alt="The smart playlist editor: formats, artist, text, stars, played and length" src="docs/screenshots/smart-playlist.png" width="400"><br><sub>A smart playlist: never played AHX and HVL tunes, counted as you choose</sub></td>
    <td align="center" width="50%"><img alt="Export many: format, every track as its own file, and the target folder" src="docs/screenshots/batch-export.png" width="400"><br><sub>Batch export of the playlist, a library view or a folder</sub></td>
  </tr>
</table>

### Sound

<table>
  <tr>
    <td width="55%">
      <img alt="Game music: a Mega Drive VGZ playing, with its waveform in the seek bar" src="docs/screenshots/game-music.png" width="460"><br>
      <sub>Game music from the Mega Drive, played by libgme</sub>
    </td>
    <td width="45%"><img alt="The Sound window: preset, five-band equalizer, reverb, room size, crossfeed and the Amiga 500 output filter" src="docs/screenshots/sound.png" width="360"></td>
  </tr>
</table>

- Resampling: none, linear, cubic or sinc; Amiga filter emulation; stereo separation; loop
- SOUND in the menu: a five-band equalizer, reverb and crossfeed, with presets for an Amiga 500 (its 4.4 kHz output
  filter), headphones (crossfeed, so hard-panned Amiga channels no longer sit in one ear) and a living room; Adjust ...
  opens sliders you hear as they move. Playback only: exports keep the module's own sound
- libopenmpt for MOD, S3M, XM, IT, MPTM, 669, MTM, MED, OKT and about sixty more formats
- AHX and HVL played by PatternHawk's own C# port of the HivelyTracker replayer, bit-exact with the original
- Game music through Game_Music_Emu (libgme): NSF and NSFE (NES), SPC (SNES), VGM and VGZ (Mega Drive, Master
  System and more), GBS (Game Boy), GYM, HES (PC Engine), KSS (MSX), AY (Spectrum, Amstrad) and SAP (Atari);
  every track of a multi-track file is a subsong
- Commodore 64 SID tunes (PSID and RSID, up to four SIDs in stereo) on PatternHawk's own cycle-exact C64, with the
  SID chip ported from Hermit's cRSID and adapted (a new mixer for $D418 digis and the 8580); song lengths from
  HVSC's Songlengths.md5 and what HVSC's STIL knows about each tune (the song it covers, its composer, comments) in
  the tune's message, from an unpacked HVSC next to the tunes or downloaded from hvsc.de with one button in the menu
  (for SID files anywhere, found by their checksum). Tunes written in BASIC
  (RSID with the BASIC flag, 589 in HVSC) run on Microsoft's open-source 6502 BASIC, built for the C64 without any
  Commodore ROM, with PatternHawk's own screen editor behind PRINT, where sidplayfp needs Commodore's BASIC ROM
- Export a module to FLAC (lossless, PatternHawk's own encoder), MP3 (LAME, 192–320 kbps, gapless) or WAV from the
  library or playlist, tagged with title, artist and song message and with the logo as cover; or a whole playlist,
  library view or folder at once, optionally with every track of a game music file as its own file

### And also

<table>
  <tr>
    <td width="55%">
      <ul>
        <li>English and Norwegian user interface, switched live from the menu</li>
        <li>Media keys and the system's now-playing panel: the Windows media overlay, MPRIS on Linux, Now Playing on
            macOS; global keys (Ctrl+Alt+Home and friends) and taskbar buttons with progress on Windows</li>
        <li>A crash log on your own computer (About ▸ Crash logs) to attach to a bug report</li>
        <li>Its own title bar, drawn to match the rest of the design</li>
        <li>About dialog with the licence text of every component the app ships</li>
        <li>Self-updating releases with Velopack</li>
      </ul>
    </td>
    <td width="45%"><img alt="About PatternHawk, with third-party licences" src="docs/screenshots/about.png" width="380"></td>
  </tr>
</table>

### Keyboard

| Key | Action |
| --- | --- |
| Space | Play / pause |
| Ctrl+← / Ctrl+→ | Previous / next module |
| 1–9 | Mute or unmute a channel |
| Shift+1–9 · Shift-click | Solo a channel; again to hear all |
| Ctrl+1–5 · Ctrl+0 | Give the playing module stars · clear them |
| Ctrl+M | Mini player |
| F11 | Demo mode |
| ← → · P · T · Esc | In demo mode: change part · pattern on top · scroller text · leave |
| Ctrl+Alt+Home · End · PgUp · PgDn | Anywhere, even when another program has focus: play/pause · stop · previous · next (Ctrl+Option on a Mac; on Linux bind keys to `playerctl` instead) |
| Media keys | Play/pause, stop, previous, next, also from the system's now-playing panel |

## Formats

Everything PatternHawk plays, grouped by where the format comes from. The modules are played by libopenmpt, which
can add formats with new versions; the list below is that of libopenmpt 0.8, which the Windows build ships
(on Linux and macOS the system's libopenmpt decides). AHX/HVL and SID are played by
PatternHawk's own C# code, the game music by libgme.

### Amiga

| Format | Extensions | Played by |
|---|---|---|
| ProTracker, NoiseTracker, SoundTracker and their variants | mod, m15, stk, st26, ice, nst, fst, pt36, unic | libopenmpt |
| OctaMED / MED | med | libopenmpt |
| Oktalyzer | okt | libopenmpt |
| DigiBooster 1.x and DigiBooster Pro | digi, dbm | libopenmpt |
| SoundFX and MultiMedia Sound | sfx, sfx2, mms | libopenmpt |
| Future Composer 1.0–1.4 | fc, fc13, fc14, smod | libopenmpt |
| Game Music Creator | gmc | libopenmpt |
| PumaTracker | puma | libopenmpt |
| Face The Music | ftm | libopenmpt |
| Soundtracker Pro II | stp | libopenmpt |
| Symphonie and Symphonie Pro | symmod | libopenmpt |
| Images Music System | ims | libopenmpt |
| AHX and HivelyTracker | ahx, hvl | PatternHawk (C# port of the HivelyTracker replayer) |

### Commodore 64

| Format | Extensions | Played by |
|---|---|---|
| SID tunes (PSID and RSID, 1 to 4 SIDs) | sid | PatternHawk (own C64; SID chip from cRSID by Hermit, adapted) |
| SID tunes written in BASIC (RSID with the BASIC flag) | sid | PatternHawk, on Microsoft's 6502 BASIC (tools/msbasic) |

### Atari ST and Falcon

| Format | Extensions | Played by |
|---|---|---|
| TCB Tracker | tcb | libopenmpt |
| Digital Tracker / Digital Home Studio | dtm | libopenmpt |
| Graoumf Tracker 1 and 2 | gtk, gt2 | libopenmpt |

### Acorn Archimedes

| Format | Extensions | Played by |
|---|---|---|
| Digital Symphony | dsym | libopenmpt |

### PC (DOS and Windows)

| Format | Extensions | Played by |
|---|---|---|
| Scream Tracker 2 and 3, Scream Tracker Music Interface Kit | stm, s3m, stx | libopenmpt |
| FastTracker 2 | xm | libopenmpt |
| Impulse Tracker | it | libopenmpt |
| OpenMPT | mptm | libopenmpt |
| MultiTracker | mtm | libopenmpt |
| Composer 669 / UNIS 669, Composer 667, Composer 670 (CDFM) | 669, 667, c67 | libopenmpt |
| UltraTracker | ult | libopenmpt |
| Farandole Composer | far | libopenmpt |
| PolyTracker | ptm | libopenmpt |
| DigiTrakker | mdl | libopenmpt |
| X-Tracker | dmf | libopenmpt |
| Extreme's Tracker and Velvet Studio | ams | libopenmpt |
| Imago Orpheus | imf | libopenmpt |
| General Digital Music | gdm | libopenmpt |
| Disorder Tracker 2 | plm | libopenmpt |
| Real Tracker 2 | rtm | libopenmpt |
| MadTracker 2 | mt2 | libopenmpt |
| Mod's Grave | wow | libopenmpt |
| Chuck Biscuits / Black Artist | cba | libopenmpt |
| Davey W. Taylor's FM Tracker | fmt | libopenmpt |
| Astroidea XMF | xmf | libopenmpt |
| EasyTrax | etx | libopenmpt |
| DSIK and Dynamic Studio | dsm | libopenmpt |
| Game formats: ASYLUM and DSMI AMF (Crusader and others), Epic MegaGames MASI (PSM), Jazz Jackrabbit 2 (J2B), Psycho Pinball and Micro Machines 2 (MUS) | amf, psm, j2b, mus | libopenmpt |

### Game consoles and home computers (game music)

| System | Extensions | Played by |
|---|---|---|
| NES / Famicom | nsf, nsfe | libgme |
| Super Nintendo | spc | libgme |
| Sega Mega Drive / Genesis, Master System, Game Gear and others | vgm, vgz, gym | libgme |
| Game Boy | gbs | libgme |
| PC Engine / TurboGrafx-16 | hes | libgme |
| MSX | kss | libgme |
| ZX Spectrum and Amstrad CPC | ay | libgme |
| Atari 8-bit | sap | libgme |

### Packed modules and containers

| Format | Extensions | Played by |
|---|---|---|
| MO3 (modules with MP3/Ogg samples), OggMod XM | mo3, oxm | libopenmpt |
| Unreal music packages (Unreal, Unreal Tournament, Deus Ex) | umx | libopenmpt |
| Packed Amiga modules: MMCMP, XPK, PowerPacker | mmcmp, xpk, ppm | libopenmpt |
| Zip archives with modules in them | zip | PatternHawk (unpacks, then plays what is inside) |

Amiga-style names with the format first (`mod.title`, `ahx.title`) are recognised too.

## Architecture

```
src/
  PatternHawk.Domain            Playlist and LibraryModule (no dependencies)
  PatternHawk.Application       CQRS: commands, queries and handlers (source-generated Mediator),
                                ports (IModuleDecoder, IPlaybackEngine, IModuleRepository …)
  PatternHawk.Audio             PlaybackEngine (own audio thread), SDL3 output, spectrum analyzer
  PatternHawk.Decoding.OpenMpt  libopenmpt via P/Invoke (MOD/S3M/XM/IT and ~60 more formats)
  PatternHawk.Decoding.Hively   C# port of the HivelyTracker replayer (AHX, HVL), bit-exact with the C original
  PatternHawk.Decoding.Gme      Game_Music_Emu (libgme) via function pointers: NSF, SPC, VGM, GBS and more
  PatternHawk.Decoding.Sid      C64 SID tunes: cycle-exact 6510, CIA, VIC-II timing, SID chip from cRSID (adapted)
  PatternHawk.Infrastructure    SQLite library, zip-aware file reader, JSON playlist/settings, online catalogs
                                (Modland, The Mod Archive), FLAC/WAV writers and the LAME MP3 encoder
  PatternHawk.Desktop           Avalonia 12 UI (MVVM), Velopack bootstrap
tests/PatternHawk.Tests         xunit: decoders, engine, repository, domain, end-to-end through the mediator
tools/msbasic                   Microsoft's 6502 BASIC 1.1 built for the C64 (assembler, configuration, tests),
                                embedded in the SID player for tunes written in BASIC
```

User actions are commands and queries sent through the mediator. Realtime data (position, levels,
scope) deliberately bypasses it: the audio thread publishes an immutable `PlaybackSnapshot`, timed to
when its audio is actually heard, and the UI reads it each frame.

Decoders are chosen by priority and header probe: HivelyTracker (100), SID (60), libgme (50), then libopenmpt (10).
LAME and libgme are loaded at run time when present, so the app runs without them, only without MP3 export or
game music.

## Building

Requires the .NET 10 SDK.

```powershell
./build/fetch-native.ps1          # Windows: downloads libopenmpt into native/
./build/fetch-lame.ps1            # Windows: builds the LAME MP3 encoder from source (needs the C++ build tools)
./build/fetch-gme.ps1             # Windows: builds libgme (game music) from source, the same way
dotnet test
dotnet run --project src/PatternHawk.Desktop
```

Linux: `sudo apt install libopenmpt0 libmp3lame0 libgme0` (or your distro's packages). macOS:
`brew install libopenmpt lame game-music-emu`. Without LAME everything works except MP3 export, which is then not
offered; without libgme the game music formats are not offered.
SDL3 comes with the ppy.SDL3-CS package for every platform.

`PATTERNHAWK_DATA` overrides the data folder (default: `%LOCALAPPDATA%\PatternHawk`,
`~/.local/share/PatternHawk`, `~/Library/Application Support/PatternHawk`).

To try the generated test modules in the app:

```powershell
$env:PATTERNHAWK_EXPORT_SAMPLES = 'C:\temp\ph-samples'; dotnet test --filter SampleExport
```

## Releases (Velopack)

```powershell
./build/release.ps1 -Version 0.3.0
```

publishes self-contained for the current OS and packs it with `vpk` into `artifacts/releases/<rid>`
(installer, portable zip, full/delta packages, feed). Releases use Velopack's default channel per OS
(`win`, `linux`, `osx`).

To publish a release, push a tag:

```powershell
git tag v0.3.0; git push origin v0.3.0
```

`.github/workflows/release.yml` then tests, packs win-x64, linux-x64 and osx-arm64 on their own runners
(fetching the previous release first so delta updates are made), and uploads all three to one GitHub
release at https://github.com/brudvik/PatternHawk/releases.

Installed apps check https://github.com/brudvik/PatternHawk for updates at start-up and offer
"Update ready – restart". Another feed: build with `-UpdateFeed <url>` or set `PATTERNHAWK_UPDATE_URL`.
When run from the IDE (not installed by Velopack) updating is off.

## Demo mode: font and palettes

The scroller font is `src/PatternHawk.Desktop/Assets/Scroller/font.png`, a grid of letters, with its layout in
`font.json` beside it: cell size, columns, baseline, cap height and the characters in the order they appear. Each
letter is as wide as its pixels. Lower case falls back to the capitals, and accented letters to the plain ones.

- Paint the sheet in grey and PatternHawk colours it with the current palette (`"colorize": true`), or paint it in
  your own colours and set `"colorize": false`.
- A small pixel font (say 16 × 16 cells) is scaled up sharp; a large sheet is scaled smoothly.
- The built-in sheet is made from Inter Bold. To make it again:
  `$env:PATTERNHAWK_EXPORT_FONT = (Get-Location); dotnet test --filter Export_scroller_font`.

The palettes are in `Scene/ScenePalette.cs`, worked out from the brand amber and cyan in HSL (analogous,
complementary, triad and more). The shader effects are SkSL in `Scene/Shaders.cs`; the hawk swarm, spectrum
terrain and vector balls are drawn with SkiaSharp on the CPU.

## Languages

All user interface text lives in `src/PatternHawk.Desktop/Localization`: `Strings.resx` (English) and
`Strings.nb.resx` (Norwegian bokmål), with the same keys. XAML uses `{l:Tr Key}`; code uses
`Loc.Instance.Get(key)` / `Format(key, …)`. The choice is saved in `settings.json` (`language`: `en` or `nb`);
without one, Norwegian systems start in Norwegian and everything else in English. To add a language,
add `Strings.<code>.resx`, list the code in `Loc.Languages`, `SetLanguageHandler.Supported` and
`SatelliteResourceLanguages`, and add a menu item.

## Brand

The logo, mark and icons are in `assets/` (dark and light variants). `build/tools/import-brand.ps1`
turns them into the app's `Assets/Brand.axaml` (vector logos), `.ico`, `.icns`, `.png` and installer splash.

Design: https://claude.ai/artifact/Qoj3SJ4rXBDHWZL1ZLkTX8

## Changelog

See [CHANGELOG.md](CHANGELOG.md).

## Licences

[Terms of use](docs/TERMS.md) · [Privacy policy](docs/PRIVACY.md)

PatternHawk is © 2026 Kjell Arne Brudvik (kjell.arne@brudvik.org), released under the [MIT licence](LICENSE).

The third-party licence texts are in `src/PatternHawk.Desktop/Licenses`. They are shown in the app's About
dialog and shipped in the `licenses` folder next to the program: libopenmpt (BSD-3-Clause, with mpg123 LGPL-2.1,
libogg, libvorbis and zlib in the Windows build), HivelyTracker replayer (BSD-3-Clause, Pete Gordon),
cRSID by Hermit (its licence asks to credit him; PatternHawk's port and changes are MIT), Microsoft's 6502 BASIC
1.1 (MIT; built for the C64 by PatternHawk's tools/msbasic),
SDL 3 (zlib), SDL3-CS, Avalonia, SkiaSharp, HarfBuzzSharp, .NET Community Toolkit, Mediator, Microsoft.Data.Sqlite,
Velopack and .NET (MIT), SQLitePCLRaw (Apache-2.0), SQLite (public domain) and the Inter typeface (OFL-1.1).
