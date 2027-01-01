# Privacy policy

Last changed: 1 January 2027. Applies to official builds of Shirabe 0.8.0: those on
[this repository's releases page](https://github.com/zimavi/Shirabe.Client/releases) and the project's own Flatpak.

It describes what Shirabe does, including what it sends to other services. It does not govern how those services,
plugins or unofficial builds handle data.

## In short

- Shirabe needs no account. The project runs no server for the app.
- Shirabe's own code sends no analytics, usage statistics or crash reports, and never uploads your audio files.
- Some features contact other services, and several are **on from the start**. They are listed below.
- The services used may show the project overall figures, such as how often a release was downloaded.

## What Shirabe keeps on your computer

The data folder is:

| System | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\ShirabeData` |
| macOS | `~/Library/Application Support/Shirabe` |
| Linux | `$XDG_DATA_HOME/Shirabe`, which is `~/.local/share/Shirabe` unless you changed it |
| Flatpak | `~/.var/app/ua.net.zimavi.Shirabe/data/Shirabe` |

On Windows, data from early betas in `%LOCALAPPDATA%\Shirabe` is moved to the new folder. If it cannot be moved, it
stays where it was and is tried again at the next start.

If you set `SHIRABE_LIBRARY_DB`, everything in this list is kept beside that database file instead. Secure storage, the
updater's files and temporary files stay where they are.

- **Library** (`library.db`): your music's file paths and tags, playlists, your own fields and other details about
  songs, and links to covers found by plugins.
- **Listening history**, in the library: a song's title, artist, album and length, when you played it (with your time
  zone) and for how long. A song is recorded once you have heard half of it or four minutes; songs of 30 seconds or
  less are not.
- **Copies of the library** (`library.db.bak-…`), made before an update changes its format. Shirabe does not delete them.
- **Settings and last session:** your choices, and the last song with its file path, position, volume, shuffle and
  repeat. The session is separate from listening history. Switching **Resume last session** off deletes it.
- **Covers and videos.** Covers are not removed automatically. Downloaded videos are limited to 500 MB each; when they
  pass 2 GB together, those watched longest ago are deleted. The folder can be larger for a while, for example during a
  download.
- **Themes and equalizer presets.**
- **Plugins,** their data, and your answers to their permission requests.

**Shirabe does not encrypt these files.** Anyone who can use your user account, or a copy of the folder, can read them.

A Last.fm sign-in, and secrets that plugins store through Shirabe, go to the system's secure storage: Windows
Credential Manager, the macOS keychain, or on Linux the Secret Service through libsecret. They are not in the list
above. If that storage cannot be used, they are kept in memory only and lost when you close Shirabe.

Outside the data folder there are also:

- the updater's log: `%LOCALAPPDATA%\velopack` on Windows, `~/Library/Logs` on macOS, the temporary folder on Linux;
- downloaded updates, in the installation folder on Windows, `~/Library/Caches/velopack` on macOS and
  `/var/tmp/velopack` on Linux. The updater can also keep a random identifier beside them, which Shirabe's update
  check does not send;
- temporary copies of audio files (see below);
- on Windows, a sandbox profile for each plugin, removed when you remove the plugin.

## What leaves your computer

A server that is contacted sees your IP address, the time, and what is described below.

| Feature | When | What is sent, and to whom | Turn off |
|---|---|---|---|
| Discord status | While a song plays, and it stays while paused. On from the start. | Title (a file name, for a file you open or drop on the window), artist, album, playback position and length, playback and repeat state, and a cover address and link if the song's metadata has them. It goes to the Discord app on your computer, which can show it to others. | Settings, Connections |
| Cover lookup | For the Discord card, when the song's metadata names no cover. On. | Your cover plugins are asked first. If none answers, the artist and album names go to Apple's iTunes Search. | Settings, Connections |
| Last.fm | Only in builds with Last.fm, and only after you press **Connect**. Shirabe does not see your password. | To connect: requests to Last.fm and a page in your browser; Shirabe receives your user name and a sign-in key. While scrobbling: artist, title, album and length when a song starts, and again with the start time once you have heard enough. Shirabe does not read your Last.fm history. | Switching scrobbling off stops both; **Disconnect** removes the sign-in |
| Linked artwork | When a song with a cover link is shown, a playlist file with one is imported, or a cover plugin offers one. On. | A request to that address, which can tell its owner that someone opened it. Only `https`; redirects may lead to another server. | Settings, Connections |
| Linked videos | While immersive mode shows the video view for a song with a video link. That view stays chosen for later songs. On. | The same kind of request. | Settings, Connections |
| Update check | At start, and when you press **Check now**. On. | A request to GitHub for the newest releases, naming the updater and its version, or just "Shirabe". An update is downloaded from GitHub only when you ask, and is installed when you restart. | Settings, Connections (**Check now** still works) |
| Links | When you click one. | Your web browser opens the address. | Do not click it |

Switching **Download linked artwork** off does not stop a cover address from the song's metadata being given to
Discord or to your system's media controls, which may then load it. Switching a feature off does not take back what
was already sent, or delete what was already downloaded.

The services have their own privacy policies: [Discord](https://discord.com/privacy),
[Apple](https://www.apple.com/legal/privacy/), [Last.fm](https://www.last.fm/legal/privacy) and
[GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

## What your system and other programs can see

Shirabe gives the current song to your system's media controls (Windows media controls, macOS Now Playing, MPRIS on
Linux): title, artists, album, cover, position and length. Other programs on your computer can read this. **On Linux,
MPRIS also gives the song's file path**, which can include your user name.

## Plugins

No plugin comes installed. Lyrics, cover and metadata plugins are told a song's title, artists, album and length, not
where the file is. Lyrics plugins are asked while the lyrics panel is open and a song has no lyrics of its own, cover
plugins when a song has no cover, and metadata plugins when you ask to find metadata. With your permission a plugin
can also see or control playback and the queue.

What a plugin then does with that information is up to its author. Plugins are not signed.

- **Sandboxed** (the default): the system keeps the plugin away from your own files and the network. It reaches only
  the servers you allow, through Shirabe. No sandbox is perfect, and they differ: on macOS, for example, a plugin can
  tell whether a file exists and how large it is.
- **Without a sandbox** (only if a sandbox cannot be used and you allow it) or **with full access** (only if the plugin
  asks and you allow it): **its permissions do not hold it back.** It can do what Shirabe itself can, such as read your
  files, use the network and read saved sign-ins, within whatever limits your system puts on Shirabe (Flatpak, for
  example).

## Files that carry your information

These are files you save, or copies of your music. Deleting the data folder or uninstalling Shirabe does not remove
them.

- **Save as sidecar** and **Write into the audio file**, in Studio, put information beside or into a song's file. It
  goes wherever the file goes.
- While writing into an audio file, Shirabe keeps a copy of it in the system's temporary folder. If writing fails and
  the original cannot be put back, the copy stays there and Shirabe tells you where. A crash can also leave it there.
- An exported `.m3u8` playlist contains file paths (which can include your user name), song titles and artists, the
  playlist's name and description, and a cover you chose for it. That picture is copied as it is, including anything
  stored inside it, such as where a photo was taken.
- A saved Rewind picture shows your listening: totals, songs, artists, albums and times.

## Keeping and deleting

Shirabe keeps your library, history and settings until you delete them. Some things are replaced or removed
automatically, such as the last session, old videos and temporary files. Deleting here does not promise that the data
cannot be recovered from the disk.

- **Listening history:** switch **Keep listening history** off (Settings, General) to record no more. **Clear history**
  erases it, also from the library copies, and tells you if it could not. It does not erase the last session or
  anything at Last.fm.
- **Removing a song** from the library erases its playlist places, your details about it and its history. It does not
  delete the audio file or its cover. Older library copies still hold that information.
- **Removing a plugin** asks whether to delete what it saved. If you keep the data, its secrets stay in secure storage.
- **Disconnect** removes the Last.fm sign-in from your computer, and tells you if it could not. You can also remove
  Shirabe's access in your Last.fm account settings.

### Removing Shirabe's data

1. Disconnect Last.fm.
2. Remove each plugin, choosing to delete what it saved, so that its secrets leave secure storage.
3. Uninstall Shirabe. This does not remove the data folder.
4. Delete the data folder (and any folder you used with `SHIRABE_LIBRARY_DB`), and the updater's log and downloads.
5. Delete the files listed under "Files that carry your information" that you no longer want.

Data held by Discord, Apple, Last.fm, GitHub or another server is deleted under that service's rules.

## Questions and changes

Ask by [opening an issue](https://github.com/zimavi/Shirabe.Client/issues). Issues are public, so do not put personal
information in them. Changes to this policy are visible in
[this file's history](https://github.com/zimavi/Shirabe.Client/commits/master/PRIVACY.md).
