# Changelog

All notable changes to PatternHawk are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.5.2] - 2026-12-20

### Fixed

- With Auto-DJ or the radio on for days, the player used more and more processor time: the playlist they fill
  grew for as long as it ran, and every change of module handled all of it. Now only the last 50 played modules
  stay in the list before the one playing.
- The playlist on screen is no longer made anew each time a module follows another: only what changed is
  updated (usually the two entries whose "now playing" mark moved).
- After days of music, the scroller and the scene effects no longer move in jerks: their clock is set back when a
  new module starts, before it runs out of precision.

## [0.5.1] - 2026-12-15

### Changed

- The scene effects use far less processor time: at most 60 frames a second (screens faster than that no longer
  draw more), and 30 while the window is in the background.
- When the music stops, the scene behind the notes comes to rest: it slows to a halt as the stars and the scroller
  fade out, and then draws nothing at all until the music starts again, when it fades back in. Demo mode goes on,
  at 20 frames a second.
- Paused or stopped, the player hardly uses the processor: the spectrum falls to rest, and the pattern view,
  meters and scope are no longer redrawn 60 times a second while nothing changes.
- The pattern view draws each frame with less work: channel names, row numbers and the copper bar are made once
  and kept, instead of anew for every frame.
- A scene effect that is hidden (the mini player's while the full window shows, demo mode after it is left, the
  pattern view's when switched off) gives back the memory it draws in, and makes it again when shown.

### Fixed

- Looking for Discord on Windows no longer opens its connection just to see whether it is there (Discord logged
  that as a stray connection that timed out).

## [0.5.0] - 2026-12-08

### Added

- The mini player, renewed: the same seek bar as the full window (the waveform, and the length beside it); title,
  artist, format and position in a frame like the pattern view's, with the same scene effects behind; a title too
  long for it scrolls; a format line ("XM · 8 channels") with the subsong buttons for tunes that have several; the
  mouse wheel sets the volume and shows it; double-click the frame for the full view, or drag it to move the
  window; and a pin button that chooses whether it stays on top of other windows (saved).
- The Samples tab plays each instrument on its own, as a tracker does when a note is entered: ▶ plays it at C-5
  beside the music (held, then released, so an envelope fades as written), its shape shows in the row, and WAV saves
  it as heard. For the formats libopenmpt plays (MOD, XM, S3M, IT and the rest); in a module with instruments, the
  instruments.
- Export each channel as FLAC (right-click a module in the playlist or library, or the Channels menu): every
  channel to a file of its own, the others muted, in a folder named after the module; channels that stay silent all
  song are left out. For remixing, or to hear how a module is built. Every format whose channels can be muted.
- Export as video (MP4, 720p, 30 frames a second): a music video of a module as the player shows it, the title,
  the pattern scrolling over the demoscene effects, the spectrum, the time and a progress line, with its sound (AAC).
  Modules without patterns (SID, game music) show their channels' levels and the waveform. Made faster than real
  time, out of sight, and can be stopped from the status line. On Windows with its own Media Foundation; on Linux and
  macOS with an installed ffmpeg (nothing is shipped for it).
- Discord: show what plays as your status ("Listening to PatternHawk", with the title, artist, format and time),
  chosen in the ☰ menu and off until you turn it on. It talks to the Discord app on the same computer and finds it
  again if it starts later or restarts.
- PatternHawk opens where it was: the window's place and size, whether it was maximized, the mini player's place,
  and whether it was in the mini player. A place on a screen that is gone is not used.

### Changed

- The previous, play and next buttons in the mini player have more room between them.
- The rating stars sit at the right end of the "Now playing" line, so the line with the artist and file name below
  has more room.

### Fixed

- Leaving the mini player brings a maximized window back maximized, not as a window the size of the screen.
- A SID tune written in BASIC played garbage or nothing when it was started again (seeking back, or choosing its
  song again) after its program had ended.
- SID files with damaged headers are handled safely: a header naming free memory over the tune itself, or in ROM or
  I/O, no longer places the player there; a SID address named twice makes one chip, not a silent extra one; a
  WebSID header cannot ask for thousands of chips; version 1 files no longer read version 2 fields from their
  padding; a tune that leaves no memory free for the player is refused instead of failing silently.
- One damaged line in a Songlengths.md5 no longer makes every SID tune below it fail to open for the rest of the
  session, and a song length or STIL file that could not be read (locked by a virus scan, a network share away) is
  read again for the next tune instead of being treated as empty.
- The C64's time-of-day clock starts from the same state every time a SID song starts.
- The download of HVSC's song lengths and STIL could hang for ever on a connection that stopped sending, with its
  button stuck until the app was restarted; it now gives up after a minute without data, refuses a file larger than
  any HVSC document, and replaces the two files together even while a SID tune is reading them (before, one could
  be new and the other old).
- The seek bar no longer gets stuck mid-drag when another window takes the mouse (after which every move over it
  sought), and a right or middle click on it no longer seeks.
- Setting a favourite or rating from the keyboard, or removing an entry, keeps the selection and the keyboard focus
  in the library and the playlist (after a removal, on the entry now in its place); before, F or Delete then did
  nothing and a screen reader started again from the top.
- Delete held down or pressed twice fast in the playlist removed the next entry too; Enter or a double click played
  twice.
- The stars no longer show another module's rating after two quick changes of module or a rating set as a module
  starts, and a star that could not be set no longer stays lit.
- Shuffle could show off while it was on, if the playlist refreshed while the setting was saved.
- The pattern view's hint and the radio channel's name follow a change of language.
- Finding duplicates runs once at a time, shows its errors, and reports its result only while the Duplicates view
  is open; a late progress report no longer covers the result of an import or a batch export.

## [0.4.2] - 2026-12-08

### Added

- HVSC's song lengths and tune information for SID tunes can be downloaded from the menu ("C64 song lengths and
  info"): PatternHawk fetches Songlengths.md5 and STIL.txt from hvsc.de, the High Voltage SID Collection's own
  site, into its data folder, and says which HVSC release it has. They may not be shipped with the app. SID files
  anywhere then get their real length, found by their checksum, not only those in an unpacked HVSC.
- What HVSC's STIL says about a SID tune is shown in its message: the song it covers and who wrote that, and
  comments, for the whole file and for the song playing. It comes from the downloaded STIL.txt or from the
  DOCUMENTS folder of an unpacked HVSC.

### Fixed

- About one SID tune in thirty was silent: those whose init clears the cassette buffer ($0334-$03BF), where
  PatternHawk put the small driver that calls the tune's play routine. The driver now goes where the PSID format
  says, into the largest free run of pages in $0400-$9FFF or $C000-$CFFF outside the tune, as sidplayfp does. Of 300
  tunes picked at random from HVSC, 10 were silent before and one nearly so; none are now.
- SID digis played through the volume register were three to five times too quiet on the 6581 (speech such as
  Impossible Mission's was nearly gone), and 8580 tunes were about a quarter louder than 6581 tunes. Both are now
  measured against sidplayfp on 300 HVSC tunes: digis play as loud as the music around them, tunes that mix digis
  and voices follow it more closely, and the two chip models play at the same loudness.
- More RSID tunes play: those whose interrupt handler ends where the C64's KERNAL scans the keyboard ($EA7B), and
  those whose init returns after putting their own code under the KERNAL (Hot Rod by Jeroen Tel). Init now returns
  to an idle loop in free memory, as on sidplayfp. Of 700 more tunes picked at random from HVSC, these were the five
  that stayed silent; all five play now.

## [0.4.1] - 2026-12-08

### Added

- More SID tunes written in BASIC play: of HVSC 85's 878 BASIC songs (the two "Randomly generated music" files
  left out), 876 now make sound in their first two minutes, up from 867. Machine code in them that calls Commodore's BASIC routines by their
  address (to read the arguments after SYS, for one) reaches the same routines in Microsoft's BASIC, and BASIC
  extensions that add their own statements and number forms work, so the music language of Music Expansion Demo
  and the C64 Speech System in Beat Dis and Walk This Way play too. Of the other two, one sets the volume at
  the wrong address, and one spends minutes reading its notes before the first one sounds.

### Fixed

- A BASIC tune that copies the top of memory (as packed programs do when they unpack) no longer prints rubbish
  and ends the song at once: the KERNAL calls are taken only when the CPU runs them, not when a program reads those
  bytes. Allt Som Jag by Ulf Tidstrand plays because of this.

- Changing Loop or the length limit quickly in a row no longer risks the playlist keeping its old lengths: two
  changes applied at the same moment could each miss the other.

## [0.4.0] - 2026-12-08

### Added

- Commodore 64 SID tunes (.sid, PSID and RSID) play next to the modules and game music. Each song in a file is a
  subsong, each SID voice a channel that can be muted, and tunes for two, three or four SIDs play in stereo.
  PatternHawk plays them on its own cycle-exact C64 (6510 CPU, CIA timers, VIC-II raster and bad lines), so tunes
  that run their own interrupts, sample players and raster tricks (RSID) work, not only the classic ones. The SID
  chip is ported from cRSID by Hermit, with a new mixer that makes $D418 sample playback and 8580 tunes sound as
  they should. Compared with sidplayfp on 45 hard tunes from HVSC (sample players, raster tricks, tunes that
  run code inside the CIA's timer registers), all that sidplayfp can play play the same notes.
- SID tunes written in BASIC (RSID with the BASIC flag; 589 of them in HVSC) play too, which sidplayfp cannot do
  without Commodore's BASIC ROM. PatternHawk runs them on Microsoft's open-source 6502 BASIC 1.1, built for the
  C64's memory map by PatternHawk's own assembler and configuration in tools/msbasic, with no Commodore ROM:
  its tokens and all of page zero are those of C64 BASIC V2, SYS works as on a C64 (including SYS 42926, which
  HVSC's tunes with several songs use to read the song number), and TI counts the KERNAL's jiffies. PRINT goes to a
  screen editor of PatternHawk's own, so tunes that read their notes back from the screen, or move the screen onto
  the SID and PRINT into its registers, play too, and PRINT takes about as long as on a C64. When the program ends,
  a player it left in the interrupt or a note it left on plays on at READY, as on a C64; without a known length the
  song ends when the program has and the SID is silent. Of HVSC 85's BASIC tunes nearly all play (those that do
  not use BASIC extensions or call Commodore's ROM from machine code), and those that end by themselves end within
  a few per cent of HVSC's lengths.
- Song lengths for SID tunes come from HVSC's Songlengths.md5 when it lies next to the tunes (as in an unpacked
  HVSC) or in PatternHawk's data folder; other tunes play three minutes and fade.
- Open files offers every format PatternHawk plays, game music and SID included, and the hint in an empty player
  names them.

### Accessibility

- The context menus of the playlist, the library and the smart playlists open from the keyboard too: Shift+F10 or
  the Menu key on the selected entry. The hint under the smart playlists says so.
- Enter plays the selected entry in the playlist and the library, and the selected result in Find modules online
  (where it used to search again). Delete removes the selected entry from the playlist, or from the library in the
  library list, and F makes the selected library module a favourite or not. The context menus show these keys.
- Screen readers read list entries as words instead of a jumble of field names: "Title, artist, MOD, 3:41, now
  playing" in the playlist; the library adds "favourite" and the stars ("4 stars"); smart playlists say
  "Auto-DJ on" while Auto-DJ draws from them; search results and the third-party list in About read the same way.
- The seek bar is a slider for screen readers, read as "1:23 of 4:56", and works from the keyboard: ← and → move
  5 seconds, Page Up and Page Down 30 seconds, Home and End to the start and end (Ctrl+← and Ctrl+→ still change
  track). It shows its position and a frame while it has keyboard focus.
- The choices in the ☰ menu, the online search, batch export, the smart playlist editor and the Sound window are
  radio buttons in named groups, so screen readers say which one is chosen; they look as before. The star choices in
  the smart playlist editor are read as "3 stars or more" and so on.
- The order list is keyboard operable: one Tab stop, ← → Home End move between the orders, Enter or Space jumps.
  Each order is read as "Order 0A, pattern 1F", and the one playing adds "now playing".
- A Channels button under the pattern view mutes or solos any channel from a menu, also past the ninth (keys 1–9
  and Shift+1–9 still work). Muting, unmuting and solo are announced in the status line ("Channel 3 muted").
- Screen readers announce the status line, the batch export and online search status, the smart playlist's number
  of matches and the Auto-DJ and radio names as they change. Long jobs (exports, library scans, the duplicate
  search) are announced at the start, each quarter or every 15 seconds and at the end, not at every step; a batch
  export's failures are announced at once.
- Names for what had none or the same one: the progress bars, the smart playlist editor's fields, the batch export
  folder, the lists in the side bar, the playlist, the library and About, the two Stop buttons ("Stop Auto-DJ",
  "Stop radio"), and the play button, which says "Play" or "Pause" as it does. The stars under the title and the
  favourite star in the library are toggle buttons that say whether they are on, and the stars together say
  "Rating: 3 of 5 stars". Shortcuts are given to screen readers for play, previous, next, stars, favourite,
  mini mode and demo mode; names given as capitals on screen ("API KEY", "RADIO") are read in normal case.
- Tab goes from the header to the side bar, the centre and the playlist, then the status line, then the transport,
  in the order they are seen.
- The selected entry in every list has a cyan bar on its left, not only a slightly lighter background.
- Find modules online closes with Escape, and Escape stops a running batch export.
- Demo mode is a named pane whose help text lists its keys; the decorative hawk pictures are hidden from screen
  readers.
- Higher contrast: borders of text fields and drop-downs, the placeholder text in a focused field, the unlit stars,
  the row numbers in the pattern view, the seek bar's track and the part of the waveform not yet played.

### Changed

- The README lists every format PatternHawk plays, grouped by where it comes from (Amiga, Commodore 64, Atari,
  Acorn, PC, game consoles, packed modules), with what plays it.
- Under the hood: the main window's view model, which had grown to 1,500 lines, is split into parts for the
  menu's settings, the playlist and radio, the library with its smart playlists, and export, each tested against the
  real application. Nothing changes on screen.
- New screenshots in the README for 0.3.0: the player with smart playlists and the waveform, the menu, Modland
  radio, the smart playlist editor, batch export, game music, the Sound window and About.

### Fixed

- After exporting one module, the status line says "Exported …" every time; a late progress report could cover it
  with "Exporting … %" before.
- The Sound window lights the preset in use, as the menu does; its preset buttons all looked the same before.
- The smart playlist editor says "None chosen: every format" only when no format is chosen.
- The "Every track as its own file" box in batch export has a name for screen readers.
- A track of a game music file that libgme cannot start no longer crashes the app or stops a batch export: that
  track is listed as failed, and in the player the track playing goes on.
- With Loop and a length limit on, seeking past the first pass plays what the waveform shows: a module that starts
  over from a later order (after an intro) is found there, and game music, which just plays on, is seeked straight
  to the spot.
- Choosing an order in a looping module no longer restarts the length limit's clock.
- Lowering the length limit while a module plays past the new limit fades it out over five seconds instead of
  cutting it off.
- Stopping the radio, or starting Auto-DJ, while the radio is downloading no longer adds radio modules to the
  playlist afterwards.
- When the radio fails to start after emptying the playlist, the window shows the playlist and Auto-DJ as they are.
- The batch export progress bar no longer stops short of 100% when two exports finish at the same moment.

## [0.3.0] - 2026-12-08

### Added

- MP3 export, next to FLAC and WAV: pick MP3 in the export dialog and set the bitrate (192, 256 or 320 kbps,
  320 by default) under MP3 QUALITY in the menu. Constant bitrate, joint stereo, with the LAME Info tag, so players
  know the exact length and play the file without the encoder's padding (gapless). The encoder is LAME (LGPL),
  loaded as a separate library: on Windows LAME 4.0 built from the official source by the new `build/fetch-lame.ps1`, on
  Linux and macOS taken from the system (`libmp3lame0`, `brew install lame`) and bundled in the release packages.
  Without it, export offers FLAC and WAV only. LAME is listed in About with its licence.
- Exported files are tagged: title (the file name when the module has none), artist, the song message as comment
  (or "ProTracker module, song.mod"), genre "Tracker" and the PatternHawk version, with the logo as cover art.
  FLAC gets Vorbis comments and a PICTURE block, MP3 an ID3v2.3 tag (UTF-16, read by Windows, macOS and car
  stereos) in front of LAME's Info frame, WAV a LIST/INFO chunk (WAV has no place for a picture). Checked with
  mutagen and libsndfile; the MP3 still decodes to exactly the WAV's length.
- Export many modules in one go: the whole playlist (playlist ··· menu), everything the library shows (the new ···
  menu above the library, so a search, Favourites or Top rated works as a selection) or every module in a folder.
  A window asks for the format and folder (Music/PatternHawk by default) and shows progress; exports run a few at a
  time (one per two processor cores, at most four) and can be stopped. Files are named after the modules, and a name
  already in the folder gets " (2)" rather than overwriting anything. Modules that cannot be exported are listed.
  With "Every track as its own file", a game music file with several tracks (or a module with several songs)
  becomes one file per track, "name #01", "name #02" ..., each tagged with its own title.
- LONGEST PLAY in the menu: off, 3, 5 or 10 minutes. A module that would play longer stops there, fading out over the
  last five seconds, and the playlist goes on. With Loop on, a module now repeats up to the limit instead of
  forever, so short chiptunes can fill a few minutes each. The progress bar and crossfade count to the limit, the
  library keeps each module's own length, and exports follow the same rule (with no limit, Loop still exports once
  through).
- Smart playlists: playlists made from rules (formats, part of the artist name, text, at least 3, 4 or 5 stars,
  favourites only, never played or not for N days, length between two bounds) instead of by hand, under SMART
  PLAYLISTS in the side bar. Choosing one lists its matches in the library; the editor counts the matches as the
  rules change. Right-click to play one shuffled or to start Auto-DJ, which keeps adding modules from it, without
  repeats, as the playlist plays, until it is stopped. Three to start with: Never played, Forgotten favourites and
  Short tunes.
- Modland radio: Start radio in Find modules online plays random modules from Modland nonstop, on a channel (all
  formats, ProTracker, FastTracker 2, Impulse Tracker, Scream Tracker 3, OctaMED, or AHX and HivelyTracker),
  narrowed by any words in the search box. It keeps two modules downloaded ahead, skips files that fail, and each
  module joins the library. A RADIO bar over the playlist shows the channel and stops it; emptying the playlist or
  starting Auto-DJ stops it too.
- The seek bar shows the module's waveform: the part played in amber, the rest dimmed, so quiet intros, breaks and
  the loud parts are easy to find and jump to. It is rendered in the background when a module starts (quickly, at
  a low sample rate) and follows the length limit and loop setting. The mini player keeps its thin bar.
- Game music: NSF and NSFE (NES), SPC (SNES), VGM and VGZ (Mega Drive, Master System and more), GBS (Game Boy), GYM,
  HES (PC Engine), KSS (MSX), AY (Spectrum, Amstrad) and SAP (Atari) play, join the library and export like modules,
  through Game_Music_Emu (libgme, LGPL), loaded as a separate library: on Windows libgme 0.6.6 built from the
  official source by the new `build/fetch-gme.ps1` (with the LGPL Nuked YM2612 core), on Linux and macOS taken from
  the system (`libgme0`, `brew install game-music-emu`) and bundled in the release packages. Each track of a
  multi-track file is a subsong. A track ends after the length its file gives (or 2½ minutes) with an 8-second fade;
  with Loop on it plays on to the length limit. Instead of patterns the view names the machine and its voices, and
  voices can be muted. libgme is listed in About with its licence.
- SOUND in the menu: a five-band equalizer, reverb and crossfeed, with the presets Amiga 500 (the A500's fixed
  4.4 kHz output filter and a little warmth), Headphones (crossfeed, so hard-panned Amiga channels no longer sit
  inside one ear, and the smallest room) and Living room (fuller bass, some air and the room's reverb). Adjust ...
  opens sliders for each band, the reverb and room size, crossfeed and the Amiga output filter, heard as they move;
  moving one makes the setting Custom. It is kept between runs, and applies to playback only: exports keep the
  module's own sound.

### Changed

- The search and key boxes in Find modules online use `PlaceholderText` instead of the obsolete `Watermark`.
- The menu item for exporting is now "Export as audio file ...", since there are three formats.
- The README has a "New in 0.3.0" section and describes the radio, smart playlists, Sound and the new decoder.

### Fixed

- Exporting the module that plays exports the song of it that plays (a subsong, or a track of a game music file), not always the first.
- The real-time playback test no longer fails when a busy build machine holds the audio thread back.

## [0.2.0] - 2026-12-08

### Added

- Scroller text setting — off, smart or everything — in the menu, and with T in demo mode. Smart (the default)
  reads out the song message and greetings hidden in the sample names, but leaves out instrument names, numbered
  samples and filler, and presents the module's title and facts instead.
- Gapless playback: the next module in the playlist is loaded ahead and follows the current one with no pause,
  shuffle and repeat included. A crossfade of 3 or 8 seconds can be chosen under Transition in the menu.
- Click a pattern in the order list to jump there. Dragging the progress bar now seeks while you drag, and the
  bar shows the time under the pointer.
- Solo a channel with Shift-click on its header or Shift+1–9; do it again to hear every channel.
- Subsongs: modules that hold several songs show a song picker next to the order list, and the number of songs
  under Info.
- Watched folders: folders added to the library are followed. New modules join it by themselves, at start-up and
  while the app runs, and deleted ones leave it. The Folders button in the library tab lists them and stops
  watching one.
- Stars: give the playing module 1–5 stars beside its name or with Ctrl+1–5 (Ctrl+0 clears). The library shows
  them and has a Top rated view.
- Playlists as M3U files: save the playlist and open one from the ··· menu in the playlist tab. .m3u and .m3u8
  files can also be opened or dropped like modules.
- Duplicate finder: the Duplicates view in the library lists modules found in more than one file, also inside zip
  archives, with their paths. Library items can be shown in their folder or taken out of the library.
- Statistics (in the menu): modules, artists, plays and listening time, and the most played artists, modules and
  formats.
- Export a module to FLAC or WAV (44.1 kHz, 16-bit) from the library or playlist menu, rendered once through with
  the player's resampling, stereo separation and Amiga filter. FLAC comes from PatternHawk's own lossless encoder,
  so nothing more needs installing.
- Find modules online (in the menu): search Modland's whole archive, or The Mod Archive with an API key of your own,
  and play or queue what you find. Modules are downloaded once into the data folder and join the library.
- The mini player's picture changes with a click: spectrum, oscilloscope, channel meters or the demo effect, and it
  remembers the choice.
- Media keys and the system's now-playing panel: the Windows media overlay (SMTC), MPRIS on Linux (desktop shells,
  playerctl) and Now Playing on macOS show the module and can play, pause, stop and skip.
- Global keys that work while other programs have focus: Ctrl+Alt+Home play/pause, Ctrl+Alt+End stop,
  Ctrl+Alt+Page Up/Down previous/next (Ctrl+Option on macOS). They can be turned off in the menu.
- Windows taskbar: previous, play/pause and next under the thumbnail, and the song's progress in the taskbar button
  (amber while paused).
- The tests run on Windows, Linux and macOS for every change (MPRIS against a real D-Bus, Now Playing against macOS),
  and a release is only built when they pass on all three.
- Crash log: unexpected errors are written to the Logs folder (the newest 20 kept, nothing is sent anywhere). An error on
  the UI thread no longer closes the player, the next start says if the last run crashed, and About ▸ Crash logs
  opens the folder.

### Changed

- The release workflow uses the Node 24 versions of the GitHub actions (checkout v7, setup-dotnet v6,
  upload-artifact v7, download-artifact v8).

## [0.1.0] - 2026-12-07

### Added

- Player for tracker modules: MOD, S3M, XM, IT, MPTM, 669, MTM, MED, OKT and the other formats libopenmpt
  plays, and AHX and HVL through a C# port of the HivelyTracker replayer, bit-exact with the original.
- Live pattern view with the playing row centred, per-channel level meters, oscilloscope and spectrum; click a
  channel header or press 1–9 to mute it.
- Library with folder import and instant search over title, artist, file name, sample names and song message;
  favourites, recently and most played; filter by format.
- Playlist with repeat and shuffle, saved between runs; zip archives, Amiga-style file names, drag and drop.
- Resampling (none, linear, cubic, sinc), Amiga filter emulation, stereo separation and loop.
- Mini player (Ctrl+M).
- Self-updating releases for Windows, Linux and macOS with Velopack, published to GitHub releases.
- English and Norwegian user interface, switched live from the menu.
- About dialog with the author, the MIT licence and the licence text of every third-party component.
- PatternHawk brand: logo, icons and installer splash on every platform.
- Its own title bar for the player and the mini player, drawn to match the design.
- Demoscene behind the pattern view (off, subtle, strong): 3D starfield, sine scroller and the playing row as a
  copper bar, all following the music.
- Demo mode (F11): thirteen full screen effects opening with the hawk swarm, among them the spectrum terrain and
  liquid chrome; seven colour palettes derived from the brand colours; a sine scroller drawn from an editable font
  sheet; full resolution with supersampled shaders and bloom.
- README with screenshots of the main features.

### Fixed

- The pattern view's first row no longer slides under the header, and the pattern number no longer runs into the
  next column.
- Form controls (resampling list, search field) share one style, and the menu was redrawn.
- The real-time playback test no longer fails on a busy build machine.

[Unreleased]: https://github.com/brudvik/PatternHawk/compare/v0.5.2...HEAD
[0.5.2]: https://github.com/brudvik/PatternHawk/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/brudvik/PatternHawk/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/brudvik/PatternHawk/compare/v0.4.2...v0.5.0
[0.4.2]: https://github.com/brudvik/PatternHawk/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/brudvik/PatternHawk/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/brudvik/PatternHawk/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/brudvik/PatternHawk/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/brudvik/PatternHawk/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/brudvik/PatternHawk/releases/tag/v0.1.0
