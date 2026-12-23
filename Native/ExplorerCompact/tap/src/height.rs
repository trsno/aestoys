//! Header height override.
//!
//! Explorer sizes its XAML header island from
//! `XamlIslandViewAdapter::get_DesiredSizeInPhysicalPixels` in
//! Windows.UI.FileExplorer.dll, not from the XAML content, so collapsing rows
//! can't make the header shorter on its own. The injector resolves that method
//! and its vtable slot from Microsoft's public PDB and passes them here as
//! `fe=<TimeDateStamp>-<SizeOfImage>;fn=<rva>;slot=<rva>`. We swap the slot only
//! when the loaded module matches that identity and the slot still points to
//! the method, so a Windows update can't make us patch the wrong thing.

use std::ffi::c_void;
use std::sync::atomic::{AtomicI32, AtomicUsize, Ordering};

use windows::core::{w, HRESULT};
use windows::Win32::Foundation::SIZE;
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::System::Memory::{VirtualProtect, PAGE_PROTECTION_FLAGS, PAGE_READWRITE};

use crate::log;

type GetDesiredSize = unsafe extern "system" fn(*mut c_void, *mut SIZE) -> HRESULT;

/// Height Explorer's own sizing is based on, in DIPs (same constant the
/// Windhawk File Explorer Styler scales against).
const STOCK_HEIGHT: i32 = 136;

static ORIGINAL: AtomicUsize = AtomicUsize::new(0);
/// Target header height in DIPs; 0 leaves the size alone (log only).
static HEIGHT: AtomicI32 = AtomicI32::new(0);
static LAST_LOGGED: AtomicI32 = AtomicI32::new(i32::MIN);
static INSTALL: std::sync::Mutex<()> = std::sync::Mutex::new(());

unsafe extern "system" fn hook(this: *mut c_void, size: *mut SIZE) -> HRESULT {
    let original: GetDesiredSize = std::mem::transmute(ORIGINAL.load(Ordering::Acquire));
    let hr = original(this, size);
    crate::guard("height hook", (), || {
        if hr.is_err() || size.is_null() {
            return;
        }
        let cy = (*size).cy;
        let height = HEIGHT.load(Ordering::Relaxed);
        // Only in windows whose header this TAP has rearranged: a stock header
        // squeezed to one row is unusable.
        if height > 0 && crate::thread_has_layout() {
            (*size).cy = (cy as i64 * height as i64 / STOCK_HEIGHT as i64) as i32;
        }
        if LAST_LOGGED.swap(cy, Ordering::Relaxed) != cy {
            log(&format!("DesiredSize cx={} cy={cy} -> {}", (*size).cx, (*size).cy));
        }
    });
    hr
}

pub fn set_height(dips: i32) {
    HEIGHT.store(dips, Ordering::Relaxed);
}

pub fn is_installed() -> bool {
    ORIGINAL.load(Ordering::Acquire) != 0
}

/// Parses the injector's parameters and installs the hook once per process.
pub fn install(init_data: &str) {
    // Retried by each later injection until it works (an early one may come
    // before the injector had the symbols).
    let _once = INSTALL.lock().unwrap();
    if is_installed() {
        return;
    }
    match unsafe { try_install(init_data) } {
        Ok(()) => log("height hook installed"),
        Err(e) => log(&format!("height hook NOT installed: {e}")),
    }
}

fn param<'a>(data: &'a str, key: &str) -> Option<&'a str> {
    data.split(';').find_map(|kv| kv.strip_prefix(key)?.strip_prefix('='))
}

fn hex(s: Option<&str>, what: &str) -> Result<usize, String> {
    let s = s.ok_or_else(|| format!("missing {what}"))?;
    usize::from_str_radix(s, 16).map_err(|_| format!("bad {what}: {s}"))
}

unsafe fn try_install(data: &str) -> Result<(), String> {
    let identity = param(data, "fe").ok_or("no symbol data from injector")?;
    let fn_rva = hex(param(data, "fn"), "fn")?;
    let slot_rva = hex(param(data, "slot"), "slot")?;

    let module = GetModuleHandleW(w!("Windows.UI.FileExplorer.dll")).map_err(|e| format!("module: {e}"))?;
    let base = module.0 as usize;
    let pe = base + *((base + 0x3C) as *const u32) as usize;
    let timestamp = *((pe + 8) as *const u32);
    let size_of_image = *((pe + 24 + 56) as *const u32);
    let loaded = format!("{timestamp:x}-{size_of_image:x}");
    if loaded != identity {
        return Err(format!("module identity {loaded} != {identity}"));
    }
    if slot_rva + 8 > size_of_image as usize || fn_rva >= size_of_image as usize {
        return Err("rva out of range".into());
    }

    let slot = (base + slot_rva) as *mut usize;
    let target = base + fn_rva;
    if slot.read() != target {
        return Err(format!("slot holds {:#x}, expected {target:#x}", slot.read()));
    }

    ORIGINAL.store(target, Ordering::Release);
    let mut old = PAGE_PROTECTION_FLAGS(0);
    VirtualProtect(slot as *const c_void, 8, PAGE_READWRITE, &mut old).map_err(|e| {
        ORIGINAL.store(0, Ordering::Release);   // not installed: a later injection tries again
        format!("VirtualProtect: {e}")
    })?;
    slot.write(hook as GetDesiredSize as usize);
    let mut ignored = PAGE_PROTECTION_FLAGS(0);
    let _ = VirtualProtect(slot as *const c_void, 8, old, &mut ignored);
    Ok(())
}
