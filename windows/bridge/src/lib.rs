//! A small C interface to the eos-5d3 library, for the C# app.
//!
//! Every call except `eos_usb_status` returns 0 for success or an error code.
//! 100 is added to the code if the session is over. The text of the last error
//! on the calling thread comes from `eos_last_error`.
//!
//! One thread must make all calls for a camera. Memory handed out belongs to the
//! library and stays valid until the next call of the same function.

use std::cell::RefCell;
use std::panic::{catch_unwind, AssertUnwindSafe};

use eos_5d3::{Camera, Direction, Error, FocusPoint, Photo, Setting, SettingState, Step, Zoom};
use nusb::MaybeFuture;

const FATAL: i32 = 100;
const BAD_ARGUMENT: i32 = 12;
const PANIC: i32 = 13 + FATAL;

pub struct Handle {
    camera: Camera,
    frame: Vec<u8>,
    exposure: String,
    photos: Vec<Photo>,
}

thread_local! {
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
}

fn remember(text: String) {
    LAST_ERROR.with(|e| *e.borrow_mut() = text);
}

fn code(error: &Error) -> i32 {
    let kind = match error {
        Error::NotFound => 1,
        Error::InUse(_) => 2,
        Error::Disconnected => 3,
        Error::Timeout => 4,
        Error::Busy => 5,
        Error::Refused { .. } => 6,
        Error::NotAvailable(_) => 7,
        Error::NoPhoto => 8,
        Error::Protocol(_) => 9,
        Error::Usb(_) => 10,
        _ => 11,
    };
    kind + if error.is_fatal() { FATAL } else { 0 }
}

/// Runs `body`, and turns errors and panics into codes. A panic must never
/// cross into C#.
fn guarded(body: impl FnOnce() -> Result<(), i32>) -> i32 {
    match catch_unwind(AssertUnwindSafe(body)) {
        Ok(Ok(())) => 0,
        Ok(Err(code)) => code,
        Err(_) => {
            remember("internal error in the camera library".into());
            PANIC
        }
    }
}

fn check<T>(result: eos_5d3::Result<T>) -> Result<T, i32> {
    result.map_err(|e| {
        remember(e.to_string());
        code(&e)
    })
}

fn bad(what: &str) -> i32 {
    remember(format!("bad argument: {what}"));
    BAD_ARGUMENT
}

/// # Safety
/// `handle` must be null or come from `eos_connect` and not be closed.
unsafe fn with(handle: *mut Handle, body: impl FnOnce(&mut Handle) -> Result<(), i32>) -> i32 {
    guarded(|| match handle.as_mut() {
        Some(handle) => body(handle),
        None => Err(bad("no camera")),
    })
}

/// # Safety
/// `data` and `length` must be valid for writing.
unsafe fn hand_out(bytes: &[u8], data: *mut *const u8, length: *mut usize) {
    *data = bytes.as_ptr();
    *length = bytes.len();
}

/// 0: no camera. 1: 5D Mark III, ready. 2: 5D Mark III, but without the WinUSB
/// driver. 3: another Canon device. Does not open anything.
#[no_mangle]
pub extern "C" fn eos_usb_status() -> i32 {
    catch_unwind(|| {
        let Ok(devices) = nusb::list_devices().wait() else {
            return 0;
        };
        let mut status = 0;
        for device in devices.filter(|d| d.vendor_id() == eos_5d3::VENDOR_ID) {
            if device.product_id() != eos_5d3::PRODUCT_ID {
                status = 3;
                continue;
            }
            return if has_winusb(&device) { 1 } else { 2 };
        }
        status
    })
    .unwrap_or(0)
}

#[cfg(windows)]
fn has_winusb(device: &nusb::DeviceInfo) -> bool {
    device
        .driver()
        .is_some_and(|d| d.eq_ignore_ascii_case("winusb"))
}

#[cfg(not(windows))]
fn has_winusb(_: &nusb::DeviceInfo) -> bool {
    true
}

/// # Safety
/// `data` and `length` must be valid for writing.
#[no_mangle]
pub unsafe extern "C" fn eos_last_error(data: *mut *const u8, length: *mut usize) {
    LAST_ERROR.with(|e| hand_out(e.borrow().as_bytes(), data, length));
}

/// # Safety
/// `out` must be valid for writing.
#[no_mangle]
pub unsafe extern "C" fn eos_connect(out: *mut *mut Handle) -> i32 {
    guarded(|| {
        *out = std::ptr::null_mut();
        let camera = check(Camera::connect())?;
        *out = Box::into_raw(Box::new(Handle {
            camera,
            frame: Vec::new(),
            exposure: String::new(),
            photos: Vec::new(),
        }));
        Ok(())
    })
}

/// Ends the session and frees the handle, whatever the result.
///
/// # Safety
/// `handle` must come from `eos_connect` and not be used again.
#[no_mangle]
pub unsafe extern "C" fn eos_disconnect(handle: *mut Handle) -> i32 {
    guarded(|| {
        if handle.is_null() {
            return Ok(());
        }
        let handle = Box::from_raw(handle);
        check(handle.camera.disconnect())
    })
}

/// The newest live view JPEG. The first call starts live view.
///
/// # Safety
/// `handle` as for `with`; `data` and `length` must be valid for writing.
#[no_mangle]
pub unsafe extern "C" fn eos_live_frame(
    handle: *mut Handle,
    data: *mut *const u8,
    length: *mut usize,
) -> i32 {
    with(handle, |h| {
        h.frame = check(h.camera.live_frame())?;
        hand_out(&h.frame, data, length);
        Ok(())
    })
}

/// Starts autofocus at a point (0 to 1 over the whole picture). It runs during
/// the next two seconds of `eos_live_frame` calls.
///
/// # Safety
/// `handle` as for `with`.
#[no_mangle]
pub unsafe extern "C" fn eos_autofocus(handle: *mut Handle, x: f64, y: f64) -> i32 {
    with(handle, |h| {
        check(h.camera.autofocus_at(FocusPoint::new(x, y)))
    })
}

/// 1 while autofocus runs, else 0.
///
/// # Safety
/// `handle` as for `with`.
#[no_mangle]
pub unsafe extern "C" fn eos_is_autofocusing(handle: *const Handle) -> i32 {
    handle.as_ref().is_some_and(|h| h.camera.is_autofocusing()) as i32
}

/// Magnifies (1) or not (0) around a point.
///
/// # Safety
/// `handle` as for `with`.
#[no_mangle]
pub unsafe extern "C" fn eos_set_zoom(handle: *mut Handle, magnify: i32, x: f64, y: f64) -> i32 {
    with(handle, |h| {
        if magnify == 0 {
            return check(h.camera.set_zoom(Zoom::Full));
        }
        check(h.camera.set_focus_point(FocusPoint::new(x, y)))?;
        check(h.camera.set_zoom(Zoom::X5))
    })
}

/// Moves the lens one step: 1 small, 2 medium, 3 big.
///
/// # Safety
/// `handle` as for `with`.
#[no_mangle]
pub unsafe extern "C" fn eos_nudge(handle: *mut Handle, farther: i32, size: i32) -> i32 {
    with(handle, |h| {
        let step = match size {
            1 => Step::Small,
            2 => Step::Medium,
            3 => Step::Big,
            _ => return Err(bad("focus step")),
        };
        let direction = if farther != 0 {
            Direction::Farther
        } else {
            Direction::Nearer
        };
        check(h.camera.nudge_focus(direction, step))
    })
}

/// The exposure settings as lines of tab-separated fields:
/// `mode <label>`, then for iso, aperture and shutter
/// `<name> <code> <label> [<code> <label> ...]`, the current value first.
///
/// # Safety
/// `handle` as for `with`; `data` and `length` must be valid for writing.
#[no_mangle]
pub unsafe extern "C" fn eos_exposure(
    handle: *mut Handle,
    data: *mut *const u8,
    length: *mut usize,
) -> i32 {
    with(handle, |h| {
        let e = check(h.camera.exposure())?;
        h.exposure = format!(
            "mode\t{}\n{}\n{}\n{}",
            e.mode,
            line("iso", &e.iso),
            line("aperture", &e.aperture),
            line("shutter", &e.shutter)
        );
        hand_out(h.exposure.as_bytes(), data, length);
        Ok(())
    })
}

fn line(name: &str, setting: &SettingState) -> String {
    let mut text = name.to_string();
    for choice in std::iter::once(&setting.current).chain(&setting.choices) {
        text.push_str(&format!("\t{}\t{}", choice.code, choice.label));
    }
    text
}

/// Changes ISO (0), aperture (1) or shutter speed (2) to one of its codes.
///
/// # Safety
/// `handle` as for `with`.
#[no_mangle]
pub unsafe extern "C" fn eos_set(handle: *mut Handle, setting: i32, code: u16) -> i32 {
    with(handle, |h| {
        let setting = match setting {
            0 => Setting::Iso,
            1 => Setting::Aperture,
            2 => Setting::Shutter,
            _ => return Err(bad("setting")),
        };
        check(h.camera.set(setting, code))
    })
}

/// Takes a photo and keeps its files until `eos_free_photos` or the next photo.
///
/// # Safety
/// `handle` as for `with`; `count` must be valid for writing.
#[no_mangle]
pub unsafe extern "C" fn eos_take_photo(handle: *mut Handle, count: *mut i32) -> i32 {
    with(handle, |h| {
        *count = 0;
        h.photos.clear();
        h.photos = check(h.camera.take_photo())?;
        *count = h.photos.len() as i32;
        Ok(())
    })
}

/// One file of the last photo. `is_raw` is 1 for CR2 and 0 for JPG.
///
/// # Safety
/// `handle` as for `with`; the other pointers must be valid for writing.
#[no_mangle]
pub unsafe extern "C" fn eos_photo(
    handle: *mut Handle,
    index: i32,
    is_raw: *mut i32,
    data: *mut *const u8,
    length: *mut usize,
) -> i32 {
    with(handle, |h| {
        let photo = h.photos.get(index as usize).ok_or_else(|| bad("photo"))?;
        *is_raw = (photo.extension == "CR2") as i32;
        hand_out(&photo.data, data, length);
        Ok(())
    })
}

/// # Safety
/// `handle` as for `with`.
#[no_mangle]
pub unsafe extern "C" fn eos_free_photos(handle: *mut Handle) {
    if let Some(h) = handle.as_mut() {
        h.photos = Vec::new();
    }
}
