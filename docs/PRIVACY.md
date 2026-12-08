# PatternHawk privacy policy

*Last changed: 8 December 2026*

PatternHawk is a music player that runs on your own computer. It has no user accounts, no analytics, no
advertising and no telemetry. The author does not run any server for it and receives no data from it.

This page lists everything PatternHawk sends over the network, and when.

## What stays on your computer

- Your library, playlists, ratings, play counts, settings and the folders you add.
- Exports (WAV, FLAC, MP3, video) and the files you save.
- Crash logs. They are written to the app's `Logs` folder and are never sent anywhere. You may attach one to a
  bug report yourself if you want to.

## What PatternHawk sends, and to whom

PatternHawk only contacts the services below, and, apart from update checks, only when you use the feature that
needs them. Each request shows the service your IP address and the app's name and version (`PatternHawk/x.y.z`).

| Feature | Service | What is sent | When |
|---|---|---|---|
| Updates | GitHub (github.com) | A request for the list of releases | At start, in installed copies only |
| Modland search, radio, downloads | Modland (modland.com) | Requests for its file index and the module files you play or download | When you use them |
| The Mod Archive search | The Mod Archive (api.modarchive.org) | Your search text and the API key you entered | When you search |
| SID song lengths and STIL | HVSC (hvsc.de) | Requests for the two documents | When you ask to download them |
| Discord status | The Discord app on your computer | The title, artist, format and time of what plays | Only when you turn it on |

Each service handles your requests under its own privacy policy.

## Discord status ("Rich Presence")

This feature is off until you turn it on in the ☰ menu. While it is on and a module plays, PatternHawk hands the
title, the artist, the format and the playing time to the Discord app running on the same computer, through
Discord's local connection. Discord then shows it as your status ("Listening to PatternHawk") to the people who
can see your Discord profile. PatternHawk never learns who sees it, and never reads your messages, friends or
account. It does receive your Discord user name and id in Discord's greeting when it connects, which it does not
store or send anywhere.

The status is cleared when you pause or stop. To stop it entirely, turn it off in PatternHawk, or turn off activity
sharing in Discord's settings. [Discord's privacy policy](https://discord.com/privacy) covers what Discord does with
it.

## Children

PatternHawk collects no personal information from anyone, including children.

## Changes

Changes to this page are made in this repository, so its history shows every version.

## Contact

Questions: open an issue at <https://github.com/brudvik/PatternHawk/issues>.
