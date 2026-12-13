# 5D III Remote for Windows: project definition and requirements

This file tells Claude Code, running on a Windows PC, everything it needs to build a Windows version of **5D III Remote**. It stands on its own, but the existing Mac source is a useful reference: <https://github.com/arupkamal/5d-iii-remote>.

Statements are marked where it matters:

- **[Proven]**: measured on the real camera with the Mac app and libgphoto2 2.5.34. Rely on it.
- **[Check]**: expected on Windows but not tested by anyone on this project. Confirm it before building on it.

## 0. How to use this file

**User:** put this file in an empty folder on the Windows PC, start Claude Code there, and paste:

> Read WINDOWS_PROJECT.md completely. Build the app it describes, one milestone at a time, starting with Milestone 0. The camera is a Canon EOS 5D Mark III and I can connect it and tell you what I see. Stop at each milestone's gate and show me the result before going on.

**Claude:** follow these rules.

1. Work through the milestones in section 12 in order. **Do not build the user interface until Milestone 1 shows live frames from the real camera.** Talking to the camera from Windows is the one real risk in this project.
2. Never report something as working unless you ran it. Say separately what was tested on the camera, what was tested without it, and what was not tested.
3. Ask the user before anything that changes the PC outside the project folder: installing software, and above all replacing the camera's USB driver (section 5). The user does the driver step personally.
4. Section 7 lists camera behaviour that was hard to find. Do not "simplify" it away.
5. When this file and the real camera disagree, believe the camera, and note the difference in the project's docs.

## 1. Goal

A native Windows desktop app for tethered shooting with a **Canon EOS 5D Mark III** over USB: live view, click-to-focus, precise manual focusing with focus peaking and a sharpness number, exposure control, taking photos straight to the PC, and optional upload to cloud storage or FTP.

- **User:** one photographer at a desk, with the camera on a tripod and a USB cable.
- **Success:** the user opens the app, sees a smooth live picture in full screen, gets the subject pin-sharp, and takes a photo that lands in the Pictures folder, without touching the camera.

**Not in scope:** other camera models, video recording, RAW development, photo library management, several cameras at once, saving to the memory card.

## 2. Technology decisions

| Area | Decision | Why |
|---|---|---|
| Language and UI | C# on **.NET 10 (LTS)** with **WPF** | Native Windows look, fast bitmap display, simple calls into C libraries |
| Architecture | **x64** only | Enough for nearly all PCs. ARM64 can come later |
| Windows version | Windows 10 22H2 and Windows 11 | |
| Camera library | **libgphoto2 2.5.34** from MSYS2 (`ucrt64` build), called through P/Invoke | Same library and version as the proven Mac app |
| USB driver | **WinUSB**, installed for the camera with Zadig | libgphoto2 uses libusb, which needs it on Windows |
| S3 | NuGet `AWSSDK.S3` | |
| Google Cloud Storage | NuGet `Google.Cloud.Storage.V1` | |
| FTP / FTPS | NuGet `FluentFTP` | Built-in .NET FTP is obsolete |
| Secrets | Windows Credential Manager | Never in a file |
| Installer | Inno Setup, self-contained .NET publish | No .NET install needed by the user |
| Tests | xUnit for everything that does not need the camera | |

Pin exact NuGet versions, and check that they are current when you start.

**Alternatives already considered**

- **Canon EDSDK:** works with Canon's normal driver, so no Zadig. It needs an application to Canon and acceptance of Canon's license, which may restrict publishing it in a public repository, and the camera code would be new. This is **Plan B** if Milestone 1 fails.
- **PTP commands through Windows' own WPD driver:** also avoids Zadig, but means writing the Canon protocol by hand. Plan C.
- **Python with `python-gphoto2`:** PyPI has no Windows builds of that package.

Put all camera access behind one interface (`ICameraSession`), so that Plan B would replace a single project and leave the rest alone.

## 3. Camera requirements

The app should show these in a short "Camera setup" help page.

- Lens switch on **AF**. Both click-to-focus and the manual focus steps need it.
- Live View AF method: **FlexiZone - Single**. In Face+Tracking mode the camera chooses the point itself and ignores clicks.
- **Auto power off: Disable**. Otherwise the camera disappears from USB after about a minute idle. **[Proven]**
- Mode dial: **M** allows ISO, aperture and shutter speed; **Av** aperture and ISO; **Tv** shutter speed and ISO. The dial is physical and cannot be changed from the PC.

## 4. Functional requirements

### 4.1 Connection

- **F1** Detect the camera on USB by ID: vendor `0x04A9`, product `0x323A`. Never match by name, because it reports itself as the generic "Canon Digital Camera". **[Proven]**
- **F2** Check at least every 2 seconds, or use `WM_DEVICECHANGE`, and count only devices that are present now. Windows remembers unplugged ones.
- **F3** Show one of these states:
  - connected and ready
  - connected, but the WinUSB driver is not installed (link to the setup page)
  - a different Canon device
  - not connected (hint: switch it on, check the cable, half-press the shutter to wake it)
- **F4** A **Start Live View** button, enabled only when ready. Stop returns the camera to normal.
- **F5** If the camera drops off during live view, end the session within about 3 seconds with a plain message, never hang or crash, and allow starting again.
- **F6** On exit or stop: cancel autofocus, zoom back to 1x, live view off, release USB. If a photo is being taken, wait for it to be saved (up to 12 s).

### 4.2 Live view, focus point and zoom

- **F7** Smooth live picture. The Mac app reaches **30 fps**; aim for 25 or more. Always show the newest frame and drop older ones, so the picture never lags.
- **F8** Keep the 3:2 shape at any window size.
- **F9** Click anywhere on the picture to autofocus there. Draw a green frame at that spot, a fifth of the picture wide and high.
- **F10** Zoom 1x / 5x / 10x around the focus point. While zoomed, a click focuses on that spot and re-centres the view on it; show a small centre marker.

### 4.3 Manual focus and focus assist

- **F11** Nearer and farther buttons, each in small, medium and big steps.
- **F12** Key repeat must not queue up focus moves: allow **at most 2 waiting**, and drop the rest. Otherwise the lens keeps moving after the key is released.
- **F13** Focus peaking: paint sharp edges red, with Low / Medium / High sensitivity. **On by default**, Medium.
- **F14** Live sharpness number, "best so far", a bar showing current ÷ best, and **Reset best**. Colours: green from 97 % of best, orange from 85 %, red below.

### 4.4 Exposure and photos

- **F15** Show the mode dial, ISO, aperture and shutter speed. Offer the camera's own list of choices. A setting with one choice or none is read-only, with a note that the mode dial decides it.
- **F16** After every change, read all settings again and show what the camera really did. Provide **Refresh** for changes made on the camera.
- **F17** Take a photo during live view and save it at full resolution. Ignore further presses until it is saved.
- **F18** Save to `<Pictures>\5D Mark III\IMG_yyyyMMdd_HHmmss.CR2` (extension from the camera, upper case). Find Pictures with `Environment.SpecialFolder.MyPictures`, because OneDrive often moves it. Never overwrite: add `_2`, `_3` and so on.
- **F19** With RAW + JPEG, save both files.
- **F20** After a photo, go back to the previous zoom.
- **F21** Button to open the photos folder with the last photo selected.

### 4.5 Uploads

- **F22** Optionally upload every photo to any combination of Amazon S3 (or a compatible service), Google Cloud Storage and FTP/FTPS.
- **F23** Uploads run in the background, one photo at a time, without disturbing live view. One destination failing must not stop the others.
- **F24** Show the result of each destination, such as `IMG_….CR2: Amazon S3 ✓; FTP failed (wrong username or password)`.
- **F25** The photo is always kept on the PC, whatever happens to the upload.
- **F26** A settings window with one tab per destination, and **Test connection** that checks what is typed without saving it first.
- **F27** If the user quits during an upload, ask whether to keep uploading or quit anyway.

### 4.6 Window and keyboard

- **F28** One main window: picture on the left, controls on the right (photo, exposure, focus, focus assist), status bar at the bottom, zoom and start/stop at the top.
- **F29** Opens in **full screen by default** (borderless, on the current monitor). F11 switches between full screen and a normal window, and there must also be a visible button for it.
- **F30** Correct at 100 %, 150 % and 200 % display scaling (per-monitor DPI aware).
- **F31** Keyboard shortcuts:

| Key | Action |
|---|---|
| `;` / `'` | Focus nearer / farther, small step |
| `Shift` + `;` / `'` | Medium step (the Mac uses Cmd) |
| `Ctrl` + `;` / `'` | Big step |
| `Space`, `Ctrl+T` | Take photo |
| `P` | Peaking on / off |
| `Ctrl+1`, `Ctrl+2`, `Ctrl+3` | Zoom 1x, 5x, 10x |
| `Ctrl+L` | Start / stop live view |
| `Ctrl+Shift+O` | Open photos folder |
| `Ctrl+,` | Upload settings |
| `F11` | Full screen on / off |

- **F32** Single-key shortcuts must **not** fire while typing in a text box, and Space must not also press whichever button has the focus. Handle them in `PreviewKeyDown` on the main window.
- **F33** `;` and `'` are in different places on non-US keyboards. Use the US keys (`Key.OemSemicolon`, `Key.OemQuotes`) and keep the mapping in one place so that it is easy to change.

## 5. The USB driver

Windows gives the camera its own photo-import driver. libgphoto2 cannot use that; it needs **WinUSB**. The user switches it once with **Zadig** (<https://zadig.akeo.ie>).

**The user must agree first.** While WinUSB is installed for this camera, Canon EOS Utility, Windows photo import and Lightroom tethering no longer see it. Reading a memory card in a card reader is not affected.

Steps for the setup page (also ship them as a text file):

1. Connect the camera by USB and switch it on.
2. Optional but wise: create a Windows restore point.
3. Start Zadig and choose **Options > List All Devices**.
4. Select **Canon Digital Camera**. **Check that the USB ID reads `04A9 323A`.** Replacing the driver of the wrong device can disable a keyboard or mouse.
5. Choose **WinUSB** as the target and click **Replace Driver**.
6. Unplug the camera and plug it back in.

To undo **[Check]**: Device Manager > the camera > **Uninstall device**, tick the box to remove the driver, unplug, plug in again. Test this and correct the steps.

The app should read which driver service the present device uses (SetupAPI or CfgMgr32, `DEVPKEY_Device_Service`) and treat anything other than `WinUSB` as "driver not installed". Do not automate or bundle Zadig in version 1.

## 6. Getting and shipping libgphoto2

### 6.1 Get it

In an MSYS2 **UCRT64** shell:

```bash
pacman -S mingw-w64-ucrt-x86_64-libgphoto2 mingw-w64-ucrt-x86_64-gphoto2 ntldd
```

The files that matter:

```
/ucrt64/bin/libgphoto2-6.dll
/ucrt64/bin/libgphoto2_port-12.dll
/ucrt64/lib/libgphoto2/2.5.34/ptp2.dll         the camera driver
/ucrt64/lib/libgphoto2_port/0.12.2/usb1.dll    the USB driver (libusb 1.0)
```

If MSYS2 has moved to a newer version, the numbers in these paths change. Prefer 2.5.34 if it can still be had, and re-test section 7 on any other version.

### 6.2 Ship it

```
app\native\          libgphoto2-6.dll, libgphoto2_port-12.dll and every DLL they need
app\native\camlibs\  ptp2.dll only
app\native\iolibs\   usb1.dll only
app\licenses\        license text of every bundled library
```

- Write a script that collects the dependencies (`ntldd -R` on all four files, keep those under `/ucrt64/bin`). Do not maintain the list by hand.
- Shipping only those two plug-ins makes connecting faster and leaves out libraries used only by the others.
- libgphoto2 is LGPL: keep it as separate DLLs, include the license texts, and link to the source in the release notes.

### 6.3 Traps when calling it from .NET

1. **Environment variables.** The library finds its plug-ins with C `getenv("CAMLIBS")` and `getenv("IOLIBS")`. .NET's `Environment.SetEnvironmentVariable` does not update the C runtime's copy. Call `_putenv_s` from `ucrtbase.dll` before the first gphoto2 call.
2. **DLL search.** `ptp2.dll` and `usb1.dll` must find the main DLLs. Call `SetDllDirectory` (or `AddDllDirectory`) with `app\native` first.
3. **`unsigned long` is 32 bits on Windows.** `gp_file_get_data_and_size` writes a 32-bit size: use `out uint` or `CULong`, not `ulong`. On the Mac it is 64 bits, so do not copy the Swift signature.
4. **Calling convention** is `Cdecl` everywhere.
5. **Paths.** C functions here take `char*` file names, which break with non-English user names. Never call `gp_file_save`. Get the bytes with `gp_file_get_data_and_size` and write them from .NET. For the same reason install to Program Files, not a per-user folder.
6. **Freeing memory.** The data from `gp_camera_wait_for_event` is freed with `free` from `ucrtbase.dll`, not with a .NET method.
7. **Strings** returned by the library belong to it. Copy them with `Marshal.PtrToStringUTF8` before freeing the widget they came from.
8. **Threads.** One thread owns the camera. Never call the library from two threads.

### 6.4 Functions needed

```c
GPContext *gp_context_new(void);
void gp_context_unref(GPContext *);
const char *gp_result_as_string(int);

int gp_camera_new(Camera **);
int gp_camera_init(Camera *, GPContext *);
int gp_camera_exit(Camera *, GPContext *);
int gp_camera_unref(Camera *);
int gp_camera_get_single_config(Camera *, const char *name, CameraWidget **, GPContext *);
int gp_camera_set_single_config(Camera *, const char *name, CameraWidget *, GPContext *);
int gp_camera_capture_preview(Camera *, CameraFile *, GPContext *);
int gp_camera_capture(Camera *, int type, CameraFilePath *, GPContext *);
int gp_camera_wait_for_event(Camera *, int ms, int *eventtype, void **data, GPContext *);
int gp_camera_file_get(Camera *, const char *folder, const char *file, int type, CameraFile *, GPContext *);

int gp_widget_get_type(CameraWidget *, int *type);
int gp_widget_get_value(CameraWidget *, void *value);
int gp_widget_set_value(CameraWidget *, const void *value);
int gp_widget_count_choices(CameraWidget *);
int gp_widget_get_choice(CameraWidget *, int n, const char **choice);
int gp_widget_free(CameraWidget *);

int gp_file_new(CameraFile **);
int gp_file_unref(CameraFile *);
int gp_file_get_data_and_size(CameraFile *, const char **data, unsigned long *size);
```

| Constant | Value |
|---|---|
| Widget types | TEXT 2, RANGE 3, TOGGLE 4, RADIO 5, MENU 6 |
| `GP_CAPTURE_IMAGE` | 0 |
| Events | UNKNOWN 0, TIMEOUT 1, FILE_ADDED 2, CAPTURE_COMPLETE 4 |
| `GP_FILE_TYPE_NORMAL` | 1 |
| `CameraFilePath` | `char name[128]` then `char folder[1024]`, 1152 bytes |

Widget values: TOGGLE takes a pointer to a 32-bit int; TEXT, RADIO and MENU take the string itself when setting, and give a `char *` when reading.

Results below 0 are errors:

| Code | Meaning | What to do |
|---|---|---|
| -6 | Not supported | Likely the wrong USB driver: show the setup page **[Check]** |
| -7, -53, -60 | USB error / cannot claim / locked | Another program has the camera, or the wrong driver **[Check]** |
| -52 | USB device not found | Camera went away |
| -105 | Model not found | Camera not on USB, or still starting up |
| -110 | Camera busy | Retry, see 7.3 |

Retry connecting for up to **12 s**, 0.7 s apart, and stop early if the camera is no longer on USB. The Mac version also stops a macOS service called `ptpcamerad`; Windows has no equivalent, so leave that out.

## 7. Camera behaviour that must be kept

Everything here is **[Proven]** on the 5D Mark III.

### 7.1 Broken frame headers

The first **32 bytes** of many live view JPEGs are overwritten with other data: every second frame at 1x, and about 95 % of frames when magnified. The rest is intact. Without a repair, the picture runs at half speed at 1x and **freezes when zoomed**.

```
if frame starts with FF D8:  goodHeader = first 32 bytes
else if goodHeader known:    replace the first 32 bytes with goodHeader
else:                        skip this frame
```

A header from a 1x frame also repairs magnified frames.

### 7.2 Frame sizes and zoom

| Zoom | Frame | Content |
|---|---|---|
| 1x | 960 × 640, about 92 KB | Whole picture |
| 5x | 1152 × 768 | A fifth of the sensor each way, native pixels |

- Set `eoszoom` to `"1"` or `"5"` only. The camera's own 10x sends exactly the same picture as 5x, so **10x is the centre half of the 5x frame** (576 × 384), enlarged on screen.
- Decide whether a frame is magnified **from its size**, not from the zoom you asked for. Frames of the old size still arrive for a moment.
- `eoszoom` always reads back as `0`. Remember the zoom yourself.
- Live view starts by itself with the first `gp_camera_capture_preview`. Switch it off with `viewfinder` = 0.

### 7.3 Busy camera

While focusing or changing zoom, the camera answers **-110** to settings. Retry up to 40 times and **fetch a live frame between tries**, which gives it time and keeps the picture moving. Then give up with a message.

### 7.4 Focus point coordinates

The camera's coordinates are **5760 × 3840**. `eoszoomposition` is the text `"x,y"` for the **top-left corner** of a 1152 × 768 box, not its centre. With `f` as a 0 to 1 fraction of the full picture:

```
x = clamp(fx * 5760 - 576, 0, 4608)        y = clamp(fy * 3840 - 384, 0, 3072)
centreX = (x + 576) / 5760                 centreY = (y + 384) / 3840
```

Draw the focus frame around `centre`, not the clicked point: they differ near the edges.

A click at `v` (0 to 1 across the view):

```
at 1x:      f = v
at 5x/10x:  f = centre + (v - 0.5) / zoom,  limited to 0..1
```

When zooming in, set `eoszoomposition` **before** `eoszoom`. Otherwise it shows the wrong part of the picture.

### 7.5 Autofocus

1. Set `eoszoomposition` and fetch one frame, so that the frame has time to move.
2. Set `autofocusdrive` = 1.
3. Keep showing live frames for **2.0 s**.
4. Set `autofocusdrive` = 0.

**Setting 0 cancels autofocus.** Doing it straight away means the lens never moves. Before any new focus, zoom, focus step or photo, release a running autofocus first.

### 7.6 Manual focus steps

Set `manualfocusdrive` to `Near 1`, `Near 2`, `Near 3`, `Far 1`, `Far 2` or `Far 3` (1 = small, 3 = big), fetch one frame, then set `None`.

### 7.7 Taking a photo

1. Release autofocus, then `gp_camera_capture(GP_CAPTURE_IMAGE)`. It takes about 2 s.
2. For 1.5 s more, call `gp_camera_wait_for_event(100)` and collect FILE_ADDED events. With RAW + JPEG the second file arrives this way.
3. Download each file with `gp_camera_file_get`. A RAW is 26 to 28 MB. The camera calls every file `capt0000`, so use our own names.
4. Live view restarts at 1x: set the zoom again if it was 5x or 10x.

Photos go to the camera's internal memory and then to the PC, not to the memory card. Live view pauses for 2 to 4 s, which is normal.

### 7.8 Settings used

| Name | Type | Values |
|---|---|---|
| `eoszoomposition` | text | `"x,y"` |
| `eoszoom` | text | `"1"`, `"5"` |
| `autofocusdrive` | toggle | 1 start, 0 cancel |
| `manualfocusdrive` | radio | see 7.6 |
| `viewfinder` | toggle | 0 = live view off |
| `autoexposuremode` | radio | read only: `AV`, `TV`, `Manual`, `P`, `Bulb`, `Auto`, `Custom`, `C2`, `C3` |
| `iso`, `aperture`, `shutterspeed` | radio | the camera's own list |

Always use the single-config functions. Reading the whole configuration is slow.

## 8. Peaking and sharpness

Work on the decoded frame at its own resolution, before any scaling.

```
gray  = 0.299 R + 0.587 G + 0.114 B                       (0..255)
blur  = 3x3 average of gray, repeating the edge pixels
edge  = |blur(x+1,y) - blur(x-1,y)| + |blur(x,y+1) - blur(x,y-1)|     (outer border = 0)
```

**Peaking:** paint the pixel RGB (255, 40, 40) where `edge > limit`. Limits: Low 70, Medium 45, High 28. Multiply by 0.85 for magnified frames. Measure first, then paint, so that the red does not affect the score.

**Score:** `mean(edge²) / 10` over an area:

- magnified: the centre half of the frame, which is what 10x shows, so 5x and 10x give the same number
- 1x: the focus frame, a fifth of the picture around `centre`
- leave out the outermost pixel of the area

**Smoothing, in this order:**

1. After a focus click, a change between 1x and zoomed, or Reset best: forget average and best, and show "settling" for **1.0 s**. The camera sends a few garbled frames then.
2. Ignore a score above `3 × average + 5` as a corrupt frame, but accept it after 5 in a row, because then the scene really changed.
3. `average = 0.6 × average + 0.4 × score`, and `best = max(best, average)`.

It must keep up with 30 fps. Use `Span<T>` or unsafe code with reused buffers, not `GetPixel`.

Reference: on a focused subject at 5x the score was 30. One big step out of focus gave 5, and stepping back gave 30 again. Absolute numbers depend on the subject.

## 9. Structure

```
src/FiveDIIIRemote.Core      geometry, frame processing, settings, uploads (no Windows UI, no camera)
src/FiveDIIIRemote.Camera    ICameraSession, P/Invoke, camera thread, USB detection
src/FiveDIIIRemote.App       WPF windows
src/CameraTest               console program for Milestones 0-2, kept as a diagnostic tool
tests/FiveDIIIRemote.Tests
tools/                       collect-native script, installer script
```

**Threads**

| Thread | Work |
|---|---|
| UI | Windows, input, drawing the newest frame |
| Camera (one dedicated thread) | All gphoto2 calls, header repair, decoding, peaking and score |
| Upload | One job at a time |

- UI to camera: a command queue. The camera loop runs waiting commands, releases autofocus when due, fetches a frame, and repeats.
- Camera to UI: one "newest frame" slot guarded by a lock, and ordinary events for status, exposure, photo saved and session ended. Schedule a UI update only if none is pending.
- Show frames through one reused `WriteableBitmap`.
- Up to 20 failed frames in a row are tolerated, 0.1 s apart. End the session sooner if the camera has left USB.

## 10. Settings, secrets and uploads

Settings file: `%APPDATA%\5D III Remote\uploads.json`, in the same format as the Mac app:

```json
{
  "s3":  { "enabled": false, "bucket": "", "prefix": "", "region": "", "access_key_id": "", "endpoint_url": "" },
  "gcs": { "enabled": false, "bucket": "", "prefix": "", "credentials_file": "" },
  "ftp": { "enabled": false, "host": "", "port": 21, "username": "", "remote_dir": "", "tls": true }
}
```

Secrets in Windows Credential Manager (`CredWrite` / `CredRead`, generic, this PC): `5D III Remote/s3_secret_access_key` and `5D III Remote/ftp_password`.

- **Remote name:** `<prefix>/<file name>`, or just the file name without a prefix. Trim slashes from the prefix.
- **S3:** with no access key entered, use the normal AWS profile. With an endpoint URL, use path-style addresses. Test by checking that the bucket is reachable. Region default `us-east-1`.
- **GCS:** service account JSON file, or application default credentials if empty. Test by listing one object.
- **FTP:** FTPS with explicit TLS is the default and must encrypt the files as well as the login. **Verify the server's certificate; never offer to ignore errors.** Warn that plain FTP sends the password unencrypted. Create missing folders on upload. A missing folder in Test is a note, not a failure. A `remote_dir` starting with `/` counts from the server's root, otherwise from the login folder.
- Never write secrets to logs, error messages or command lines.
- Turn common errors into plain words: wrong password, bucket not found, server unreachable, certificate not trusted.

## 11. Quality requirements

- **Q1** Connected to first picture: under 5 s when the camera is awake.
- **Q2** At least 25 fps at 1x with peaking on, and stable memory over 30 minutes of live view.
- **Q3** A click or key reaches the camera within 150 ms, unless a photo is being taken.
- **Q4** No crash when the cable is pulled at any moment, including during a photo.
- **Q5** Every error message says what happened and what to do, with no raw codes on their own.
- **Q6** A log in `%LOCALAPPDATA%\5D III Remote\logs`, limited in size and without secrets.
- **Q7** Runs as a normal user. Only the installer may ask for administrator rights.
- **Q8** Readable in light and dark mode, with names on all controls for screen readers.

## 12. Milestones

### Milestone 0: driver and library (no code)

1. Install MSYS2 and the packages from 6.1.
2. With the **original** driver, run `gphoto2 --auto-detect` and `gphoto2 --summary` in the UCRT64 shell, and write down the exact errors. The app needs them to recognise a missing driver.
3. Ask the user, then let them do section 5.
4. Run `gphoto2 --auto-detect`, `gphoto2 --summary` and `gphoto2 --capture-preview`.

**Gate:** the camera is listed as *Canon EOS 5D Mark III* and a preview picture is saved. If not, try another USB port and cable, then run again with `--debug`. If it still fails, stop and discuss Plan B with the user.

### Milestone 1: live frames from C#

`CameraTest live`: connect through P/Invoke, fetch frames for 10 s with the header repair, and print the frame rate, the share of repaired frames and the sizes. Save one picture at 1x and one at 5x.

**Gate:** 25 fps or more, no undecodable frames, and both pictures look right.

### Milestone 2: full camera control

`CameraTest all`: autofocus at the centre, all focus steps, zoom, ISO changed and **set back**, one photo, clean stop, then connect again without replugging.

**Gate:** the score drops after a big focus step and recovers after the opposite one; the RAW opens; the second connection works.

### Milestone 3: the app

Main window, live picture, all controls, shortcuts, peaking, score, full screen.

**Gate:** the user shoots with it for 10 minutes.

### Milestone 4: uploads

**Gate:** tested against local servers (for example MinIO, a GCS emulator and an FTPS server), including wrong passwords and an untrusted certificate. The user tests the real services.

### Milestone 5: installer

Inno Setup installer with icon, Start menu entry, licenses and driver instructions.

**Gate:** works on a PC, or a clean Windows Sandbox, that has no .NET or MSYS2. The sandbox has no camera, so check there only that it starts. Windows SmartScreen will warn, because the installer is not signed; explain that in the README.

## 13. Tests

**Without the camera (xUnit)**

- Geometry: centre, all four corners, clamping, clicks at 1x, 5x and 10x
- Header repair: good, broken, and broken before any good frame
- Edge and score: a flat picture scores 0; a blurred picture scores below the sharp one
- Smoothing: settling, one spike ignored, a lasting change accepted
- Focus key throttle: 10 quick presses give at most 2 waiting moves
- File names: two photos in the same second, and the RAW + JPEG pair
- Settings: save and load, missing file, damaged file
- A fake `ICameraSession` that plays generated frames, so the whole window can be run without a camera

**With the camera (checklist, record the results)**

| Test | Expected |
|---|---|
| Start with the camera off, then switch it on | Status changes by itself |
| Original driver still installed | Setup page, not a cryptic error |
| Click a near and then a far object | Focus moves each time |
| 5x and 10x near each corner | Shows the clicked area |
| Click while zoomed | View re-centres there |
| Hold `;` for 3 s and let go | Lens stops almost at once |
| Photo at 1x, 5x and 10x | Saved, zoom restored |
| RAW + JPEG | Two files |
| Mode dial M, Av, Tv, then Refresh | The right controls are enabled |
| Type `;`, `'`, `p` and a space into a password field | Text only, no camera action |
| Pull the cable during live view, and during a photo | Clear message, can start again |
| Close the app during live view | The camera works normally afterwards |
| 30 minutes of live view | Memory stable |

Put back any camera setting a test changes, and tell the user about test photos.

## 14. Known limits to state in the README

- Only the Canon EOS 5D Mark III
- EOS Utility and Windows import do not see the camera while WinUSB is installed
- 10x is an enlarged 5x picture
- Autofocus works by contrast, so it can pick the background in dim or flat light
- Photos are not saved to the memory card
- Uploads are not retried, and a remote file with the same name is replaced
- Independent project, not affiliated with Canon

## 15. Open questions for the user

Ask these before Milestone 3, and use the default if there is no preference.

1. Is it acceptable that EOS Utility stops seeing the camera until the driver is switched back? **This must be answered before Milestone 0, step 3.**
2. Same GitHub repository in a `windows/` folder, or a new one? *Default: `windows/` in the existing repository.*
3. Is Shift for medium focus steps fine, since Windows has no Cmd key? *Default: yes.*

## 16. Reference source (Mac version)

In <https://github.com/arupkamal/5d-iii-remote>:

| File | Use it for |
|---|---|
| `mac/Sources/CameraKit/CameraEngine.swift` | Camera thread, command order, focus, zoom, capture |
| `mac/Sources/CameraKit/GPhoto.swift` | How each library function is called (mind 6.3) |
| `mac/Sources/CameraKit/FrameProcessor.swift` | Header repair, peaking, score, smoothing |
| `mac/Sources/CameraKit/Geometry.swift` | Coordinates |
| `mac/Sources/App/ControlsView.swift`, `MainView.swift` | Layout and wording |
| `docs/TECHNICAL.md` | How the camera behaviour was found (written for the Python version) |

Where the Python and Swift versions differ, follow the Swift one.
