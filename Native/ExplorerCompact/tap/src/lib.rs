//! XAML Diagnostics TAP that aestoys loads into explorer.exe (through
//! `InitializeXamlDiagnosticsEx`) for the experimental compact Explorer header.
//!
//! - Each Explorer window has its own XAML UI thread. A `Watcher` per thread
//!   receives every element added to or removed from that thread's tree.
//! - Elements matched by `rules.txt` get properties set; the original values
//!   are remembered so turning the layout off puts everything back.
//! - aestoys turns the layout on and off by writing `enabled` (`1`/`0`) in the
//!   data folder. A background thread notices and posts a message to each UI
//!   thread's message-only window, so the changes run on the owning thread.
//! - The header height comes from a vtable hook (see `height.rs`).
#![allow(non_snake_case)]

mod caption;
mod height;
mod ops;
mod rules;
mod xamlom;

use std::collections::HashMap;
use std::ffi::c_void;
use std::io::Write;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, Once, OnceLock};

use windows::core::{implement, w, IUnknown, Interface, Result, GUID, HRESULT, HSTRING, PCWSTR};
use windows::Win32::Foundation::{
    BOOL, CLASS_E_CLASSNOTAVAILABLE, E_FAIL, E_POINTER, E_UNEXPECTED, HMODULE, HWND, LPARAM, LRESULT, RECT, S_FALSE, S_OK,
    WPARAM,
};
use windows::Win32::Storage::FileSystem::{
    FindFirstChangeNotificationW, FindNextChangeNotification, FILE_NOTIFY_CHANGE_FILE_NAME, FILE_NOTIFY_CHANGE_LAST_WRITE,
};
use windows::Win32::Foundation::POINT;
use windows::Win32::Graphics::Gdi::ScreenToClient;
use windows::Win32::System::Com::{IClassFactory, IClassFactory_Impl};
use windows::Win32::UI::HiDpi::{GetDpiForWindow, GetSystemMetricsForDpi};
use windows::Win32::UI::Shell::{DefSubclassProc, GetWindowSubclass, RemoveWindowSubclass, SetWindowSubclass};
use windows::Win32::UI::Accessibility::{SetWinEventHook, HWINEVENTHOOK};
use windows::Win32::System::LibraryLoader::{
    GetModuleFileNameW, GetModuleHandleW, GetProcAddress, GetModuleHandleExW, GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
};
use windows::Win32::System::Ole::{IObjectWithSite, IObjectWithSite_Impl};
use windows::Win32::System::Threading::{GetCurrentThreadId, WaitForSingleObject, INFINITE};
use windows::Win32::UI::WindowsAndMessaging::*;

use xamlom::*;

/// {6B3E1A52-9C47-4D0E-8F2A-3C5D7E91B4A8}
pub const CLSID_TAP: GUID = GUID::from_u128(0x6b3e1a52_9c47_4d0e_8f2a_3c5d7e91b4a8);

const WM_APP_STATE: u32 = WM_APP + 1;
/// Let go of the diagnostics connection (another window is closing).
const WM_APP_DETACH: u32 = WM_APP + 2;
const RELAYOUT_TIMER: usize = 1;
/// Finds title bar drag windows of Explorer windows opened later on this thread.
const SCAFFOLD_TIMER: usize = 2;

// ---------------------------------------------------------------------------
// Data folder and logging
// ---------------------------------------------------------------------------

static DATA_DIR: OnceLock<String> = OnceLock::new();

pub(crate) fn data_dir() -> &'static str {
    DATA_DIR.get().map(String::as_str).unwrap_or(".")
}

/// The open log and how much is in it.
static LOG: Mutex<Option<(std::fs::File, u64)>> = Mutex::new(None);
const LOG_MAX: u64 = 1 << 20;

pub(crate) fn log(msg: &str) {
    let Ok(mut guard) = LOG.lock() else { return };
    // Keep logs small: past 1 MB the log becomes .old and a new one starts.
    let full = guard.as_ref().is_some_and(|(_, size)| *size > LOG_MAX);
    if full {
        *guard = None;
    }
    if guard.is_none() {
        let dir = format!("{}\\logs", data_dir());
        let _ = std::fs::create_dir_all(&dir);
        let path = format!("{dir}\\tap-{}.log", std::process::id());
        let mut size = std::fs::metadata(&path).map(|m| m.len()).unwrap_or(0);
        if size > LOG_MAX {
            size = if std::fs::rename(&path, format!("{path}.old")).is_ok() { 0 } else { size };
        }
        // (Couldn't be renamed: start over in place.)
        let over = size > LOG_MAX;
        let file = std::fs::OpenOptions::new().create(true).append(!over).write(true).truncate(over).open(path).ok();
        *guard = file.map(|f| (f, if over { 0 } else { size }));
    }
    if let Some((f, size)) = guard.as_mut() {
        let tid = unsafe { GetCurrentThreadId() };
        let line = format!("[{tid}] {msg}\n");
        let _ = f.write_all(line.as_bytes());
        *size += line.len() as u64;
    }
}

/// Runs `f`, turning a panic into `default`. A panic must never unwind into
/// Explorer's frames.
pub(crate) fn guard<T>(what: &str, default: T, f: impl FnOnce() -> T) -> T {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(v) => v,
        Err(_) => {
            log(&format!("PANIC in {what}"));
            default
        }
    }
}

// ---------------------------------------------------------------------------
// Shared state
// ---------------------------------------------------------------------------

struct ElementInfo {
    ty: String,
    name: String,
    parent: InstanceHandle,
    thread: u32,
    /// Known from a connection we let go of; not seen again yet through a new one.
    stale: bool,
}

/// Every live element seen by any watcher.
static ELEMENTS: Mutex<Option<HashMap<InstanceHandle, ElementInfo>>> = Mutex::new(None);
/// Changes made per matched element, for undo.
static APPLIED: Mutex<Option<HashMap<InstanceHandle, Vec<ops::Change>>>> = Mutex::new(None);
/// Per UI thread: message window and that thread's tree service and diagnostics (raw, AddRef'd; 0
/// while disconnected, see "Closing windows").
static THREADS: Mutex<Option<HashMap<u32, (isize, usize, usize)>>> = Mutex::new(None);
/// UI threads that have had an Explorer window.
static HAD_WINDOW: Mutex<Vec<u32>> = Mutex::new(Vec::new());
/// Every connection's tree service and callback (raw, AddRef'd).
static WATCHES: Mutex<Vec<(usize, usize)>> = Mutex::new(Vec::new());
/// UI threads whose window has closed: (thread id, handle, since). The open handle also keeps
/// Windows from giving the id to a new thread.
static ENDING: Mutex<Vec<(u32, isize, std::time::Instant)>> = Mutex::new(Vec::new());
/// Set from a window's closing until its thread has ended: no connections meanwhile.
static DRAINING: AtomicBool = AtomicBool::new(false);
/// Dispatchers already watched (raw, AddRef'd), so re-injection can't double up.
static DISPATCHERS: Mutex<Vec<usize>> = Mutex::new(Vec::new());

/// Layout on (enabled by aestoys, and the height hook works if one is needed).
static ACTIVE: AtomicBool = AtomicBool::new(false);
static RULES: Mutex<Option<Arc<Vec<rules::Rule>>>> = Mutex::new(None);

fn map<K, V>(m: &mut Option<HashMap<K, V>>) -> &mut HashMap<K, V> {
    m.get_or_insert_with(HashMap::new)
}

fn read_enabled() -> bool {
    std::fs::read_to_string(format!("{}\\enabled", data_dir())).map(|s| s.trim() == "1").unwrap_or(false)
}

/// Re-reads `enabled` and the rules. Returns whether the layout is active.
fn refresh_state() -> bool {
    let on = read_enabled();
    let height: i32 = rules::option("header-height").and_then(|v| v.parse().ok()).unwrap_or(0);
    height::set_height(if on { height } else { 0 });
    // Fail closed: the one-row layout only makes sense in a shorter header.
    let active = on && (height == 0 || height::is_installed());
    if on && !active {
        log("header-height is set but the height hook is unavailable; leaving Explorer stock");
    }
    *RULES.lock().unwrap() = Some(Arc::new(if active { rules::load() } else { Vec::new() }));
    TALL_CAPTION.store(!rules::option("caption-buttons").is_some_and(|v| v.eq_ignore_ascii_case("stock")), Ordering::Release);
    ACTIVE.store(active, Ordering::Release);
    log(&format!("state: {}", if active { "on" } else { "off" }));
    active
}

fn current_rules() -> Arc<Vec<rules::Rule>> {
    RULES.lock().unwrap().clone().unwrap_or_default()
}

/// Watches the data folder; when `enabled` or `rules.txt` changes, refreshes
/// the state and tells every UI thread.
// ---------------------------------------------------------------------------
// Attaching to new windows from inside Explorer
//
// Each Explorer window has its own XAML thread and diagnostics endpoint. Rather
// than wait for aestoys to notice the window and run the injector (by which
// time the stock header has been on screen for a second), the TAP watches its
// own process for new XAML windows and connects to their endpoints itself,
// as soon as they exist, so the layout is in place before the first frame.
// ---------------------------------------------------------------------------

static INIT: OnceLock<String> = OnceLock::new();

/// Diagnostics endpoints this TAP is connected to: name -> (UI thread, or 0
/// until its first element arrives; when connected). Reconnecting an endpoint
/// invalidates every handle from the earlier connection, so a connected one is
/// never touched again while its thread lives.
static CONNECTED: Mutex<Option<HashMap<String, (u32, std::time::Instant)>>> = Mutex::new(None);

fn thread_alive(tid: u32) -> bool {
    use windows::Win32::System::Threading::{GetExitCodeThread, OpenThread, THREAD_QUERY_LIMITED_INFORMATION};
    unsafe {
        let Ok(h) = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, false, tid) else { return false };
        let mut code = 0u32;
        let ok = GetExitCodeThread(h, &mut code).is_ok() && code == 259; // STILL_ACTIVE
        let _ = windows::Win32::Foundation::CloseHandle(h);
        ok
    }
}

/// Whether `hwnd` is still the message window made on thread `tid`. Windows destroys it with its
/// thread and gives the id to a new thread later, so this tells the two apart.
fn is_message_window_of(hwnd: isize, tid: u32) -> bool {
    let hwnd = HWND(hwnd as *mut c_void);
    unsafe { IsWindow(hwnd).as_bool() && GetWindowThreadProcessId(hwnd, None) == tid }
}

/// Whether the UI thread `tid` (that thread, not an earlier one with its id) is being watched.
fn is_watched(tid: u32) -> bool {
    map(&mut THREADS.lock().unwrap()).get(&tid).is_some_and(|(hwnd, vts, _)| *vts != 0 && is_message_window_of(*hwnd, tid))
}

/// Forgets everything about UI threads that have ended (their windows were closed), so a new thread
/// that gets the same id starts clean. XAML objects are leaked, not released: they belong to a
/// thread that no longer exists.
fn purge_ended_threads() {
    // Held throughout, so a new thread with a purged id can't register (see ensure_thread) in between.
    let mut threads = THREADS.lock().unwrap();
    let threads = map(&mut threads);
    let ended: Vec<u32> = threads.iter().filter(|(tid, (hwnd, _, _))| !is_message_window_of(*hwnd, **tid)).map(|(tid, _)| *tid).collect();
    if !ended.is_empty() {
        let mut gone = Vec::new();
        map(&mut ELEMENTS.lock().unwrap()).retain(|h, e| {
            let keep = !ended.contains(&e.thread);
            if !keep {
                gone.push(*h);
            }
            keep
        });
        for h in &gone {
            std::mem::forget(map(&mut APPLIED.lock().unwrap()).remove(h));
            map(&mut PENDING.lock().unwrap()).remove(h);
        }
        map(&mut CONTROL_RECTS.lock().unwrap()).retain(|tid, _| !ended.contains(tid));
        map(&mut CONNECTED.lock().unwrap()).retain(|_, (tid, _)| !ended.contains(tid));
        HAD_WINDOW.lock().unwrap().retain(|tid| !ended.contains(tid));
        threads.retain(|tid, _| !ended.contains(tid));
        log(&format!("forgot {} ended UI thread(s), {} element(s)", ended.len(), gone.len()));
    }
    let exists = |h: &isize| unsafe { IsWindow(HWND(*h as *mut c_void)).as_bool() };
    map(&mut CAPTION.lock().unwrap()).retain(|h, _| exists(h));
    map(&mut REGIONS.lock().unwrap()).retain(|h, _| exists(h));
}

// ---------------------------------------------------------------------------
// Closing windows
//
// Every diagnostics connection holds the elements of every UI thread, not just its own, and a
// thread whose elements are held never ends: Explorer would keep each closed window's thread and
// XAML for as long as it runs. Letting go afterwards doesn't help. So when a window closes, all
// connections are dropped at once, and the windows still open are connected again when the closed
// one's thread has ended. What was changed on them stays as it is meanwhile.
// ---------------------------------------------------------------------------

/// Drops this thread's own references to the connection it was found through.
unsafe fn release_thread_refs() {
    let refs = map(&mut THREADS.lock().unwrap()).get_mut(&GetCurrentThreadId()).map(|e| (std::mem::take(&mut e.1), std::mem::take(&mut e.2)));
    for p in refs.map(|(v, d)| [v, d]).into_iter().flatten().filter(|p| *p != 0) {
        drop(IUnknown::from_raw(p as *mut c_void));
    }
}

/// WM_APP_DETACH, on a window that stays open.
unsafe fn detach_thread() {
    release_thread_refs();
    let tid = GetCurrentThreadId();
    let mut mine = Vec::new();
    for (h, e) in map(&mut ELEMENTS.lock().unwrap()).iter_mut().filter(|(_, e)| e.thread == tid) {
        e.stale = true;
        mine.push(*h);
    }
    let mut pending = PENDING.lock().unwrap();
    for h in mine {
        map(&mut pending).remove(&h);
    }
}

/// Forgets elements of this thread: all, or those that didn't come back after reconnecting.
unsafe fn forget_elements(only_stale: bool) -> (usize, usize) {
    let tid = GetCurrentThreadId();
    let mut gone = Vec::new();
    let mut kept = 0;
    map(&mut ELEMENTS.lock().unwrap()).retain(|h, e| {
        let keep = e.thread != tid || (only_stale && !e.stale);
        if !keep {
            gone.push(*h);
        } else if e.thread == tid {
            kept += 1;
        }
        keep
    });
    for h in &gone {
        map(&mut PENDING.lock().unwrap()).remove(h);
        let changes = map(&mut APPLIED.lock().unwrap()).remove(h);
        if let Some(changes) = changes {
            ops::forget(changes);
        }
    }
    (gone.len(), kept)
}

/// This thread's Explorer window has closed: lets go of everything, so the thread can end.
/// `hwnd` is its message window.
unsafe fn window_gone(hwnd: HWND) {
    use windows::Win32::System::Threading::{OpenThread, THREAD_SYNCHRONIZE};
    let tid = GetCurrentThreadId();
    // One closing window at a time: each has to do the last release of its own elements. Waits
    // answering sent messages, as the other one may be sending this thread WM_APP_DETACH.
    static CLOSING: Mutex<()> = Mutex::new(());
    let mut turn = CLOSING.try_lock();
    let since = std::time::Instant::now();
    while turn.is_err() && since.elapsed().as_millis() < 2000 {
        let mut msg = MSG::default();
        let _ = PeekMessageW(&mut msg, None, 0, 0, PM_NOREMOVE | PM_QS_SENDMESSAGE);
        std::thread::sleep(std::time::Duration::from_millis(2));
        turn = CLOSING.try_lock();
    }
    let first = {
        // Both under the lock: reconnect_when_ended ends the draining when it finds the list empty.
        let mut ending = ENDING.lock().unwrap();
        let first = !DRAINING.swap(true, Ordering::AcqRel);
        if let Ok(thread) = OpenThread(THREAD_SYNCHRONIZE, false, tid) {
            ending.push((tid, thread.0 as isize, std::time::Instant::now()));
        }
        first
    };
    release_thread_refs();
    map(&mut THREADS.lock().unwrap()).remove(&tid);
    HAD_WINDOW.lock().unwrap().retain(|t| *t != tid);
    map(&mut CONTROL_RECTS.lock().unwrap()).remove(&tid);
    let (gone, _) = forget_elements(false);
    let others: Vec<isize> = map(&mut THREADS.lock().unwrap()).values().map(|(hwnd, _, _)| *hwnd).collect();
    for other in &others {
        // Sent, not posted: the last references are to go on this thread, below.
        let sent = SendMessageTimeoutW(HWND(*other as *mut c_void), WM_APP_DETACH, WPARAM(0), LPARAM(0), SMTO_NORMAL, 1000, None);
        if sent.0 == 0 {
            log("another window didn't let go in time");
        }
    }
    release_connections();
    log(&format!("window of UI thread {tid} closed ({gone} elements, {} other windows)", others.len()));
    let _ = DestroyWindow(hwnd);
    if first {
        std::thread::spawn(|| guard("reconnect", (), || reconnect_when_ended()));
    }
}

/// Unadvises and releases every connection.
unsafe fn release_connections() {
    let watches = std::mem::take(&mut *WATCHES.lock().unwrap());
    for (vts, callback) in watches {
        let vts = IVisualTreeService2::from_raw(vts as *mut c_void);
        let _ = vts.UnadviseVisualTreeChange(callback as *mut c_void);   // fails if it never got to advise
        drop(IUnknown::from_raw(callback as *mut c_void));
    }
    let dispatchers = std::mem::take(&mut *DISPATCHERS.lock().unwrap());
    for dispatcher in dispatchers {
        drop(IUnknown::from_raw(dispatcher as *mut c_void));
    }
    map(&mut CONNECTED.lock().unwrap()).clear();
}

/// Releases one connection that never came to anything, unless release_connections already did.
unsafe fn release_connection(callback: usize, dispatcher: usize) {
    let watch = {
        let mut watches = WATCHES.lock().unwrap();
        watches.iter().position(|w| w.1 == callback).map(|i| watches.remove(i))
    };
    let dispatcher = {
        let mut dispatchers = DISPATCHERS.lock().unwrap();
        dispatchers.iter().position(|d| *d == dispatcher).map(|i| dispatchers.remove(i))
    };
    // (Released outside the locks: the callback's own references go with it.)
    for p in watch.map(|(vts, callback)| [vts, callback]).into_iter().flatten().chain(dispatcher) {
        drop(IUnknown::from_raw(p as *mut c_void));
    }
}

/// Waits for the closed windows' threads to end (3 s at most each), then connects the others again.
fn reconnect_when_ended() {
    use windows::Win32::Foundation::{CloseHandle, HANDLE, WAIT_TIMEOUT};
    loop {
        std::thread::sleep(std::time::Duration::from_millis(20));
        let mut ending = ENDING.lock().unwrap();
        ending.retain(|(tid, thread, since)| {
            let thread = HANDLE(*thread as *mut c_void);
            let running = unsafe { WaitForSingleObject(thread, 0) } == WAIT_TIMEOUT;
            let ms = since.elapsed().as_millis();
            if running && ms < 3_000 {
                return true;
            }
            log(&format!("UI thread {tid} {} {ms} ms", if running { "STILL RUNNING after" } else { "ended after" }));
            let _ = unsafe { CloseHandle(thread) };
            false
        });
        if ending.is_empty() {
            DRAINING.store(false, Ordering::Release);
            break;
        }
    }
    for _ in 0..60 {
        let waiting = map(&mut THREADS.lock().unwrap()).iter().any(|(tid, (hwnd, vts, _))| *vts == 0 && is_message_window_of(*hwnd, *tid));
        if !waiting || DRAINING.load(Ordering::Acquire) {
            return;
        }
        unsafe { attach_endpoints() };
        std::thread::sleep(std::time::Duration::from_millis(50));
    }
    log("some windows couldn't be connected again");
}

/// Notices an Explorer window being destroyed, before Explorer tears down its XAML: elements let go
/// of later, from another thread, would never be freed, and the thread would stay. (The timer
/// catches a window that was destroyed before it could be subclassed.)
unsafe extern "system" fn explorer_window_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM, id: usize, _: usize) -> LRESULT {
    if msg == WM_DESTROY {
        guard("window destroyed", (), || {
            let _ = RemoveWindowSubclass(hwnd, Some(explorer_window_proc), id);
            let message_window = map(&mut THREADS.lock().unwrap()).get(&GetCurrentThreadId()).map(|(w, _, _)| *w);
            if let Some(w) = message_window {
                window_gone(HWND(w as *mut c_void));
            }
        });
    }
    DefSubclassProc(hwnd, msg, wparam, lparam)
}

/// True once this thread had an Explorer window and has none any more.
unsafe fn window_closed() -> bool {
    unsafe extern "system" fn each(hwnd: HWND, found: LPARAM) -> BOOL {
        let mut class = [0u16; 32];
        let n = GetClassNameW(hwnd, &mut class) as usize;
        if String::from_utf16_lossy(&class[..n]) == "CabinetWClass" {
            let _ = SetWindowSubclass(hwnd, Some(explorer_window_proc), 1, 0);   // (again is harmless)
            *(found.0 as *mut bool) = true;
            return BOOL(0);
        }
        BOOL(1)
    }
    let mut found = false;
    let _ = EnumThreadWindows(GetCurrentThreadId(), Some(each), LPARAM(&mut found as *mut bool as isize));
    let tid = GetCurrentThreadId();
    let mut had = HAD_WINDOW.lock().unwrap();
    if found && !had.contains(&tid) {
        had.push(tid);
    }
    !found && had.contains(&tid)
}

fn endpoint_in_use(name: &str) -> bool {
    let entry = map(&mut CONNECTED.lock().unwrap()).get(name).copied();
    match entry {
        Some((0, since)) => since.elapsed() < std::time::Duration::from_secs(10),
        Some((tid, _)) => is_watched(tid) || thread_alive(tid),
        None => false,
    }
}

type InitializeXamlDiagnosticsEx = unsafe extern "system" fn(PCWSTR, u32, PCWSTR, PCWSTR, GUID, PCWSTR) -> HRESULT;

/// Calls InitializeXamlDiagnosticsEx for every endpoint; already watched
/// threads are skipped by SetSite. Returns how many connected.
unsafe fn attach_endpoints() -> u32 {
    // One at a time: two windows opened together would both connect to an endpoint, and the second
    // connection invalidates the first. The caller polls, so it can skip a round.
    static ATTACHING: Mutex<()> = Mutex::new(());
    let Ok(_one) = ATTACHING.try_lock() else { return 0 };
    if DRAINING.load(Ordering::Acquire) {
        return 0;   // reconnect_when_ended takes over
    }
    let Ok(udk) = GetModuleHandleW(w!("Microsoft.Internal.FrameworkUdk.dll")) else { return 0 };
    let Some(proc_addr) = GetProcAddress(udk, windows::core::s!("InitializeXamlDiagnosticsEx")) else { return 0 };
    let ixde: InitializeXamlDiagnosticsEx = std::mem::transmute(proc_addr);
    let mut path = [0u16; 1024];
    let n = GetModuleFileNameW(this_module(), &mut path) as usize;
    let dll = HSTRING::from_wide(&path[..n]).unwrap_or_default();
    let base = INIT.get().cloned().unwrap_or_default();
    let empty = HSTRING::new();
    let pid = std::process::id();
    let mut ok = 0;
    for i in 1..=32 {
        if DRAINING.load(Ordering::Acquire) {
            break;   // a window closed meanwhile
        }
        let ep = format!("WinUIVisualDiagConnection{i}");
        if endpoint_in_use(&ep) {
            continue;
        }
        // What is left of an earlier connection would look like this one's.
        map(&mut CONNECTED.lock().unwrap()).remove(&ep);
        let name = HSTRING::from(ep.as_str());
        let init = HSTRING::from(format!("{base};ep={ep}"));
        if ixde(PCWSTR(name.as_ptr()), pid, PCWSTR(empty.as_ptr()), PCWSTR(dll.as_ptr()), CLSID_TAP, PCWSTR(init.as_ptr())).is_ok() {
            // Taken from now on: the connection is set up later, on the window's
            // thread, and connecting again before that (the next poll) would
            // invalidate everything it holds.
            let mut connected = CONNECTED.lock().unwrap();
            if !DRAINING.load(Ordering::Acquire) {   // (else SetSite skipped it, and it is made again later)
                map(&mut connected).entry(ep.clone()).or_insert((0, std::time::Instant::now()));
            }
            ok += 1;
        }
    }
    ok
}

unsafe extern "system" fn on_window_created(_: HWINEVENTHOOK, _: u32, hwnd: HWND, id_object: i32, _: i32, _: u32, _: u32) {
    if id_object != 0 {
        return;
    }
    let mut class = [0u16; 64];
    let n = GetClassNameW(hwnd, &mut class) as usize;
    if String::from_utf16_lossy(&class[..n]) != "Microsoft.UI.Content.DesktopChildSiteBridge" {
        return;
    }
    guard("ended threads", (), purge_ended_threads);
    // The endpoint appears some time after the XAML host window (up to a
    // second or more on a cold start): poll every 50 ms, for up to 3 s, until
    // this window's thread is being watched, so the window is attached as soon as it can be.
    let window = hwnd.0 as isize;
    std::thread::spawn(move || {
        guard("self attach", (), || unsafe {
            // (The first try waits 150 ms: attaching sooner ran into Explorer still building the header.)
            for i in 0..60 {
                std::thread::sleep(std::time::Duration::from_millis(if i == 0 { 150 } else { 50 }));
                let tid = GetWindowThreadProcessId(HWND(window as *mut c_void), None);
                if tid == 0 || is_watched(tid) {
                    return;   // closed again, or attached
                }
                attach_endpoints();
                std::thread::sleep(std::time::Duration::from_millis(20));
                if is_watched(tid) {
                    return;
                }
            }
        });
    });
}

fn start_self_attach() {
    std::thread::spawn(|| {
        guard("self attach thread", (), || unsafe {
            let hook = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_CREATE, None, Some(on_window_created), std::process::id(), 0, WINEVENT_OUTOFCONTEXT);
            if hook.is_invalid() {
                log("can't watch for new windows");
                return;
            }
            let mut msg = MSG::default();
            while GetMessageW(&mut msg, None, 0, 0).as_bool() {
                DispatchMessageW(&msg);
            }
        });
    });
}

fn start_state_thread() {
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        std::thread::spawn(|| {
            guard("state thread", (), || unsafe {
                let signature = || {
                    let rules_time = std::fs::metadata(rules::path()).and_then(|m| m.modified()).ok();
                    (read_enabled(), rules_time)
                };
                let mut last = signature();
                let dir = HSTRING::from(data_dir());
                let Ok(change) = FindFirstChangeNotificationW(&dir, false, FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_FILE_NAME)
                else {
                    log("can't watch the data folder; on/off won't apply until Explorer restarts");
                    return;
                };
                loop {
                    WaitForSingleObject(change, INFINITE);
                    std::thread::sleep(std::time::Duration::from_millis(150));
                    let _ = FindNextChangeNotification(change);
                    let now = signature();
                    if now == last {
                        continue;
                    }
                    // Edited rules: undo and redo, so removed or changed rules stop applying.
                    let rules_changed = now.1 != last.1;
                    last = now;
                    refresh_state();
                    broadcast(rules_changed);
                }
            });
        });
    });
}

/// Tells every UI thread to sync; `redo` also re-applies elements already done.
fn broadcast(redo: bool) {
    let windows: Vec<isize> = map(&mut THREADS.lock().unwrap()).values().map(|(hwnd, _, _)| *hwnd).collect();
    for hwnd in windows {
        unsafe {
            let _ = PostMessageW(HWND(hwnd as *mut c_void), WM_APP_STATE, WPARAM(redo as usize), LPARAM(0));
        }
    }
}

// ---------------------------------------------------------------------------
// Applying and undoing rules (UI thread only)
// ---------------------------------------------------------------------------

/// Element chain (element first, then ancestors) for selector matching.
fn ancestry(handle: InstanceHandle, depth: usize) -> Vec<(String, String)> {
    let mut guard = ELEMENTS.lock().unwrap();
    let map = map(&mut guard);
    let mut out = Vec::new();
    let mut h = handle;
    while out.len() < depth {
        let Some(info) = map.get(&h) else { break };
        out.push((info.ty.clone(), info.name.clone()));
        h = info.parent;
    }
    out
}

/// Rules (by index) that failed on an element because it wasn't fully built
/// yet, and how many times they've been retried.
static PENDING: Mutex<Option<HashMap<InstanceHandle, (Vec<usize>, u32)>>> = Mutex::new(None);
const RETRY_TIMER: usize = 3;
/// Some time after reconnecting: forgets elements that didn't come back.
const SWEEP_TIMER: usize = 4;
const MAX_RETRIES: u32 = 50; // 100 ms apart

/// Applies the matching rules to an element, or only rules `only` (a retry).
unsafe fn apply_element(vts: &IVisualTreeService2, diag: &IXamlDiagnostics, handle: InstanceHandle, only: Option<&[usize]>) {
    let rules = current_rules();
    if rules.is_empty() {
        return;
    }
    if only.is_none() && (map(&mut APPLIED.lock().unwrap()).contains_key(&handle) || map(&mut PENDING.lock().unwrap()).contains_key(&handle)) {
        return;
    }
    let depth = rules.iter().map(|r| r.selector.depth()).max().unwrap_or(1);
    let owned = ancestry(handle, depth);
    let Some((ty, name)) = owned.first().cloned() else { return };
    let chain: Vec<rules::Ident> = owned.iter().map(|(t, n)| (t.as_str(), n.as_str())).collect();
    let mut changes = Vec::new();
    let mut retry = Vec::new();
    for (index, rule) in rules.iter().enumerate() {
        if only.is_some_and(|o| !o.contains(&index)) || !rule.selector.matches(&chain) {
            continue;
        }
        if matches!(rule.action, rules::Action::DumpProperties) && only.is_none() {
            ops::dump(vts, handle, &format!("{ty}#{name}"));
        }
        if let rules::Action::Set { property, value_type, value } = &rule.action {
            match ops::set(vts, diag, handle, property, value_type, value) {
                Ok(change) => changes.push(change),
                // Freshly created elements may not have the property (or the
                // collection item) yet: try again shortly.
                Err(e) if e.ends_with("not found") || e.ends_with("is not an object") => retry.push(index),
                Err(e) => log(&format!("rules.txt:{}: {ty}#{name} {property}: {e}", rule.line)),
            }
        }
    }
    if !changes.is_empty() {
        map(&mut APPLIED.lock().unwrap()).entry(handle).or_default().extend(changes);
        // Have Explorer re-measure the header as soon as the layout is in
        // (30 ms after the last change, so a burst of elements re-measures once),
        // instead of showing the compact row inside the stock-height header.
        if let Some((hwnd, _, _)) = map(&mut THREADS.lock().unwrap()).get(&GetCurrentThreadId()) {
            SetTimer(HWND(*hwnd as *mut c_void), RELAYOUT_TIMER, 30, None);
        }
    }
    let mut guard = PENDING.lock().unwrap();
    let pending = map(&mut guard);
    if retry.is_empty() {
        pending.remove(&handle);
        return;
    }
    let tries = pending.get(&handle).map(|(_, t)| t + 1).unwrap_or(0);
    if tries >= MAX_RETRIES {
        pending.remove(&handle);
        for index in retry {
            log(&format!("rules.txt:{}: {ty}#{name}: gave up (property never appeared)", rules[index].line));
        }
        return;
    }
    pending.insert(handle, (retry, tries));
    drop(guard);   // purge_ended_threads takes THREADS first
    if let Some((hwnd, _, _)) = map(&mut THREADS.lock().unwrap()).get(&GetCurrentThreadId()) {
        SetTimer(HWND(*hwnd as *mut c_void), RETRY_TIMER, 100, None);
    }
}

/// Retries this thread's pending rules; stops the timer when none are left.
unsafe fn retry_pending(hwnd: HWND, vts: &IVisualTreeService2, diag: &IXamlDiagnostics) {
    let tid = GetCurrentThreadId();
    let due: Vec<(InstanceHandle, Vec<usize>)> = {
        let mut elements = ELEMENTS.lock().unwrap();
        let elements = map(&mut elements);
        map(&mut PENDING.lock().unwrap())
            .iter()
            .filter(|(h, _)| elements.get(h).is_some_and(|e| e.thread == tid))
            .map(|(h, (rules, _))| (*h, rules.clone()))
            .collect()
    };
    if due.is_empty() || !ACTIVE.load(Ordering::Acquire) {
        let _ = KillTimer(hwnd, RETRY_TIMER);
        return;
    }
    for (h, rules) in due {
        apply_element(vts, diag, h, Some(&rules));
    }
}

unsafe fn undo_element(vts: &IVisualTreeService2, diag: &IXamlDiagnostics, handle: InstanceHandle, changes: Vec<ops::Change>) {
    // Undo in reverse so a property set twice ends at its first original.
    for change in changes.into_iter().rev() {
        if let Err(e) = ops::undo(vts, diag, handle, change) {
            log(&e);
        }
    }
}

/// Brings this thread's elements in line with ACTIVE; `redo` first undoes
/// everything so edited rules take effect.
unsafe fn sync_thread(vts: &IVisualTreeService2, diag: &IXamlDiagnostics, redo: bool) {
    let tid = GetCurrentThreadId();
    let mine: Vec<InstanceHandle> = map(&mut ELEMENTS.lock().unwrap())
        .iter()
        .filter(|(_, info)| info.thread == tid)
        .map(|(h, _)| *h)
        .collect();
    let active = ACTIVE.load(Ordering::Acquire);
    if redo || !active {
        {
            let mut pending = PENDING.lock().unwrap();
            let pending = map(&mut pending);
            for h in &mine {
                pending.remove(h);
            }
        }
        for &h in &mine {
            let changes = map(&mut APPLIED.lock().unwrap()).remove(&h);
            if let Some(changes) = changes {
                undo_element(vts, diag, h, changes);
            }
        }
    }
    if active {
        for h in mine {
            apply_element(vts, diag, h, None);
        }
    }
}

/// Makes Explorer ask for the header size again (it does so when the window
/// is resized) by resizing this thread's Explorer windows by 1 px and back.
unsafe fn relayout() {
    unsafe extern "system" fn each(hwnd: HWND, _: LPARAM) -> BOOL {
        let mut class = [0u16; 32];
        let n = GetClassNameW(hwnd, &mut class) as usize;
        // Hidden windows too: Explorer keeps one ready, hidden, for the next
        // Win+E, and it should show up already compact.
        if String::from_utf16_lossy(&class[..n]) == "CabinetWClass" {
            let mut r = RECT::default();
            if GetWindowRect(hwnd, &mut r).is_ok() {
                let flags = SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
                if IsZoomed(hwnd).as_bool() {
                    let mut c = RECT::default();
                    let _ = GetClientRect(hwnd, &mut c);
                    let size = (c.right as u32 & 0xFFFF) | ((c.bottom as u32 & 0xFFFF) << 16);
                    SendMessageW(hwnd, WM_SIZE, WPARAM(SIZE_MAXIMIZED as usize), LPARAM(size as isize));
                } else {
                    let (w, h) = (r.right - r.left, r.bottom - r.top);
                    let _ = SetWindowPos(hwnd, HWND::default(), 0, 0, w, h + 1, flags);
                    let _ = SetWindowPos(hwnd, HWND::default(), 0, 0, w, h, flags);
                }
            }
            let _ = EnumChildWindows(hwnd, Some(subclass_scaffold), LPARAM(0));
        }
        BOOL(1)
    }
    let _ = EnumThreadWindows(GetCurrentThreadId(), Some(each), LPARAM(0));
}

// ---------------------------------------------------------------------------
// Title bar drag area
//
// Explorer's TITLE_BAR_SCAFFOLDING_WINDOW_CLASS window covers the strip where
// the tabs were (from the end of the tabs to the right edge) and turns clicks
// into window drags. With the command bar moved up there, it would swallow
// clicks on Sort, View, Preview and so on. The window belongs to the same UI
// thread, so we subclass it: over a control it answers HTTRANSPARENT and the
// click goes to the XAML underneath; empty parts of the header still drag.
// ---------------------------------------------------------------------------

const SCAFFOLD_SUBCLASS: usize = 0xEC01;

/// Subclasses the drag windows of all of this thread's Explorer windows
/// (already subclassed ones are skipped).
unsafe fn subclass_thread_scaffolds() {
    unsafe extern "system" fn each(hwnd: HWND, found: LPARAM) -> BOOL {
        let mut class = [0u16; 32];
        let n = GetClassNameW(hwnd, &mut class) as usize;
        if String::from_utf16_lossy(&class[..n]) == "CabinetWClass" {
            let _ = EnumChildWindows(hwnd, Some(subclass_scaffold), found);
        }
        BOOL(1)
    }
    let mut found = false;
    let _ = EnumThreadWindows(GetCurrentThreadId(), Some(each), LPARAM(&mut found as *mut bool as isize));
    if found && ACTIVE.load(Ordering::Acquire) {
        // A window opened since the last check: have Explorer re-measure its
        // header now that the layout is applied.
        relayout();
    }
}

/// Whether this UI thread's header has the layout applied (by this TAP).
pub(crate) fn thread_has_layout() -> bool {
    if !ACTIVE.load(Ordering::Acquire) {
        return false;
    }
    thread_local!(static LAST: std::cell::Cell<bool> = const { std::cell::Cell::new(false) });
    let tid = unsafe { GetCurrentThreadId() };
    // Explorer calls in here from anywhere, so never wait for good; another window's thread
    // holds these for microseconds. Still busy: the answer from last time.
    for _ in 0..200 {
        if let (Ok(mut applied), Ok(mut elements)) = (APPLIED.try_lock(), ELEMENTS.try_lock()) {
            let elements = map(&mut elements);
            let has = map(&mut applied).keys().any(|h| elements.get(h).is_some_and(|e| e.thread == tid));
            LAST.set(has);
            return has;
        }
        std::thread::yield_now();
    }
    LAST.get()
}

/// `lparam` points to a bool set when a drag window is newly subclassed.
unsafe extern "system" fn subclass_scaffold(hwnd: HWND, lparam: LPARAM) -> BOOL {
    let mut class = [0u16; 64];
    let n = GetClassNameW(hwnd, &mut class) as usize;
    if String::from_utf16_lossy(&class[..n]) == "TITLE_BAR_SCAFFOLDING_WINDOW_CLASS" {
        guard("drag window region", (), || {
            fit_drag_window(hwnd);
            update_region(hwnd);
        });
        guard("caption buttons", (), || sync_caption_buttons(GetAncestor(hwnd, GA_ROOT)));
        let mut existing = 0usize;
        if !GetWindowSubclass(hwnd, Some(scaffold_proc), SCAFFOLD_SUBCLASS, Some(&mut existing)).as_bool() {
            let ok = SetWindowSubclass(hwnd, Some(scaffold_proc), SCAFFOLD_SUBCLASS, 0).as_bool();
            log(&format!("title bar drag window subclassed: {ok}"));
            if ok && lparam.0 != 0 {
                *(lparam.0 as *mut bool) = true;
            }
        }
    }
    BOOL(1)
}

/// Tall caption buttons with the layout (`@caption-buttons stock` keeps Windows' own).
static TALL_CAPTION: AtomicBool = AtomicBool::new(true);
/// Per window: caption buttons tall, and with which theme's colours (so the timer only redoes changes).
static CAPTION: Mutex<Option<HashMap<isize, (bool, bool)>>> = Mutex::new(None);
/// Per window: failed tries in a row (its title bar may not be ready yet; not tried forever).
static CAPTION_FAILS: Mutex<Option<HashMap<isize, u32>>> = Mutex::new(None);
const CAPTION_TRIES: u32 = 10;

/// Caption buttons as tall as the header (48 DIP, the only taller size Windows offers) while
/// the layout is on, else stock. Re-done when the light/dark app theme changes.
unsafe fn sync_caption_buttons(root: HWND) {
    let tall = ACTIVE.load(Ordering::Acquire) && TALL_CAPTION.load(Ordering::Acquire);
    let light = tall && caption::light_theme();
    let key = root.0 as isize;
    // A window never touched that should stay stock is left alone.
    let had = map(&mut CAPTION.lock().unwrap()).get(&key).copied();
    if had.unwrap_or((false, false)) == (tall, light) {
        return;
    }
    // Noted before the call and without holding the lock: the change makes Explorer lay the window
    // out again, which can come back here.
    map(&mut CAPTION.lock().unwrap()).insert(key, (tall, light));
    if caption::set_height_option(root, if tall { caption::TALL } else { caption::STANDARD }) {
        map(&mut CAPTION_FAILS.lock().unwrap()).remove(&key);
        return;
    }
    let fails = {
        let mut all = CAPTION_FAILS.lock().unwrap();
        let n = map(&mut all).entry(key).or_insert(0);
        *n += 1;
        *n
    };
    if fails < CAPTION_TRIES {
        // Again at the next check (once a second).
        let mut cache = CAPTION.lock().unwrap();
        match had {
            Some(h) => map(&mut cache).insert(key, h),
            None => map(&mut cache).remove(&key),
        };
    }
}

/// Whether an element sits in the navigation buttons or the command bar, and
/// not under a part the layout hides (those keep their old sizes).
fn in_compact_row(elements: &HashMap<InstanceHandle, ElementInfo>, handle: InstanceHandle) -> bool {
    let mut h = handle;
    let mut row = false;
    for _ in 0..64 {
        let Some(e) = elements.get(&h) else { break };
        let short = e.ty.rsplit('.').next().unwrap_or(&e.ty);
        match (short, e.name.as_str()) {
            (_, "FileExplorerAddressBarGrid" | "FileExplorerSearchBox") | ("FileExplorerTabControl", _) => return false,
            ("NavigationBarControl" | "CommandBarControl_Wave1", _) => row = true,
            _ => {}
        }
        h = e.parent;
    }
    row
}

fn is_control(ty: &str) -> bool {
    let short = ty.rsplit('.').next().unwrap_or(ty);
    short.ends_with("Button") || short.ends_with("TextBox") || short.ends_with("ComboBox") || short == "AutoSuggestBox" || short == "BreadcrumbBarItem"
}

// WinRT calls by vtable slot (from Microsoft.UI.Xaml.winmd; IInspectable takes slots 0-5).
const IID_IUIELEMENT: GUID = GUID::from_u128(0xc3c01020_320c_5cf6_9d24_d396bbfa4d8b);
const SLOT_ACTUAL_SIZE: usize = 108; // IUIElement::get_ActualSize(out Vector2)
const SLOT_TRANSFORM_TO_VISUAL: usize = 217; // IUIElement::TransformToVisual(UIElement, out GeneralTransform)
const SLOT_TRANSFORM_POINT: usize = 7; // IGeneralTransform::TransformPoint(Point, out Point)

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct PointF {
    x: f32,
    y: f32,
}

unsafe fn slot(object: *mut c_void, index: usize) -> usize {
    *(*(object as *const *const usize)).add(index)
}

/// Rectangle of a XAML element in its root's coordinates (DIPs), or None
/// when it has no size (collapsed, or not laid out).
unsafe fn element_rect(diag: &IXamlDiagnostics, handle: InstanceHandle) -> Option<(f32, f32, f32, f32)> {
    let mut inspectable = std::ptr::null_mut();
    if diag.GetIInspectableFromHandle(handle, &mut inspectable).is_err() || inspectable.is_null() {
        return None;
    }
    let inspectable = IUnknown::from_raw(inspectable);
    let mut element = std::ptr::null_mut();
    if inspectable.query(&IID_IUIELEMENT, &mut element).is_err() || element.is_null() {
        return None;
    }
    let element = IUnknown::from_raw(element);
    let raw = element.as_raw();

    let get_size: unsafe extern "system" fn(*mut c_void, *mut PointF) -> HRESULT = std::mem::transmute(slot(raw, SLOT_ACTUAL_SIZE));
    let mut size = PointF::default();
    if get_size(raw, &mut size).is_err() || size.x <= 0.0 || size.y <= 0.0 {
        return None;
    }
    let to_visual: unsafe extern "system" fn(*mut c_void, *mut c_void, *mut *mut c_void) -> HRESULT =
        std::mem::transmute(slot(raw, SLOT_TRANSFORM_TO_VISUAL));
    let mut transform = std::ptr::null_mut();
    if to_visual(raw, std::ptr::null_mut(), &mut transform).is_err() || transform.is_null() {
        return None;
    }
    let transform = IUnknown::from_raw(transform);
    let point: unsafe extern "system" fn(*mut c_void, PointF, *mut PointF) -> HRESULT =
        std::mem::transmute(slot(transform.as_raw(), SLOT_TRANSFORM_POINT));
    let mut origin = PointF::default();
    if point(transform.as_raw(), PointF::default(), &mut origin).is_err() {
        return None;
    }
    Some((origin.x, origin.y, origin.x + size.x, origin.y + size.y))
}

/// Per UI thread: when the control rectangles were measured, and the rects.
static CONTROL_RECTS: Mutex<Option<HashMap<u32, (std::time::Instant, Vec<(f32, f32, f32, f32)>)>>> = Mutex::new(None);

/// Rectangles of this thread's visible controls, re-measured at most every 300 ms
/// (WM_NCHITTEST comes with every mouse move).
unsafe fn control_rects(diag: &IXamlDiagnostics) -> Vec<(f32, f32, f32, f32)> {
    let tid = GetCurrentThreadId();
    if let Some((when, rects)) = map(&mut CONTROL_RECTS.lock().unwrap()).get(&tid) {
        if when.elapsed() < std::time::Duration::from_millis(300) {
            return rects.clone();
        }
    }
    let controls: Vec<InstanceHandle> = {
        let mut guard = ELEMENTS.lock().unwrap();
        let elements = map(&mut guard);
        elements
            .iter()
            .filter(|(h, e)| e.thread == tid && is_control(&e.ty) && in_compact_row(elements, **h))
            .map(|(h, _)| *h)
            .collect()
    };
    let rects: Vec<_> = controls.into_iter().filter_map(|h| element_rect(diag, h).map(|r| (h, r))).collect();
    if std::path::Path::new(&format!("{}/debug-rects", data_dir())).exists() {
        let mut g = ELEMENTS.lock().unwrap();
        let m = map(&mut g);
        for (h, r) in &rects {
            if let Some(e) = m.get(h) {
                log(&format!("rect {}#{} {:?}", e.ty.rsplit('.').next().unwrap_or(""), e.name, r));
            }
        }
    }
    let rects: Vec<_> = rects.into_iter().map(|(_, r)| r).collect();
    let previous = map(&mut CONTROL_RECTS.lock().unwrap()).insert(tid, (std::time::Instant::now(), rects.clone()));
    if previous.map(|(_, r)| r.len()) != Some(rects.len()) {
        log(&format!("{} clickable controls in the header", rects.len()));
    }
    rects
}

/// Whether a XAML control lies under the screen point (x, y) in the header
/// of the Explorer window that owns `scaffold`.
unsafe fn control_at(scaffold: HWND, x: i32, y: i32) -> bool {
    let tid = GetCurrentThreadId();
    let Some(diag) = map(&mut THREADS.lock().unwrap()).get(&tid).map(|(_, _, d)| *d).filter(|d| *d != 0) else { return false };
    let diag = std::mem::ManuallyDrop::new(IXamlDiagnostics::from_raw(diag as *mut c_void));
    let root = GetAncestor(scaffold, GA_ROOT);
    let Ok(bridge) = FindWindowExW(root, HWND::default(), w!("Microsoft.UI.Content.DesktopChildSiteBridge"), PCWSTR::null()) else {
        return false;
    };
    let mut pt = POINT { x, y };
    let _ = ScreenToClient(bridge, &mut pt);
    let scale = GetDpiForWindow(bridge).max(96) as f32 / 96.0;
    let (px, py) = (pt.x as f32 / scale, pt.y as f32 / scale);
    control_rects(&diag).iter().any(|&(l, t, r, b)| px >= l && px < r && py >= t && py < b)
}

/// Last region given to each drag window (button rectangles in its own
/// pixels), so it is only set again when the buttons move.
static REGIONS: Mutex<Option<HashMap<isize, Vec<RECT>>>> = Mutex::new(None);

/// Cuts the header's buttons out of the drag window, so the pointer over a
/// button is over the XAML island itself and never over the drag window.
/// (Answering HTTRANSPARENT alone isn't enough: the drag window still gets
/// the mouse in Explorer's main process.) Inactive: the full window again.
unsafe fn update_region(scaffold: HWND) {
    // Between two connections the buttons aren't known: keep the holes, or the drag window takes their clicks.
    let disconnected = map(&mut THREADS.lock().unwrap()).get(&GetCurrentThreadId()).is_some_and(|(_, _, diag)| *diag == 0);
    if disconnected && ACTIVE.load(Ordering::Acquire) {
        return;
    }
    let key = scaffold.0 as isize;
    let mut holes: Vec<RECT> = if ACTIVE.load(Ordering::Acquire) { button_rects_in(scaffold) } else { Vec::new() };
    // The window's size is part of the region: remember it with the holes.
    let mut size = RECT::default();
    let _ = GetWindowRect(scaffold, &mut size);
    // The tall caption buttons (caption.rs) are a window of their own under this one: without a
    // hole here this window takes their clicks and hover and answers "drag".
    if ACTIVE.load(Ordering::Acquire) {
        if let Ok(captions) = FindWindowExW(GetAncestor(scaffold, GA_ROOT), HWND::default(), w!("ReunionWindowingCaptionControls"), PCWSTR::null()) {
            let mut c = RECT::default();
            if IsWindowVisible(captions).as_bool() && GetWindowRect(captions, &mut c).is_ok() && c.right > c.left {
                holes.push(RECT { left: c.left - size.left, top: c.top - size.top, right: c.right - size.left, bottom: c.bottom - size.top });
                holes.sort_by_key(|r| (r.left, r.top, r.right, r.bottom));
            }
        }
    }
    if !holes.is_empty() {
        holes.push(RECT { left: -1, top: -1, right: size.right - size.left, bottom: size.bottom - size.top });
    }
    {
        let mut regions = REGIONS.lock().unwrap();
        let regions = map(&mut regions);
        let same = match regions.get(&key) {
            Some(old) => old.len() == holes.len() && old.iter().zip(&holes).all(|(a, b)| a.left == b.left && a.top == b.top && a.right == b.right && a.bottom == b.bottom),
            None => holes.is_empty(),
        };
        if same {
            return;
        }
        regions.insert(key, holes.clone());
    }
    use windows::Win32::Graphics::Gdi::{CombineRgn, CreateRectRgn, DeleteObject, SetWindowRgn, HRGN, RGN_DIFF};
    if holes.is_empty() {
        SetWindowRgn(scaffold, HRGN::default(), true);
        return;
    }
    let region = CreateRectRgn(0, 0, size.right - size.left, size.bottom - size.top);
    for r in &holes[..holes.len() - 1] {   // the last one is the window's size
        let hole = CreateRectRgn(r.left, r.top, r.right, r.bottom);
        CombineRgn(region, region, hole, RGN_DIFF);
        let _ = DeleteObject(hole);
    }
    // The system owns the region from here on.
    if SetWindowRgn(scaffold, region, true) == 0 {
        let _ = DeleteObject(region);
    }
}

/// Bottom of the XAML header, in the drag window's parent's client pixels.
unsafe fn header_bottom(scaffold: HWND) -> Option<i32> {
    let parent = GetParent(scaffold).ok()?;
    let bridge = FindWindowExW(GetAncestor(scaffold, GA_ROOT), HWND::default(), w!("Microsoft.UI.Content.DesktopChildSiteBridge"), PCWSTR::null()).ok()?;
    let mut r = RECT::default();
    GetWindowRect(bridge, &mut r).ok()?;
    let mut pt = POINT { x: r.left, y: r.bottom };
    let _ = ScreenToClient(parent, &mut pt);
    Some(pt.y)
}

/// Re-sizes the drag window when it doesn't reach the header's bottom (or,
/// when inactive, has been stretched): WM_WINDOWPOSCHANGING does the rest.
unsafe fn fit_drag_window(scaffold: HWND) {
    let Ok(parent) = GetParent(scaffold) else { return };
    let mut r = RECT::default();
    if GetWindowRect(scaffold, &mut r).is_err() {
        return;
    }
    let mut top = POINT { x: r.left, y: r.top };
    let _ = ScreenToClient(parent, &mut top);
    let Some(bottom) = header_bottom(scaffold) else { return };
    let active = ACTIVE.load(Ordering::Acquire);
    let height = r.bottom - r.top;
    let target = bottom - top.y;
    if active && height < target {
        let _ = SetWindowPos(scaffold, HWND::default(), 0, 0, r.right - r.left, target, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }
}

/// The header's button rectangles in the drag window's own pixels.
unsafe fn button_rects_in(scaffold: HWND) -> Vec<RECT> {
    let tid = GetCurrentThreadId();
    let Some(diag) = map(&mut THREADS.lock().unwrap()).get(&tid).map(|(_, _, d)| *d).filter(|d| *d != 0) else { return Vec::new() };
    let diag = std::mem::ManuallyDrop::new(IXamlDiagnostics::from_raw(diag as *mut c_void));
    let root = GetAncestor(scaffold, GA_ROOT);
    let Ok(bridge) = FindWindowExW(root, HWND::default(), w!("Microsoft.UI.Content.DesktopChildSiteBridge"), PCWSTR::null()) else {
        return Vec::new();
    };
    let (mut b, mut sc) = (RECT::default(), RECT::default());
    let _ = GetWindowRect(bridge, &mut b);
    let _ = GetWindowRect(scaffold, &mut sc);
    let scale = GetDpiForWindow(bridge).max(96) as f32 / 96.0;
    let mut out: Vec<RECT> = control_rects(&diag)
        .iter()
        .map(|&(l, t, r, btm)| RECT {
            left: b.left - sc.left + (l * scale).floor() as i32,
            top: b.top - sc.top + (t * scale).floor() as i32,
            right: b.left - sc.left + (r * scale).ceil() as i32,
            bottom: b.top - sc.top + (btm * scale).ceil() as i32,
        })
        .filter(|r| r.right > 0 && r.bottom > 0 && r.left < sc.right - sc.left && r.top < sc.bottom - sc.top)
        .collect();
    out.sort_by_key(|r| (r.left, r.top, r.right, r.bottom));
    out
}

unsafe extern "system" fn scaffold_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM, id: usize, _: usize) -> LRESULT {
    if (msg == WM_NCLBUTTONDOWN || msg == WM_LBUTTONDOWN) && ACTIVE.load(Ordering::Acquire) {
        // The drag window took a click: fine over a gap, a bug over a button.
        let (x, y) = ((lparam.0 & 0xFFFF) as i16 as i32, ((lparam.0 >> 16) & 0xFFFF) as i16 as i32);
        let hit = if msg == WM_NCLBUTTONDOWN { wparam.0 as i32 } else { -100 };
        let over = guard("click diag", false, || control_at(hwnd, x, y));
        log(&format!("drag window got click at {x},{y} hit={hit} over_control={over}"));
    }
    if msg == WM_WINDOWPOSCHANGING && ACTIVE.load(Ordering::Acquire) {
        // Explorer sizes the drag window for its stock title bar (35 px); stretch
        // it to the bottom of the one-row header so the strip under the
        // caption buttons drags too. (Buttons are cut out by the region.)
        let wp = &mut *(lparam.0 as *mut WINDOWPOS);
        if !wp.flags.contains(SWP_NOSIZE) {
            if let Some(height) = guard("drag window height", None, || header_bottom(hwnd).map(|b| b - wp.y)) {
                if height > wp.cy {
                    wp.cy = height;
                }
            }
        }
    }
    if msg == WM_NCHITTEST || msg == WM_WINDOWPOSCHANGED {
        guard("drag window region", (), || update_region(hwnd));
    }
    if msg == WM_NCHITTEST && ACTIVE.load(Ordering::Acquire) {
        // Only the drag area is changed; caption buttons and borders keep Explorer's answer.
        let answer = DefSubclassProc(hwnd, msg, wparam, lparam);
        let x = (lparam.0 & 0xFFFF) as i16 as i32;
        let y = ((lparam.0 >> 16) & 0xFFFF) as i16 as i32;
        if answer.0 == HTCAPTION as isize && guard("scaffold hit test", false, || control_at(hwnd, x, y)) {
            return LRESULT(HTTRANSPARENT as isize);
        }
        // Explorer's drag window expects its stock 35 px height; in the part we
        // stretched it over, it answers "top edge" (resize). Below the real
        // top resize border that is the title bar: drag.
        let top_edge = [HTTOP, HTTOPLEFT, HTTOPRIGHT].iter().any(|&h| answer.0 == h as isize);
        if top_edge {
            let root = GetAncestor(hwnd, GA_ROOT);
            let mut frame = RECT::default();
            let _ = GetWindowRect(root, &mut frame);
            let dpi = GetDpiForWindow(root).max(96);
            let border = GetSystemMetricsForDpi(SM_CYSIZEFRAME, dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
            if y - frame.top > border {
                return LRESULT(HTCAPTION as isize);
            }
        }
        return answer;
    }
    if msg == WM_NCDESTROY {
        guard("drag window gone", (), || {
            let root = GetAncestor(hwnd, GA_ROOT).0 as isize;
            map(&mut REGIONS.lock().unwrap()).remove(&(hwnd.0 as isize));
            map(&mut CAPTION.lock().unwrap()).remove(&root);
            map(&mut CAPTION_FAILS.lock().unwrap()).remove(&root);
        });
        let _ = RemoveWindowSubclass(hwnd, Some(scaffold_proc), id);
    }
    DefSubclassProc(hwnd, msg, wparam, lparam)
}

unsafe extern "system" fn wndproc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if msg == WM_TIMER && wparam.0 == RETRY_TIMER {
        guard("retry timer", (), || {
            let entry = map(&mut THREADS.lock().unwrap()).get(&GetCurrentThreadId()).map(|(_, v, d)| (*v, *d)).filter(|(v, _)| *v != 0);
            match entry {
                Some((v, d)) => {
                    let vts = std::mem::ManuallyDrop::new(IVisualTreeService2::from_raw(v as *mut c_void));
                    let diag = std::mem::ManuallyDrop::new(IXamlDiagnostics::from_raw(d as *mut c_void));
                    retry_pending(hwnd, &vts, &diag);
                }
                None => {
                    let _ = KillTimer(hwnd, RETRY_TIMER);
                }
            }
        });
        return LRESULT(0);
    }
    if msg == WM_TIMER && wparam.0 == SCAFFOLD_TIMER {
        guard("scaffold timer", (), || {
            if window_closed() {
                window_gone(hwnd);
            } else {
                subclass_thread_scaffolds();
            }
        });
        return LRESULT(0);
    }
    if msg == WM_APP_DETACH {
        guard("detach", (), || detach_thread());
        return LRESULT(0);
    }
    if msg == WM_TIMER && wparam.0 == SWEEP_TIMER {
        guard("sweep", (), || {
            let _ = KillTimer(hwnd, SWEEP_TIMER);
            if is_watched(GetCurrentThreadId()) {
                let (gone, kept) = forget_elements(true);
                log(&format!("UI thread {} connected again: {kept} elements, {gone} gone", GetCurrentThreadId()));
            }
        });
        return LRESULT(0);
    }
    if msg == WM_APP_STATE || (msg == WM_TIMER && wparam.0 == RELAYOUT_TIMER) {
        guard("wndproc", (), || {
            if msg == WM_TIMER {
                let _ = KillTimer(hwnd, RELAYOUT_TIMER);
            }
            let tid = GetCurrentThreadId();
            let entry = map(&mut THREADS.lock().unwrap()).get(&tid).map(|(_, v, d)| (*v, *d)).filter(|(v, _)| *v != 0);
            // Rules edited while this window is disconnected: apply them once it is connected again.
            thread_local!(static REDO: std::cell::Cell<bool> = const { std::cell::Cell::new(false) });
            let redo = REDO.take() || (msg == WM_APP_STATE && wparam.0 == 1);
            if entry.is_none() {
                REDO.set(redo);
            }
            if let Some((v, d)) = entry {
                let vts = std::mem::ManuallyDrop::new(IVisualTreeService2::from_raw(v as *mut c_void));
                let diag = std::mem::ManuallyDrop::new(IXamlDiagnostics::from_raw(d as *mut c_void));
                sync_thread(&vts, &diag, redo);
                relayout();
            }
        });
        return LRESULT(0);
    }
    DefWindowProcW(hwnd, msg, wparam, lparam)
}

fn this_module() -> HMODULE {
    let mut module = HMODULE::default();
    unsafe {
        let _ = GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            PCWSTR(wndproc as *const u16),
            &mut module,
        );
    }
    module
}

/// A window that began to close after ensure_thread looked may not have seen this thread, to tell it to let go.
unsafe fn let_go_if_draining() {
    if DRAINING.load(Ordering::Acquire) {
        release_thread_refs();
    }
}

/// Registers the current UI thread on first sight: a message-only window to
/// receive on/off messages, and a timer to relayout once the tree is in.
unsafe fn ensure_thread(vts: &IVisualTreeService2, diag: &IXamlDiagnostics) {
    let tid = GetCurrentThreadId();
    if is_watched(tid) || DRAINING.load(Ordering::Acquire) {
        return;
    }
    let mut known = false;
    if let Some(entry) = map(&mut THREADS.lock().unwrap()).get_mut(&tid).filter(|e| is_message_window_of(e.0, tid)) {
        // Connected again: catch up with what changed meanwhile, once the elements are in.
        (entry.1, entry.2) = (vts.clone().into_raw() as usize, diag.clone().into_raw() as usize);
        let hwnd = HWND(entry.0 as *mut c_void);
        SetTimer(hwnd, RELAYOUT_TIMER, 600, None);
        SetTimer(hwnd, SWEEP_TIMER, 3000, None);
        known = true;
    }
    if known {
        let_go_if_draining();
        return;
    }
    purge_ended_threads();   // an earlier thread may have had this id
    static REGISTER: Once = Once::new();
    let instance = this_module();
    REGISTER.call_once(|| {
        let class = WNDCLASSW {
            lpfnWndProc: Some(wndproc),
            hInstance: instance.into(),
            lpszClassName: w!("aestoys.ExplorerCompact"),
            ..Default::default()
        };
        RegisterClassW(&class);
    });
    let Ok(hwnd) = CreateWindowExW(
        WINDOW_EX_STYLE(0),
        w!("aestoys.ExplorerCompact"),
        PCWSTR::null(),
        WINDOW_STYLE(0),
        0,
        0,
        0,
        0,
        HWND_MESSAGE,
        None,
        instance,
        None,
    ) else {
        log("CreateWindowEx failed");
        return;
    };
    map(&mut THREADS.lock().unwrap()).insert(tid, (hwnd.0 as isize, vts.clone().into_raw() as usize, diag.clone().into_raw() as usize));
    SetTimer(hwnd, RELAYOUT_TIMER, 600, None);
    SetTimer(hwnd, SCAFFOLD_TIMER, 1000, None);
    let_go_if_draining();
    window_closed();   // subclasses the window
    log(&format!("watching UI thread {tid}"));
}

// ---------------------------------------------------------------------------
// Watcher: visual tree changes for one UI thread
// ---------------------------------------------------------------------------

#[implement(IVisualTreeServiceCallback2)]
struct Watcher {
    vts: IVisualTreeService2,
    diag: IXamlDiagnostics,
    dump: bool,
    /// Endpoint this connection came through ("" when the injector didn't say).
    ep: String,
}

impl IVisualTreeServiceCallback_Impl for Watcher_Impl {
    unsafe fn OnVisualTreeChange(&self, relation: ParentChildRelation, element: VisualElement, mutation_type: i32) -> HRESULT {
        guard("OnVisualTreeChange", S_OK, || {
            let ty = bstr_to_string(element.Type);
            let name = bstr_to_string(element.Name);
            if self.dump {
                let op = if mutation_type == MUTATION_ADD { "ADD" } else { "DEL" };
                log(&format!("{op} h={} p={} type={ty} name={name}", element.Handle, relation.Parent));
            }
            if mutation_type == MUTATION_ADD {
                ensure_thread(&self.vts, &self.diag);
                if !self.ep.is_empty() {
                    let tid = GetCurrentThreadId();
                    let mut connected = CONNECTED.lock().unwrap();
                    let entry = map(&mut connected).entry(self.ep.clone()).or_insert((0, std::time::Instant::now()));
                    if entry.0 != tid {
                        *entry = (tid, std::time::Instant::now());
                    }
                }
                let thread = GetCurrentThreadId();
                map(&mut ELEMENTS.lock().unwrap()).insert(element.Handle, ElementInfo { ty, name, parent: relation.Parent, thread, stale: false });
                if ACTIVE.load(Ordering::Acquire) {
                    apply_element(&self.vts, &self.diag, element.Handle, None);
                }
            } else {
                map(&mut ELEMENTS.lock().unwrap()).remove(&element.Handle);
                map(&mut PENDING.lock().unwrap()).remove(&element.Handle);
                let gone = map(&mut APPLIED.lock().unwrap()).remove(&element.Handle);
                if let Some(changes) = gone {
                    ops::forget(changes);
                }
            }
            S_OK
        })
    }
}

impl IVisualTreeServiceCallback2_Impl for Watcher_Impl {
    unsafe fn OnElementStateChanged(&self, _element: InstanceHandle, _state: i32, _context: PCWSTR) -> HRESULT {
        S_OK
    }
}

// ---------------------------------------------------------------------------
// Tap: IObjectWithSite, receives the IXamlDiagnostics site
// ---------------------------------------------------------------------------

#[implement(IObjectWithSite)]
struct Tap {
    site: Mutex<Option<IUnknown>>,
}

struct SendPtr(*mut c_void);
unsafe impl Send for SendPtr {}

fn param<'a>(data: &'a str, key: &str) -> Option<&'a str> {
    data.split(';').find_map(|kv| kv.strip_prefix(key)?.strip_prefix('='))
}

fn start_watching(site: &IUnknown) -> Result<()> {
    if DRAINING.load(Ordering::Acquire) {
        return Ok(());   // asked for before a window closed; made again afterwards
    }
    let diag: IXamlDiagnostics = site.cast()?;
    let vts: IVisualTreeService2 = site.cast()?;

    let mut data: *mut u16 = std::ptr::null_mut();
    let init = unsafe {
        if diag.GetInitializationData(&mut data).is_ok() && !data.is_null() {
            let s = bstr_to_string(data);
            drop(windows::core::BSTR::from_raw(data));
            s
        } else {
            String::new()
        }
    };
    if let Some(dir) = param(&init, "data") {
        let _ = DATA_DIR.set(dir.to_string());
    }

    // One watcher per UI thread: the dispatcher identifies the thread.
    let mut seen_dispatcher = 0usize;
    unsafe {
        let mut dispatcher = std::ptr::null_mut();
        if diag.GetDispatcher(&mut dispatcher).is_ok() && !dispatcher.is_null() {
            let unknown: IUnknown = IUnknown::from_raw(dispatcher).cast()?;
            let raw = unknown.as_raw() as usize;
            if let Some(ep) = param(&init, "ep") {
                map(&mut CONNECTED.lock().unwrap()).entry(ep.to_string()).or_insert((0, std::time::Instant::now()));
            }
            seen_dispatcher = raw;
            let mut seen = DISPATCHERS.lock().unwrap();
            if seen.contains(&raw) {
                return Ok(());
            }
            seen.push(unknown.into_raw() as usize);
        }
    }

    let base: String = init.split(';').filter(|p| !p.starts_with("ep=")).collect::<Vec<_>>().join(";");
    let _ = INIT.set(base);
    let had_hook = height::is_installed();
    height::install(&init);
    static FIRST: Once = Once::new();
    let mut first = false;
    FIRST.call_once(|| {
        first = true;
        refresh_state();
        start_state_thread();
        start_self_attach();
    });
    if !first && !had_hook && height::is_installed() {
        // The hook arrived with a later injection: switch on where it was blocked.
        refresh_state();
        broadcast(false);
    }

    let watcher: IVisualTreeServiceCallback2 = Watcher { vts: vts.clone(), diag: diag.clone(), dump: init.split(';').any(|p| p == "dump"), ep: param(&init, "ep").unwrap_or("").to_string() }.into();
    let cb: IVisualTreeServiceCallback = watcher.cast()?;
    let (own_vts, own_cb) = (vts.clone(), cb.clone());
    let cb_raw = SendPtr(cb.into_raw());
    let vts_raw = SendPtr(vts.into_raw());
    let ep = param(&init, "ep").unwrap_or("").to_string();
    {
        let mut watches = WATCHES.lock().unwrap();
        watches.push((vts_raw.0 as usize, cb_raw.0 as usize));
        if DRAINING.load(Ordering::Acquire) {
            // A window began to close meanwhile, and release_connections may have been and gone.
            drop(watches);
            unsafe { release_connection(cb_raw.0 as usize, seen_dispatcher) };
            return Ok(());
        }
    }

    // Advising on the SetSite thread can hang in Advising::RunOnUIThread, so
    // do it from a worker thread (as the Windhawk File Explorer Styler does).
    // The thread's own references: a window may close (window_gone) while it waits, and XAML itself only
    // takes hold of the callback once each UI thread gets round to it.
    let vts_raw = SendPtr(own_vts.into_raw());
    let own_cb = SendPtr(own_cb.into_raw());
    std::thread::spawn(move || {
        let (vts_raw, cb_raw, own_cb) = (vts_raw, cb_raw, own_cb);
        guard("advise thread", (), || unsafe {
            let vts = IVisualTreeService2::from_raw(vts_raw.0);
            let _own_cb = IUnknown::from_raw(own_cb.0);
            let hr = vts.AdviseVisualTreeChange(cb_raw.0);
            if hr.is_ok() && !WATCHES.lock().unwrap().iter().any(|w| w.1 == cb_raw.0 as usize) {
                // Let go of while it was being made (release_connections couldn't unadvise it yet).
                let _ = vts.UnadviseVisualTreeChange(cb_raw.0);
            }
            if hr.is_err() {
                log(&format!("AdviseVisualTreeChange {:#010x}", hr.0 as u32));
                // Nothing arrived through this connection: let the next poll make a new one.
                let nothing = {
                    let mut connected = CONNECTED.lock().unwrap();
                    let nothing = map(&mut connected).get(&ep).is_some_and(|(tid, _)| *tid == 0);
                    if nothing {
                        map(&mut connected).remove(&ep);
                    }
                    nothing
                };
                if nothing {
                    release_connection(cb_raw.0 as usize, seen_dispatcher);
                }
            }
            drop(vts);
        });
    });
    Ok(())
}

impl IObjectWithSite_Impl for Tap_Impl {
    fn SetSite(&self, punksite: Option<&IUnknown>) -> Result<()> {
        guard("SetSite", Err(E_UNEXPECTED.into()), || {
            *self.site.lock().unwrap() = punksite.cloned();
            match punksite {
                Some(site) => start_watching(site).inspect_err(|e| log(&format!("start_watching failed: {e}"))),
                None => Ok(()),
            }
        })
    }

    fn GetSite(&self, riid: *const GUID, ppvsite: *mut *mut c_void) -> Result<()> {
        match &*self.site.lock().unwrap() {
            Some(s) => unsafe { s.query(riid, ppvsite).ok() },
            None => Err(E_FAIL.into()),
        }
    }
}

// ---------------------------------------------------------------------------
// Class factory and DLL exports
// ---------------------------------------------------------------------------

#[implement(IClassFactory)]
struct Factory;

impl IClassFactory_Impl for Factory_Impl {
    fn CreateInstance(&self, _outer: Option<&IUnknown>, riid: *const GUID, ppv: *mut *mut c_void) -> Result<()> {
        guard("CreateInstance", Err(E_UNEXPECTED.into()), || {
            let tap: IObjectWithSite = Tap { site: Mutex::new(None) }.into();
            unsafe { tap.query(riid, ppv).ok() }
        })
    }

    fn LockServer(&self, _lock: BOOL) -> Result<()> {
        Ok(())
    }
}

#[no_mangle]
pub unsafe extern "system" fn DllGetClassObject(rclsid: *const GUID, riid: *const GUID, ppv: *mut *mut c_void) -> HRESULT {
    guard("DllGetClassObject", E_UNEXPECTED, || {
        if ppv.is_null() || rclsid.is_null() {
            return E_POINTER;
        }
        *ppv = std::ptr::null_mut();
        if *rclsid != CLSID_TAP {
            return CLASS_E_CLASSNOTAVAILABLE;
        }
        let factory: IClassFactory = Factory.into();
        factory.query(riid, ppv)
    })
}

/// Never unload: callbacks registered with XAML point into this module.
#[no_mangle]
pub extern "system" fn DllCanUnloadNow() -> HRESULT {
    S_FALSE
}
