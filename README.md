# 5D III Remote

A macOS and Windows desktop app for tethered shooting with a Canon EOS 5D Mark III over USB.

There are three versions: a **native Mac app** (Swift and SwiftUI, in [`mac/`](mac)), a **Windows app** (in [`windows/`](windows), see [its README](windows/README.md)) and the original **Python app** for the Mac. Use one at a time, since only one program can talk to the camera.

- **Connection check**: shows whether the camera is plugged in and switched on (`--cli` and `--watch` modes for the terminal).
- **Live view** at up to ~20 fps, with **click-to-focus**: click anywhere on the picture to autofocus there.
- **Zoom** 1x / 5x / 10x around the focus point.
- **Manual focus steps**: small, medium and big, with buttons or keys (`;` nearer, `'` farther; add `Cmd` for medium, `Ctrl` for big).
- **Focus peaking** (red edge highlight) and a numeric **sharpness score** with a "best so far" bar for pin-sharp manual focus.
- **Invert colors** checkbox that shows live view as a negative, for example to view black and white film negatives as positives (native apps only). Every photo taken meanwhile is saved twice: the original from the camera, and an inverted full-size JPEG with `_inverted` in its name.
- **Take photo** (button or space bar): full-resolution files saved to `~/Pictures/5D Mark III`.
- **ISO / aperture / shutter speed** controls (what can be changed depends on the camera's mode dial).
- **Uploads** of every photo to Amazon S3, Google Cloud Storage and/or FTP/FTPS.

## Native Mac app

Build it once. This needs the Xcode command line tools (`xcode-select --install`), not the full Xcode:

```bash
brew install libgphoto2 pkgconf
mac/build.sh
```

This creates `5D III Remote.app` in this folder. Drag it to Applications if you like. The camera libraries are inside the app, so it runs without Homebrew or Python.

To make a disk image for installing it, run `mac/make-dmg.sh`.

- Needs the macOS version the Homebrew libraries were built for, or later (the build prints it), on the same type of processor.
- The app is signed for local use only. A copy downloaded on another Mac will be blocked by Gatekeeper unless it is signed with an Apple Developer ID and notarized.
- Shortcuts: `Cmd+L` starts and stops live view, `Cmd+T` or space takes a photo, `Cmd+1` / `2` / `3` zoom, `P` toggles peaking, and the focus keys are the ones above.
- S3 sign-in uses an access key or `~/.aws/credentials`; AWS single sign-on profiles only work in the Python version.

`enginetest` checks the camera code without the window: `cd mac && swift run -c release enginetest camera /tmp`.

## Python app: setup

```bash
brew install libgphoto2 pkgconf python-tk@3.12
python3.12 -m venv .venv
.venv/bin/pip install -r requirements.txt
```

## Python app: run

Double-click `Start Camera App.command`, or:

```bash
.venv/bin/python camera_check.py           # app window
python3 camera_check.py --cli              # one-off connection check (no extra packages needed)
python3 camera_check.py --watch            # print when the camera connects / disconnects
```

## Camera settings

- Lens switch on **AF** (needed for click-to-focus and the focus step keys).
- Live View AF method: **FlexiZone – Single** (in Face+Tracking mode the camera picks the point itself).
- Consider setting **Auto power off** to *Disable*, otherwise the camera drops off USB after a minute.

## Notes

- macOS's camera service (`ptpcamerad`) grabs the camera as soon as it is connected. The app stops it so it can talk to the camera; macOS restarts it automatically.
- Over USB the camera's 10x live view is identical to 5x, so 10x is a crop of the native-resolution 5x view.
- The camera sends most live view frames with a corrupted 32-byte JPEG header; the app repairs them using the header of a good frame.
- Upload settings are stored in `~/Library/Application Support/5D III Remote/uploads.json`; the S3 secret key and FTP password are stored in the macOS Keychain.

## Technical documentation

See [docs/TECHNICAL.md](docs/TECHNICAL.md) (written for the Python version; the native app uses the same camera protocol and algorithms) for the architecture, threading model, camera protocol details and quirks, the focus peaking and sharpness algorithms, the upload subsystem, testing, troubleshooting and how to extend the app.

## Files

| File | What it does |
|---|---|
| `camera_check.py` | Main window and USB connection check |
| `liveview.py` | Live view, focus, zoom, capture and exposure settings (via libgphoto2) |
| `peaking.py` | Focus peaking overlay and sharpness score |
| `uploads.py` | S3 / Google Cloud Storage / FTP uploads and their settings window |
| `mac/Sources/CameraKit` | Native app: camera engine, focus peaking, uploads |
| `mac/Sources/App` | Native app: windows, controls, hotkeys |
| `mac/build.sh` | Builds the native app with its libraries and icon |
| `mac/make-dmg.sh` | Builds the app and packs it into a disk image |
| `windows/` | Windows app: C# and WPF, with the camera library [eos-5d3](https://github.com/arupkamal/eos-5d3) |
| `docs/WINDOWS_PROJECT.md` | Project definition and requirements for a Windows version |
