//! Caption buttons (minimize, maximize, close) as tall as the one-row header.
//!
//! Explorer's window has a Windows App SDK `AppWindow` (Microsoft.UI.Windowing
//! is loaded in Explorer). Its title bar's `PreferredHeightOption` picks the
//! height Windows draws the caption buttons at: Standard (32 DIP) or Tall
//! (48 DIP). There is no free height: the layout asks for Tall, unless rules.txt
//! says `@caption-buttons stock`.
//! Calls go through the raw vtables (no Microsoft.UI bindings in windows-rs).
use std::ffi::c_void;

use windows::core::{w, Interface, GUID, HRESULT, HSTRING, PCSTR};
use windows::Foundation::IReference;
use windows::UI::Color;
use windows::Win32::Foundation::HWND;
use windows::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};

use crate::log;

const IID_APPWINDOW_STATICS: GUID = GUID::from_u128(0x3c315c24_d540_5d72_b518_b226b83627cb);
const IID_TITLEBAR2: GUID = GUID::from_u128(0x86faed38_748a_5b4b_9ccf_3ba0496c9041);
const SLOT_GET_FROM_WINDOW_ID: usize = 9; // IAppWindowStatics::GetFromWindowId(WindowId, out AppWindow)
const SLOT_GET_TITLEBAR: usize = 16; // IAppWindow::get_TitleBar
const SLOT_GET_EXTENDS: usize = 24; // IAppWindowTitleBar::get_ExtendsContentIntoTitleBar
const SLOT_PUT_EXTENDS: usize = 25; // IAppWindowTitleBar::put_ExtendsContentIntoTitleBar
const SLOT_RESET_TO_DEFAULT: usize = 37;
const SLOT_GET_HEIGHT_OPTION: usize = 6; // IAppWindowTitleBar2::get_PreferredHeightOption
const SLOT_PUT_HEIGHT_OPTION: usize = 7; // IAppWindowTitleBar2::put_PreferredHeightOption
const IID_TITLEBAR3: GUID = GUID::from_u128(0x07146e74_0410_5597_aba7_1af276d2ae07);
const SLOT_PUT_THEME: usize = 7; // IAppWindowTitleBar3::put_PreferredTheme
const THEME_DEFAULT_APP_MODE: i32 = 1; // TitleBarTheme.UseDefaultAppMode

pub const STANDARD: i32 = 0;
pub const TALL: i32 = 1;

unsafe fn slot(object: *mut c_void, index: usize) -> usize {
    *(*(object as *const *const usize)).add(index)
}

unsafe fn release(object: *mut c_void) {
    if !object.is_null() {
        let f: unsafe extern "system" fn(*mut c_void) -> u32 = std::mem::transmute(slot(object, 2));
        f(object);
    }
}

unsafe fn query(object: *mut c_void, iid: &GUID) -> *mut c_void {
    let f: unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> HRESULT = std::mem::transmute(slot(object, 0));
    let mut out = std::ptr::null_mut();
    if f(object, iid, &mut out).is_ok() { out } else { std::ptr::null_mut() }
}

/// IAppWindowTitleBar of the window (caller releases), or null.
unsafe fn title_bar(root: HWND) -> *mut c_void {
    let Ok(module) = GetModuleHandleW(w!("Microsoft.UI.Windowing.dll")) else {
        log("caption buttons: Microsoft.UI.Windowing.dll isn't loaded");
        return std::ptr::null_mut();
    };
    let Some(get_factory) = GetProcAddress(module, PCSTR(b"DllGetActivationFactory\0".as_ptr())) else { return std::ptr::null_mut() };
    let get_factory: unsafe extern "system" fn(*mut c_void, *mut *mut c_void) -> HRESULT = std::mem::transmute(get_factory);
    let name = HSTRING::from("Microsoft.UI.Windowing.AppWindow");
    let mut factory = std::ptr::null_mut();
    let hr = get_factory(std::mem::transmute_copy(&name), &mut factory);
    if hr.is_err() || factory.is_null() {
        log(&format!("caption buttons: no AppWindow factory ({hr:?})"));
        return std::ptr::null_mut();
    }
    let statics = query(factory, &IID_APPWINDOW_STATICS);
    release(factory);
    if statics.is_null() {
        return std::ptr::null_mut();
    }
    let get: unsafe extern "system" fn(*mut c_void, u64, *mut *mut c_void) -> HRESULT = std::mem::transmute(slot(statics, SLOT_GET_FROM_WINDOW_ID));
    let mut app_window = std::ptr::null_mut();
    let hr = get(statics, root.0 as u64, &mut app_window);
    release(statics);
    if hr.is_err() || app_window.is_null() {
        log(&format!("caption buttons: no AppWindow for the window ({hr:?})"));
        return std::ptr::null_mut();
    }
    let get_bar: unsafe extern "system" fn(*mut c_void, *mut *mut c_void) -> HRESULT = std::mem::transmute(slot(app_window, SLOT_GET_TITLEBAR));
    let mut bar = std::ptr::null_mut();
    let _ = get_bar(app_window, &mut bar);
    release(app_window);
    bar
}

/// Sets the caption button height option (STANDARD or TALL) of a top-level Explorer window.
/// False when that didn't work (its title bar may not be ready yet).
pub unsafe fn set_height_option(root: HWND, option: i32) -> bool {
    let bar = title_bar(root);
    if bar.is_null() {
        return false;
    }
    if option == STANDARD {
        // Back to Explorer's own title bar: undo extending, height and colours at once.
        let reset: unsafe extern "system" fn(*mut c_void) -> HRESULT = std::mem::transmute(slot(bar, SLOT_RESET_TO_DEFAULT));
        let hr = reset(bar);
        release(bar);
        log(&format!("caption buttons: back to stock ({hr:?})"));
        return hr.is_ok();
    }
    let get_extends: unsafe extern "system" fn(*mut c_void, *mut u8) -> HRESULT = std::mem::transmute(slot(bar, SLOT_GET_EXTENDS));
    let mut extends = 0u8;
    let _ = get_extends(bar, &mut extends);
    // The height option only applies to a title bar the content extends into; then Windows
    // App SDK draws the caption buttons instead of DWM, at the chosen height.
    let put_extends: unsafe extern "system" fn(*mut c_void, u8) -> HRESULT = std::mem::transmute(slot(bar, SLOT_PUT_EXTENDS));
    let ext_hr = if extends == 0 { put_extends(bar, 1) } else { HRESULT(0) };
    button_colours(bar);
    // Glyphs in the app's light/dark colours, not the title bar accent colour.
    let bar3 = query(bar, &IID_TITLEBAR3);
    if !bar3.is_null() {
        let put_theme: unsafe extern "system" fn(*mut c_void, i32) -> HRESULT = std::mem::transmute(slot(bar3, SLOT_PUT_THEME));
        let hr = put_theme(bar3, THEME_DEFAULT_APP_MODE);
        if hr.is_err() {
            log(&format!("caption buttons: theme ({hr:?})"));
        }
        release(bar3);
    }
    let bar2 = query(bar, &IID_TITLEBAR2);
    release(bar);
    if bar2.is_null() {
        log("caption buttons: no IAppWindowTitleBar2");
        return false;
    }
    let get_opt: unsafe extern "system" fn(*mut c_void, *mut i32) -> HRESULT = std::mem::transmute(slot(bar2, SLOT_GET_HEIGHT_OPTION));
    let put_opt: unsafe extern "system" fn(*mut c_void, i32) -> HRESULT = std::mem::transmute(slot(bar2, SLOT_PUT_HEIGHT_OPTION));
    let mut was = -1;
    let _ = get_opt(bar2, &mut was);
    let hr = if was != option { put_opt(bar2, option) } else { HRESULT(0) };
    release(bar2);
    log(&format!("caption buttons: extends {extends} -> 1 ({ext_hr:?}), height option {was} -> {option} ({hr:?})"));
    ext_hr.is_ok() && hr.is_ok()
}

// A boxed, always-transparent Windows.UI.Color (IReference<Color>): the title bar
// colours take one, and windows-rs can't implement generic interfaces. It is a
// static object, so AddRef/Release don't count.
#[repr(C)]
struct ColorBox {
    vtbl: *const ColorBoxVtbl,
    color: Color,
}
#[repr(C)]
struct ColorBoxVtbl {
    query: unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> HRESULT,
    add_ref: unsafe extern "system" fn(*mut c_void) -> u32,
    release: unsafe extern "system" fn(*mut c_void) -> u32,
    get_iids: unsafe extern "system" fn(*mut c_void, *mut u32, *mut *mut GUID) -> HRESULT,
    get_class_name: unsafe extern "system" fn(*mut c_void, *mut *mut c_void) -> HRESULT,
    get_trust_level: unsafe extern "system" fn(*mut c_void, *mut i32) -> HRESULT,
    value: unsafe extern "system" fn(*mut c_void, *mut Color) -> HRESULT,
}
unsafe extern "system" fn cb_query(this: *mut c_void, iid: *const GUID, out: *mut *mut c_void) -> HRESULT {
    let iid = *iid;
    if iid == windows::core::IUnknown::IID || iid == windows::core::IInspectable::IID || iid == IReference::<Color>::IID {
        *out = this;
        HRESULT(0)
    } else {
        *out = std::ptr::null_mut();
        HRESULT(0x80004002u32 as i32) // E_NOINTERFACE
    }
}
unsafe extern "system" fn cb_ref(_: *mut c_void) -> u32 { 1 }
unsafe extern "system" fn cb_iids(_: *mut c_void, n: *mut u32, iids: *mut *mut GUID) -> HRESULT {
    *n = 0;
    *iids = std::ptr::null_mut();
    HRESULT(0)
}
unsafe extern "system" fn cb_name(_: *mut c_void, name: *mut *mut c_void) -> HRESULT {
    *name = std::ptr::null_mut();
    HRESULT(0)
}
unsafe extern "system" fn cb_trust(_: *mut c_void, level: *mut i32) -> HRESULT {
    *level = 0;
    HRESULT(0)
}
unsafe extern "system" fn cb_value(this: *mut c_void, out: *mut Color) -> HRESULT {
    *out = (*(this as *const ColorBox)).color;
    HRESULT(0)
}
static COLOR_BOX_VTBL: ColorBoxVtbl = ColorBoxVtbl {
    query: cb_query, add_ref: cb_ref, release: cb_ref, get_iids: cb_iids, get_class_name: cb_name, get_trust_level: cb_trust, value: cb_value,
};
/// A boxed colour that lives for the rest of the process (one per distinct colour).
fn boxed(a: u8, r: u8, g: u8, b: u8) -> *mut c_void {
    static BOXES: std::sync::Mutex<Vec<(u32, usize)>> = std::sync::Mutex::new(Vec::new());
    let key = u32::from_be_bytes([a, r, g, b]);
    let mut boxes = BOXES.lock().unwrap();
    if let Some(&(_, p)) = boxes.iter().find(|(k, _)| *k == key) {
        return p as *mut c_void;
    }
    let p = Box::into_raw(Box::new(ColorBox { vtbl: &COLOR_BOX_VTBL, color: Color { A: a, R: r, G: g, B: b } })) as usize;
    boxes.push((key, p));
    p as *mut c_void
}

/// Whether apps use the light theme (Explorer follows it).
pub fn light_theme() -> bool {
    use windows::Win32::System::Registry::{RegGetValueW, HKEY_CURRENT_USER, RRF_RT_REG_DWORD};
    let mut v = 0u32;
    let mut size = 4u32;
    unsafe {
        RegGetValueW(HKEY_CURRENT_USER, w!("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize"), w!("AppsUseLightTheme"),
            RRF_RT_REG_DWORD, None, Some(&mut v as *mut u32 as *mut c_void), Some(&mut size)).is_ok() && v != 0
    }
}

/// Caption button colours like Explorer's own: no background (the header shows through; Windows
/// would use the title bar accent colour, which Explorer's header never does), glyphs in the
/// app theme's colours, and the usual faint hover and press shading.
unsafe fn button_colours(bar: *mut c_void) {
    let light = light_theme();
    let (ink, shade) = if light { (0u8, 0u8) } else { (255u8, 255u8) };
    let settings: [(usize, *mut c_void); 8] = [
        (9, boxed(0, 0, 0, 0)),                              // ButtonBackgroundColor
        (17, boxed(0, 0, 0, 0)),                             // ButtonInactiveBackgroundColor
        (11, boxed(255, ink, ink, ink)),                     // ButtonForegroundColor
        (19, boxed(255, 140, 140, 140)),                     // ButtonInactiveForegroundColor
        (13, boxed(if light { 0x10 } else { 0x15 }, shade, shade, shade)), // ButtonHoverBackgroundColor
        (15, boxed(255, ink, ink, ink)),                     // ButtonHoverForegroundColor
        (21, boxed(if light { 0x0A } else { 0x0B }, shade, shade, shade)), // ButtonPressedBackgroundColor
        (23, boxed(255, ink, ink, ink)),                     // ButtonPressedForegroundColor
    ];
    for (s, colour) in settings {
        let put: unsafe extern "system" fn(*mut c_void, *mut c_void) -> HRESULT = std::mem::transmute(slot(bar, s));
        let hr = put(bar, colour);
        if hr.is_err() {
            log(&format!("caption buttons: colour slot {s} ({hr:?})"));
        }
    }
}
