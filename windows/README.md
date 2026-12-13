# 5D III Remote for Windows

Live view, focus, exposure and photos for a Canon EOS 5D Mark III on a USB cable. It is the Windows
version of the Mac app in this repository, built on [eos-5d3](https://github.com/arupkamal/eos-5d3)
instead of libgphoto2.

It is for 64-bit (x64) Windows 11. Nothing has to be installed next to it. On ARM PCs it runs through
Windows' own x64 emulation.

## First use

1. On the camera: lens switch on **AF**, Live View AF method **FlexiZone - Single**, Auto power off **Disable**.
2. Connect the camera and switch it on.
3. Start `5D III Remote.exe`. If it says that the camera needs another USB driver, choose **Camera setup**
   and follow the steps there. You do this once.
4. Choose **Start live view** and click the picture to focus.

While the WinUSB driver is active, EOS Utility, Windows photo import and Lightroom tethering do not see
the camera. `driver\Switch camera back.cmd` undoes it.

**Invert colors** shows live view as a negative. Every photo taken meanwhile is saved twice: the original
from the camera, and an inverted full-size JPEG with `_inverted` in its name. A RAW file itself cannot be
inverted, so its copy is made from the full-size JPEG that the camera puts inside it.

Photos go to `Pictures\5D Mark III`. They can also be uploaded to Amazon S3, Google Cloud Storage or an
FTP server (**Uploads**). Passwords are kept in Windows Credential Manager.

| Key | Action |
|---|---|
| `;` `'` | Focus nearer, farther: small step. With `Shift` medium, with `Ctrl` big |
| `Space`, `Ctrl+T` | Take photo |
| `P` | Focus peaking on or off |
| `Ctrl+1`, `Ctrl+2`, `Ctrl+3` | Zoom 1x, 5x, 10x |
| `Ctrl+L` | Start or stop live view |
| `Ctrl+Shift+O` | Open the photos folder |
| `Ctrl+,` | Upload settings |
| `F11` | Full screen on or off |

## Known limits

- Only the Canon EOS 5D Mark III.
- 10x is an enlarged 5x picture.
- Autofocus works by contrast, so it can pick the background in dim or flat light.
- Photos are not saved to the memory card.
- Uploads are not retried, and a remote file with the same name is replaced.
- The program is not signed, so Windows may warn when it is started for the first time on another PC.
- Independent project, not affiliated with Canon.

## Build

Needs Rust (with `rustup target add x86_64-pc-windows-msvc`), Visual Studio's C++ build tools and the
.NET 10 SDK.

```powershell
.\build.ps1
```

This builds everything, runs the automatic tests and writes `dist\5D III Remote` and a zip file of it.

| Folder | What it is |
|---|---|
| `bridge` | Rust DLL (`eos_bridge.dll`) that offers eos-5d3 to the app as C functions |
| `src/Core` | Picture geometry, sharpness and peaking, settings, uploads |
| `src/Camera` | Camera interface and the camera thread |
| `src/App` | The windows |
| `src/CameraTest` | Diagnostic tool for the console. `dotnet run --project src/CameraTest` |
| `driver` | Switches the camera between WinUSB and Windows' normal driver |
| `tests` | Automatic tests; no camera needed |

`5D III Remote.exe --simulate` runs with a simulated camera, `--window` starts in a normal window.
The log is in `%LOCALAPPDATA%\5D III Remote\logs`.
