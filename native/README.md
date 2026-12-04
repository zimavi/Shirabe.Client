# Native BASS libraries

Shirabe plays audio through [BASS](https://www.un4seen.com/bass.html) by Un4seen Developments, and uses its
BASS_FX add-on (by JOBnik!) for keep pitch, reverb and the equaliser.
The native binaries are **not** stored in this repository. **The build downloads the ones for your platform**
from the BASS site the first time they are missing (`Shirabe.Audio` does it, `build/BassNative.props` copies them next to the
app):

| Platform          | Downloaded from                                                     | Put in                                       |
|-------------------|---------------------------------------------------------------------|----------------------------------------------|
| Windows x64       | `bass24.zip` -> `x64/bass.dll`                                      | `native/win-x64/bass.dll`                    |
| Linux x64 / arm64 | `bass24-linux.zip` -> `libs/x86_64` or `libs/aarch64` `/libbass.so` | `native/linux-x64/` or `native/linux-arm64/` |
| macOS             | `bass24-osx.zip` -> `libbass.dylib`                                 | `native/osx/libbass.dylib`                   |

BASS_FX comes from `https://www.un4seen.com/files/z/0/` and goes into the same folder:

| Platform          | Downloaded from                                                            | File               |
|-------------------|----------------------------------------------------------------------------|--------------------|
| Windows x64       | `bass_fx24.zip` -> `x64/bass_fx.dll`                                       | `bass_fx.dll`      |
| Linux x64 / arm64 | `bass_fx24-linux.zip` -> `libs/x86_64` or `libs/aarch64` `/libbass_fx.so` | `libbass_fx.so`    |
| macOS             | `bass_fx24-osx.zip` -> `libbass_fx.dylib`                                  | `libbass_fx.dylib` |

BASS_FX is free; its readme asks for credit (it is given on Settings > About, with SoundTouch, LGPL, and Freeverb,
which it contains). Without it the app plays normally and the three effects are greyed out.

If the download fails (offline, blocked) the build only warns; put the file there yourself. Delete it to get a newer
version.
Only the platform you build on is downloaded; to fetch another one, build with `-p:BassNativeRid=linux-x64` (or
`linux-arm64`, `osx`, `win-x64`).
Playback works with these on Windows, Linux and macOS.

BASS is free for non-commercial use and requires a licence otherwise. Read the licensing section on
the BASS page before distributing builds. Use of BASS in this project is subject to those terms.
There must be no donation or supporter features inside the app.

Without the library the app starts and shows a "could not start the audio engine" message.

## libmpv (experiment, branch `experiment/libmpv-audio`)

On this branch the app uses libmpv by default (`SHIRABE_AUDIO=bass` for BASS), see `docs/libmpv-spike.md`.
**The build does not download it.**

- **Windows x64:** an LGPL build from [zhongfly/mpv-winbuild](https://github.com/zhongfly/mpv-winbuild), release
  `2026-12-03-6a98198312`, file `mpv-dev-lgpl-x86_64-20261203-git-6a98198312.7z`. Put its `libmpv-2.dll` in
  `native/win-x64/`. SHA-256:
  - archive `f49cbdb00a14fca72266cf5bee8c123f9d42012bb9ab803ec4a6c1ace6b9e435` (matched the release's `sha256.txt`)
  - `libmpv-2.dll` `2e6f50d5ffa2d6ac2b9246aa13e0ea9d6f7ddb65d120846c7f1dbd63baefe895`

  Old releases there are pruned; if this one is gone, take a newer `lgpl` one and update the hashes.
- **Linux:** the system's `libmpv.so.2` (`apt install libmpv2` on Ubuntu 24.04). Distribution builds are GPL: fine to
  use for the experiment, not to bundle.
- **macOS:** not tried.

The mpv tests skip when the library is missing.
