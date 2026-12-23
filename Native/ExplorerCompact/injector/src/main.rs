//! Injects the aestoys Explorer Compact TAP into running explorer.exe processes
//! through the XAML Diagnostics API exported by Microsoft.Internal.FrameworkUdk.dll
//! (WinUI 3). Safe to run again for a process: the TAP attaches once per UI thread.
//!
//! Usage: explorer-compact --data <dir> --pid <PID> [--pid <PID>...] [--dump] [--max <N>]
//!
//! Exit code 0 when at least one connection took the TAP.

mod symbols;

// The TAP's rule matching is tested from here: a test program of the DLL itself needs version 6 of
// Windows' common controls, which only a program with a manifest gets.
#[cfg(test)]
#[allow(dead_code)]
#[path = "../../tap/src/rules.rs"]
mod rules;
#[cfg(test)]
fn data_dir() -> &'static str {
    "."
}
#[cfg(test)]
fn log(_: &str) {}

use std::path::{Path, PathBuf};

use windows::core::{GUID, HRESULT, HSTRING, PCWSTR};
use windows::Win32::Foundation::{CloseHandle, HANDLE};
use windows::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, Module32FirstW, Module32NextW, MODULEENTRY32W, TH32CS_SNAPMODULE,
};
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryExW, LOAD_WITH_ALTERED_SEARCH_PATH};

/// Must match `CLSID_TAP` in the tap crate.
const CLSID_TAP: GUID = GUID::from_u128(0x6b3e1a52_9c47_4d0e_8f2a_3c5d7e91b4a8);
const TAP_DLL: &str = "explorer_compact_tap.dll";
const HR_NOT_FOUND: i32 = 0x80070490u32 as i32;

type InitializeXamlDiagnosticsEx =
    unsafe extern "system" fn(PCWSTR, u32, PCWSTR, PCWSTR, GUID, PCWSTR) -> HRESULT;

fn wide_to_string(w: &[u16]) -> String {
    let len = w.iter().position(|&c| c == 0).unwrap_or(w.len());
    String::from_utf16_lossy(&w[..len])
}

/// Name and path of every module loaded in `pid`. An error isn't "none": attaching to a process
/// that has the TAP already would put a second copy in it.
fn modules(pid: u32) -> Result<Vec<(String, PathBuf)>, String> {
    unsafe {
        // The snapshot fails while the process is loading or unloading a DLL: try again.
        let mut tries = 0;
        let snap: HANDLE = loop {
            match CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, pid) {
                Ok(s) => break s,
                Err(e) if tries >= 10 => return Err(format!("can't list its modules: {e}")),
                Err(_) => {
                    tries += 1;
                    std::thread::sleep(std::time::Duration::from_millis(20));
                }
            }
        };
        let mut me = MODULEENTRY32W { dwSize: std::mem::size_of::<MODULEENTRY32W>() as u32, ..Default::default() };
        let mut all = Vec::new();
        let mut more = Module32FirstW(snap, &mut me).is_ok();
        while more {
            all.push((wide_to_string(&me.szModule), PathBuf::from(wide_to_string(&me.szExePath))));
            more = Module32NextW(snap, &mut me).is_ok();
        }
        let _ = CloseHandle(snap);
        if all.is_empty() { Err("can't list its modules".into()) } else { Ok(all) }
    }
}

/// Full path of the module `name` loaded in `pid`.
fn find_module(pid: u32, name: &str) -> Option<PathBuf> {
    modules(pid).ok()?.into_iter().find(|(n, _)| n.eq_ignore_ascii_case(name)).map(|(_, path)| path)
}

/// Whether a TAP DLL is already loaded in `pid` (staged as `tap-<hash>.dll`).
fn has_tap(pid: u32) -> Result<bool, String> {
    Ok(modules(pid)?.iter().any(|(n, _)| {
        let n = n.to_ascii_lowercase();
        n.starts_with("tap-") && n.ends_with(".dll")
    }))
}

/// Copies the TAP DLL to a content-stamped name in `<data>\bin`, so a copy
/// Explorer already has loaded (and locked) never blocks an aestoys update.
fn stage_tap_dll(data: &Path) -> Result<PathBuf, String> {
    let exe = std::env::current_exe().map_err(|e| e.to_string())?;
    let src = exe.parent().unwrap().join(TAP_DLL);
    let bytes = std::fs::read(&src).map_err(|e| format!("read {}: {e}", src.display()))?;
    let hash = bytes.iter().fold(0xcbf29ce484222325u64, |h, &b| (h ^ b as u64).wrapping_mul(0x100000001b3));
    let dir = data.join("bin");
    std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    let dst = dir.join(format!("tap-{hash:016x}.dll"));
    // Compared, not just looked for: a crash or full disk can leave half a DLL under the name.
    if std::fs::read(&dst).ok().as_deref() != Some(&bytes[..]) {
        let tmp = dir.join(format!("tap-{hash:016x}.{}.part", std::process::id()));
        std::fs::write(&tmp, &bytes).and_then(|_| std::fs::rename(&tmp, &dst)).map_err(|e| {
            let _ = std::fs::remove_file(&tmp);
            e.to_string()
        })?;
    }
    Ok(dst)
}

fn inject(pid: u32, data: &Path, dll: &Path, dump: bool, max: u32) -> Result<u32, String> {
    let mut init = format!("data={}", data.display());
    if dump {
        init.push_str(";dump");
    }
    // Symbol data for the header height hook. Without it the TAP leaves
    // Explorer stock (it fails closed), so report but carry on.
    match find_module(pid, "Windows.UI.FileExplorer.dll").map(|p| symbols::resolve(&p, data)) {
        Some(Ok(info)) => init = format!("{init};{}", info.init_data()),
        // Without it the TAP would stay stock (it fails closed), so don't attach
        // yet: a later run with the symbols does.
        Some(Err(e)) => return Err(format!("height hook unavailable: {e}")),
        None => return Err("Windows.UI.FileExplorer.dll not loaded (no Explorer window yet)".into()),
    }
    let udk = find_module(pid, "Microsoft.Internal.FrameworkUdk.dll").ok_or("Microsoft.Internal.FrameworkUdk.dll not loaded")?;

    unsafe {
        let module = LoadLibraryExW(&HSTRING::from(udk.as_os_str()), HANDLE::default(), LOAD_WITH_ALTERED_SEARCH_PATH)
            .map_err(|e| format!("LoadLibrary FrameworkUdk: {e}"))?;
        let proc_addr = GetProcAddress(module, windows::core::s!("InitializeXamlDiagnosticsEx"))
            .ok_or("InitializeXamlDiagnosticsEx not exported")?;
        let ixde: InitializeXamlDiagnosticsEx = std::mem::transmute(proc_addr);

        let dll_w = HSTRING::from(dll.as_os_str());
        let empty = HSTRING::new();
        let mut ok = 0;
        for i in 1..=max {
            let ep = format!("WinUIVisualDiagConnection{i}");
            let name = HSTRING::from(ep.as_str());
            let init_w = HSTRING::from(format!("{init};ep={ep}"));
            let hr = ixde(PCWSTR(name.as_ptr()), pid, PCWSTR(empty.as_ptr()), PCWSTR(dll_w.as_ptr()), CLSID_TAP, PCWSTR(init_w.as_ptr()));
            if hr.is_ok() {
                ok += 1;
            } else if hr.0 != HR_NOT_FOUND {
                println!("pid {pid}: connection {i}: {:#010x}", hr.0 as u32);
            }
        }
        Ok(ok)
    }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let get = |flag: &str| args.iter().position(|a| a == flag).and_then(|i| args.get(i + 1)).cloned();
    let pids: Vec<u32> = args
        .windows(2)
        .filter(|w| w[0] == "--pid")
        .filter_map(|w| w[1].parse().ok())
        .collect();
    let Some(data) = get("--data").map(PathBuf::from) else {
        eprintln!("usage: explorer-compact --data <dir> --pid <PID> [--pid <PID>...] [--dump] [--max <N>]");
        std::process::exit(2);
    };
    if pids.is_empty() {
        eprintln!("no --pid given");
        std::process::exit(2);
    }
    // One run at a time (they share the symbol cache and the staged DLL).
    let _lock = {
        use std::os::windows::fs::OpenOptionsExt;
        let _ = std::fs::create_dir_all(&data);
        let path = data.join("injector.lock");
        let mut lock = None;
        for _ in 0..1200 {
            // share_mode(0): exclusive while this run holds it.
            match std::fs::OpenOptions::new().create(true).write(true).share_mode(0).open(&path) {
                Ok(f) => {
                    lock = Some(f);
                    break;
                }
                Err(_) => std::thread::sleep(std::time::Duration::from_millis(250)),
            }
        }
        lock
    };
    let dump = args.iter().any(|a| a == "--dump");
    // --force: attach even if the process already has the TAP (tests only).
    let force = args.iter().any(|a| a == "--force");
    let max: u32 = get("--max").and_then(|s| s.parse().ok()).unwrap_or(32);

    let _ = std::fs::create_dir_all(&data);
    let rules = data.join("rules.txt");
    if !rules.exists() {
        let _ = std::fs::write(&rules, include_str!("../../rules.default.txt"));
    }

    let dll = match stage_tap_dll(&data) {
        Ok(p) => p,
        Err(e) => {
            eprintln!("stage dll: {e}");
            std::process::exit(1);
        }
    };

    let mut total = 0;
    for pid in pids {
        // A process that already has a TAP keeps it: a second copy (from a newer
        // build) would fight the first over the hook and the header. A new build
        // takes over when Explorer restarts.
        // Reconnecting a window's diagnostics endpoint invalidates everything
        // the TAP holds for it, so a process that has the TAP is left alone:
        // the TAP attaches that process's new windows itself.
        if !force {
            match has_tap(pid) {
                Ok(false) => {}
                Ok(true) => {
                    println!("pid {pid}: already attached");
                    total += 1;
                    continue;
                }
                Err(e) => {
                    println!("pid {pid}: {e}");
                    continue;
                }
            }
        }
        let dll = &dll;
        match inject(pid, &data, dll, dump, max) {
            Ok(n) => {
                println!("pid {pid}: {n} connection(s)");
                total += n;
            }
            Err(e) => println!("pid {pid}: {e}"),
        }
    }
    std::process::exit(if total > 0 { 0 } else { 1 });
}
