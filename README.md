# Shirabe (シラベ)

A music player for the music you already have, built around one idea: **music deserves more than a play button.**

Most players show you a title, an artist and a cover. Shirabe wants to know more about a song than that — who played
what, what the words are, what the artist wanted to say — and show it while you listen, without getting in the way.
It works fully offline on your own files. No account, no server.

> Shirabe is early and changing quickly. It works and I use it, but expect rough edges.
> It runs on Windows, Linux and macOS; Windows gets the most testing.

![Shirabe playing a song, with synced lyrics filling in word by word](screenshots/lyrics.png)

| Home | Album | Immersive mode |
|---|---|---|
| ![The start page with recently played and recently added music](screenshots/home.png) | ![An open album with its cover and songs](screenshots/album.png) | ![The cover and synced lyrics filling the window](screenshots/immersive.png) |

| Queue | Song details | Equalizer |
|---|---|---|
| ![The play queue beside the song list](screenshots/queue.png) | ![A song's custom fields and file tags](screenshots/details.png) | ![The parametric equalizer in the audio settings](screenshots/equalizer.png) |

<sub>The music, artists and artwork in the screenshots are made up.</sub>

## What it does today

- **Plays your music.** Add a folder or single songs, or drop them on the window, and Shirabe keeps a library of them
  where they are. It remembers your folders, so you can rescan them from Settings → General. Queue, shuffle, repeat,
  volume, keyboard shortcuts you can change, and it remembers where you left off. It appears in the system's media
  controls on Windows, Linux (MPRIS) and macOS (Now Playing), so media keys work while the window is hidden.
- **Mini player and desktop lyrics.** A small window with the controls takes the place of the main one, and can stay
  on top. Another shows the lines being sung over whatever else you are doing.
- **Play just part of a song.** Pick a start and an end (drag on the seek bar, Shift + drag to draw one, type the times,
  or right-click a synced lyric line) and only that part plays; with repeat one it loops. It is kept for the song, and
  a switch turns it off without losing it.
- **A home page and a song list.** Carry on where you stopped, and see what you played and added lately. Sort the songs
  by title, artist, album or the date you added them, and drag the dividers between the headings to resize the columns.
  The listening history stays on your computer; you can switch it off or clear it.
- **Albums, artists and playlists.** Browse by album or artist, and sort albums by title, artist, year or when you added
  them. Make playlists with their own description and cover, order them by dragging or with Alt+Up and Alt+Down, and
  import or export them as M3U files.
- **Lyrics.** Open the lyrics panel and follow along. Synced lyrics highlight the current line and fill word by word,
  like karaoke. It reads `.lrc` and `.ttml` files (including the ones
  [Better Lyrics](https://composer.betterlyrics.org/) makes), or lyrics already inside the file's tags. Duets,
  background vocals and breaks between lines are shown too, and so are the translation and romanization a `.ttml` file
  carries. Click a line to jump to it.
- **Immersive mode.** Press F, or the button at the right of the player bar, to give the whole window to the song: a
  large cover over slowly drifting colours taken from it, with lyrics, the queue or the song's details beside it. F11
  makes it full screen, and the controls fade away while you only listen. The screen stays on while a song plays there
  (switch it off in Settings → General; not every Linux desktop honours the request, and it is untested on Windows and
  macOS). Esc leaves.
- **Video.** In immersive mode, a song with a video gets a **Song | Video** switch. Shirabe takes a file with the
  song's name beside it (`.webm`, `.mkv`, `.mp4`, `.m4v`, `.mov`, `.ogv`), else video inside the song's own file, else a
  link in its metadata, which it downloads when you choose Video. Shirabe ships royalty-free decoders only (VP8, VP9,
  AV1 and Theora). H.264 and HEVC, which most `.mp4` music videos are, play on Windows and macOS with the system's own
  decoders (H.264 in 8 bit only; on Windows HEVC needs Microsoft's "HEVC Video Extensions"). On Linux they play with the
  FFmpeg libraries your distribution has installed (FFmpeg 6.1 to 9; Fedora's and some other builds leave H.264 or HEVC
  out), and on Linux and Windows you can pick the folder of your own FFmpeg instead; Shirabe does not ship one.
  *Settings → Codecs* lists what plays on your computer. You hear your audio file, not the video's sound, and
  the two start together. The graphics card decodes VP9 and AV1 on Windows and macOS only.
- **Sound.** Output device, gapless playback and crossfade, playback speed (slowed or sped up, with or without changing
  the pitch), reverb, ReplayGain volume normalization, and a parametric equalizer with presets that can load a headphone
  correction from [AutoEq](https://github.com/jaakkopasanen/AutoEq).
- **Song details.** Right-click a song and choose Properties: the tags in the file, and your own custom fields.
- **Studio.** A place to write and check richer song information in the *Shirabe Metadata Format* (a small open JSON
  format, drafted in this project): fill in credits, releases, links and your own fields in a form, or edit the JSON
  under Advanced. Save it as a file next to the song, or into the song's own tags when you ask for it.
- **Looks and language.** Themes (you can add your own), an accent colour that follows the cover, a reduce-motion
  switch, and a partly translated interface.
- **Christmas mode.** From 1 December to 7 January (or whenever you choose, in Settings → Appearance) the app gets
  festive colours and falling snow that gathers on the player bar, the panels and the album and artist covers, and shakes
  off when they move fast. Quiet interface sounds are there too, off until you switch them on and silent while music
  plays. Reduce motion turns the snow off. The snow also reacts to moving the window on Windows, macOS and X11, and under
  Hyprland, Sway (untested) and KDE Plasma; other Wayland desktops cannot tell an app where its window is.
- **Rewind.** A recap of a month or a year from the listening history kept on your computer: totals, your top songs,
  artists and albums, when you listen, and full-window slides you can save as pictures.
- **Rooms.** Listen together with friends: one hosts, the others join with a link or a Discord invite, and everyone
  hears the same song at the same time. There is no server; you connect to each other. Friends play their own files,
  and the host can choose to send the songs they lack. Rooms are new and little tested between real home networks, and
  some networks block them. [Rooms](https://github.com/zimavi/Shirabe.Client/wiki/Rooms) says how they work and what others can
  see about you.
- **Connections, all optional.** Discord status, Last.fm scrobbling, covers looked up online, covers and videos linked
  from a song's metadata, and a check for new versions.
- **What's new.** The first start after an update lists what changed, in English, including the releases you skipped.
  Switch it off in Settings → General; Settings → About shows the list at any time. Builds from source have none.
- **Plugins.** Add-ons can supply lyrics, covers and song details, follow or control playback, or add a sound effect. A
  plugin asks before it gets a permission, and runs in a sandbox on Windows, Linux (where it needs bubblewrap, unless
  you use the Flatpak) and macOS. No sandbox is perfect: install only plugins from people you trust.

Not there yet: a backend.

The [wiki](https://github.com/zimavi/Shirabe.Client/wiki) explains each of these.

## Install

Download from [Releases](https://github.com/zimavi/Shirabe.Client/releases). Some of what is described here may be newer
than the latest release.

| System                    | File                                                                              |
|---------------------------|-----------------------------------------------------------------------------------|
| Windows (x64)             | `Shirabe-win-Setup.exe` or `Shirabe-win.msi`                                      |
| Linux (x64)               | `Shirabe.AppImage` (make it executable, then run it), `.deb`, `.rpm` or `.tar.gz` |
| macOS 15+ (Apple silicon) | `Shirabe-osx-arm64.dmg` (drag Shirabe into Applications)                          |

Nothing is signed with a paid certificate, so your system may warn you.

**macOS, first launch:** macOS blocks the app because Apple cannot verify it. Try to open it once, then go to **System
Settings → Privacy & Security** and press **Open Anyway**. If macOS calls the app *damaged* instead (releases up to
0.2.0-beta.2 may), run `xattr -dr com.apple.quarantine /Applications/Shirabe.app` in Terminal, only for a copy you
downloaded from the page above.

## Known issues

- **macOS:** with **Playback speed control** on and **Keep pitch** off, on versions up to 0.5.0, lyrics were out of sync 
  with the song almost all the time (seen on one Mac, cause not yet found). Turn Keep pitch on, or turn speed control off.
- **Windows, 0.1.0 to 0.2.0-beta.2:** these versions keep your library in the folder the app is installed in
  (`%LOCALAPPDATA%\Shirabe`). **Installing a newer version over them, or uninstalling them, can delete the library and
  settings**: quit Shirabe (from its tray icon) and copy that folder somewhere else first. After installing the new
  version, quit it too, delete any `library.db*` files in `%LOCALAPPDATA%\ShirabeData`, then copy `library.db*`,
  `settings.json`, `session.json`, `artwork` and `themes` from your copy into that folder.
- **Linux:** some desktops have no system tray. "Keep running in the tray" is therefore off by default there. Also, on
  versions up to 0.5.0 FLAC doesn't play.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet run --project Shirabe.Client.Desktop
```

Last.fm needs an API key and is left out of builds without one. To have it, copy `build/Secrets.local.props.example`
to `build/Secrets.local.props` (git-ignored) and fill in your own
[key and shared secret](https://www.last.fm/api/account/create).

Run the tests with:

```
dotnet test
```

## Lyrics: how to add them

Put a file with the **same name as the song** next to it:

```
Music/
  Some Song.flac
  Some Song.ttml      <- or Some Song.lrc
```

or put lyrics in the song's tags. Timed lyrics win over plain text, and a `.ttml` file wins over `.lrc`.
You can tune the text size, background vocals, break markers and timing in **Settings → Lyrics**.

## Your data

[PRIVACY.md](PRIVACY.md) says what Shirabe keeps and what it sends to other services.

- Your library and settings live in one folder (the library is `library.db`, a normal SQLite file):
  `%LOCALAPPDATA%\ShirabeData` on Windows, `~/.local/share/Shirabe` on Linux, `~/Library/Application Support/Shirabe`
  on macOS. Uninstalling on Windows leaves it there; delete it yourself if you want it gone. (Up to the 0.2.0 betas,
  Windows used `%LOCALAPPDATA%\Shirabe`; the data is moved on the first start of a newer version.)
- Playlists are kept in the library too, and the covers you choose for them in the `artwork` folder beside it. A song
  whose file is moved, renamed or gone stays in its playlists, greyed out, and works again when the file is back where
  it was. An exported `.m3u8` file carries the songs' paths, and for Shirabe also the description and the chosen cover.
- Videos downloaded from links are in the `video` folder beside the library, 2 GB at most; those watched longest ago
  make room.
- Removing a song from the library never deletes its file. It does erase the song's places in playlists, your own
  details about it and its listening history.
- Shirabe does not change your audio files, with one exception: if you choose **Write into the audio file** in Studio,
  it adds one tag (`SHIRABE_METADATA`) after asking you, keeps a copy while it works, and puts the original back if
  anything looks wrong.
- Rooms keep the people you have met in the `rooms` folder beside the library, and your identity key in the system's
  secure storage. Songs sent through a room are kept in memory only. Send only music you may share.
- Your own notes and fields are never overwritten by a rescan or by anything that comes from outside.
- A Last.fm sign-in is kept in the system's secure storage (Windows Credential Manager, the macOS keychain, or the Secret Service
  on Linux), never in a file. On macOS you may be asked to allow Shirabe to use it again after an update.

## How it is put together

| Folder                   | What is in it                                                                     |
|--------------------------|-----------------------------------------------------------------------------------|
| `Shirabe.Client`         | The app's screens and view models (Avalonia)                                      |
| `Shirabe.Client.Desktop` | The desktop program that starts it, and self-update                               |
| `Shirabe.Core`           | The small interfaces everything else shares (playback, library, lyrics, metadata) |
| `Shirabe.Audio`          | Playback of sound and video, using Hibiki.Audio                                   |
| `Shirabe.Rooms`          | Listening together: invite links, encryption, finding each other, sending songs   |
| `Shirabe.Library`        | The local library: SQLite, scanning, reading tags                                 |
| `Shirabe.PluginHost`     | Installing and loading plugins, their permissions and the sandbox                 |
| `Shirabe.PluginRunner`   | The separate program a sandboxed plugin runs in                                   |
| `Shirabe.Tests`          | Tests                                                                             |
| `packaging`              | Icons and installer files                                                         |

The metadata format (reading, checking and writing documents) is a package of its own,
[Shirabe.Metadata](https://github.com/zimavi/Shirabe.Metadata).

`CLAUDE.md` has the longer story of where the project is meant to go.

## Licence

Shirabe is under the [Apache License 2.0](LICENSE.txt).

Playback uses [Hibiki.Audio](https://github.com/zimavi/Hibiki.Audio), whose native libraries include FFmpeg
(LGPL 2.1 or later; one build for sound and one for video), dav1d (BSD 2-Clause), miniaudio, Signalsmith Stretch and
Freeverb. Their notices are in [NOTICE.txt](NOTICE.txt).

Built with [Avalonia](https://avaloniaui.net/), [Hibiki.Audio](https://github.com/zimavi/Hibiki.Audio),
[ATL](https://github.com/Zeugma440/atldotnet), [Entity Framework Core](https://learn.microsoft.com/ef/core/) and
[Velopack](https://velopack.io/).
