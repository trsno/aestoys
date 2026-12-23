//! Resolves `XamlIslandViewAdapter::get_DesiredSizeInPhysicalPixels` and its
//! single vtable slot in Windows.UI.FileExplorer.dll, using the module's public
//! PDB from Microsoft's symbol server. Results are cached per PDB id under
//! `<data dir>\symbols\<id>\`.

use std::path::{Path, PathBuf};

use windows::core::{HSTRING, PCWSTR};
use windows::Win32::Foundation::HANDLE;
use windows::Win32::System::Diagnostics::Debug::{
    SymCleanup, SymFromNameW, SymInitializeW, SymLoadModuleExW, SymSetOptions, SYMBOL_INFOW,
    SYMOPT_EXACT_SYMBOLS, SYMOPT_UNDNAME, SYM_LOAD_FLAGS,
};
use windows::Win32::System::Threading::GetCurrentProcess;

const METHOD: &str = "XamlIslandViewAdapter::get_DesiredSizeInPhysicalPixels";
const SYMBOL_SERVER: &str = "https://msdl.microsoft.com/download/symbols";

/// What the TAP needs to install the height hook.
pub struct HookInfo {
    /// `<TimeDateStamp>-<SizeOfImage>` in hex: identity of the exact DLL build.
    pub identity: String,
    pub fn_rva: u32,
    pub slot_rva: u32,
}

impl HookInfo {
    pub fn init_data(&self) -> String {
        format!("fe={};fn={:x};slot={:x}", self.identity, self.fn_rva, self.slot_rva)
    }
}

struct Pe {
    bytes: Vec<u8>,
    image_base: u64,
    timestamp: u32,
    size_of_image: u32,
    /// (virtual address, virtual size, raw offset, raw size)
    sections: Vec<(u32, u32, u32, u32)>,
    debug_dir: (u32, u32),
}

fn u16_at(b: &[u8], o: usize) -> u16 {
    u16::from_le_bytes(b[o..o + 2].try_into().unwrap())
}
fn u32_at(b: &[u8], o: usize) -> u32 {
    u32::from_le_bytes(b[o..o + 4].try_into().unwrap())
}
fn u64_at(b: &[u8], o: usize) -> u64 {
    u64::from_le_bytes(b[o..o + 8].try_into().unwrap())
}

impl Pe {
    fn read(path: &Path) -> Result<Pe, String> {
        let bytes = std::fs::read(path).map_err(|e| format!("read {}: {e}", path.display()))?;
        let pe = u32_at(&bytes, 0x3C) as usize;
        if &bytes[pe..pe + 4] != b"PE\0\0" || u16_at(&bytes, pe + 24) != 0x20B {
            return Err("not a PE32+ image".into());
        }
        let opt = pe + 24;
        let nsec = u16_at(&bytes, pe + 6) as usize;
        let sec0 = opt + u16_at(&bytes, pe + 20) as usize;
        let sections = (0..nsec)
            .map(|i| {
                let s = sec0 + 40 * i;
                (u32_at(&bytes, s + 12), u32_at(&bytes, s + 8), u32_at(&bytes, s + 20), u32_at(&bytes, s + 16))
            })
            .collect();
        Ok(Pe {
            image_base: u64_at(&bytes, opt + 24),
            timestamp: u32_at(&bytes, pe + 8),
            size_of_image: u32_at(&bytes, opt + 56),
            debug_dir: (u32_at(&bytes, opt + 112 + 6 * 8), u32_at(&bytes, opt + 112 + 6 * 8 + 4)),
            sections,
            bytes,
        })
    }

    fn rva_to_offset(&self, rva: u32) -> Option<usize> {
        self.sections
            .iter()
            .find(|(va, vs, _, _)| rva >= *va && rva < va + vs)
            .map(|(va, _, raw, _)| (rva - va + raw) as usize)
    }

    /// (pdb file name, symbol server id) from the CodeView RSDS record.
    fn pdb_id(&self) -> Option<(String, String)> {
        let dir = self.rva_to_offset(self.debug_dir.0)?;
        for i in 0..self.debug_dir.1 as usize / 28 {
            let e = dir + 28 * i;
            if u32_at(&self.bytes, e + 12) != 2 {
                continue; // not IMAGE_DEBUG_TYPE_CODEVIEW
            }
            let p = u32_at(&self.bytes, e + 24) as usize;
            if &self.bytes[p..p + 4] != b"RSDS" {
                continue;
            }
            let g = &self.bytes[p + 4..p + 20];
            let guid = format!(
                "{:08X}{:04X}{:04X}{}",
                u32_at(g, 0),
                u16_at(g, 4),
                u16_at(g, 6),
                g[8..].iter().map(|b| format!("{b:02X}")).collect::<String>()
            );
            let age = u32_at(&self.bytes, p + 20);
            let name_bytes = &self.bytes[p + 24..];
            let len = name_bytes.iter().position(|&c| c == 0)?;
            let name = String::from_utf8_lossy(&name_bytes[..len]).to_string();
            let name = name.rsplit('\\').next().unwrap_or(&name).to_string();
            return Some((name, format!("{guid}{age:X}")));
        }
        None
    }

    /// RVAs of every 8-byte value in the image's sections equal to `rva`
    /// relocated to the preferred image base.
    fn pointer_slots(&self, rva: u32) -> Vec<u32> {
        let target = self.image_base + rva as u64;
        let mut hits = Vec::new();
        for &(va, _, raw, rs) in &self.sections {
            let (raw, rs) = (raw as usize, rs as usize);
            let mut o = raw;
            while o + 8 <= raw + rs && o + 8 <= self.bytes.len() {
                if u64_at(&self.bytes, o) == target {
                    hits.push((o - raw) as u32 + va);
                }
                o += 8;
            }
        }
        hits
    }
}

/// Downloads with curl.exe (part of Windows), retrying: the symbol server
/// answers 503 now and then.
fn download(url: &str, dest: &Path) -> Result<(), String> {
    let tmp = dest.with_extension(format!("{}.part", std::process::id()));
    let mut last = String::new();
    for attempt in 0..4 {
        if attempt > 0 {
            std::thread::sleep(std::time::Duration::from_secs(2 * attempt));
        }
        let status = std::process::Command::new("curl.exe")
            .args(["-sSfL", "--max-time", "120", "-A", "Microsoft-Symbol-Server/10.0.0.0", "-o"])
            .arg(&tmp)
            .arg(url)
            .status()
            .map_err(|e| format!("curl: {e}"))?;
        if status.success() {
            return std::fs::rename(&tmp, dest).map_err(|e| e.to_string());
        }
        let _ = std::fs::remove_file(&tmp);
        last = format!("download failed ({status}): {url}");
    }
    Err(last)
}

/// Address of `name` in `image` relative to its base, via dbghelp.
fn symbol_rva(image: &Path, pdb_dir: &Path, name: &str) -> Result<u32, String> {
    const BASE: u64 = 0x1000_0000;
    unsafe {
        let process: HANDLE = GetCurrentProcess();
        SymSetOptions(SYMOPT_UNDNAME | SYMOPT_EXACT_SYMBOLS);
        SymInitializeW(process, &HSTRING::from(pdb_dir.as_os_str()), false).map_err(|e| format!("SymInitialize: {e}"))?;
        let result = (|| {
            let base = SymLoadModuleExW(
                process,
                HANDLE::default(),
                &HSTRING::from(image.as_os_str()),
                PCWSTR::null(),
                BASE,
                0,
                None,
                SYM_LOAD_FLAGS(0),
            );
            if base == 0 {
                return Err(format!("SymLoadModuleEx: {}", windows::core::Error::from_win32()));
            }
            // SYMBOL_INFOW with room for the name.
            let mut buf = vec![0u64; (std::mem::size_of::<SYMBOL_INFOW>() + 2 * 1024) / 8 + 1];
            let info = buf.as_mut_ptr() as *mut SYMBOL_INFOW;
            (*info).SizeOfStruct = std::mem::size_of::<SYMBOL_INFOW>() as u32;
            (*info).MaxNameLen = 1024;
            SymFromNameW(process, &HSTRING::from(name), info).map_err(|e| format!("SymFromName({name}): {e}"))?;
            Ok(((*info).Address - base) as u32)
        })();
        let _ = SymCleanup(process);
        result
    }
}

/// Resolves the hook target for the Windows.UI.FileExplorer.dll at `image`.
pub fn resolve(image: &Path, data: &Path) -> Result<HookInfo, String> {
    let pe = Pe::read(image)?;
    let identity = format!("{:x}-{:x}", pe.timestamp, pe.size_of_image);
    let (pdb_name, id) = pe.pdb_id().ok_or("no CodeView record")?;
    let dir: PathBuf = data.join("symbols").join(&id);
    std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;

    let one_slot = |rva: u32| match pe.pointer_slots(rva).as_slice() {
        [slot] => Ok(*slot),
        slots => Err(format!("expected exactly 1 vtable slot for {METHOD}, found {}", slots.len())),
    };
    let cache = dir.join("hook.txt");
    if let Some(fn_rva) = std::fs::read_to_string(&cache).ok().and_then(|s| u32::from_str_radix(s.trim(), 16).ok()) {
        if let Ok(slot_rva) = one_slot(fn_rva) {
            return Ok(HookInfo { identity, fn_rva, slot_rva });
        }
        // Damaged (a crash or full disk while it was written): look it up again.
        let _ = std::fs::remove_file(&cache);
    }

    let pdb = dir.join(&pdb_name);
    let fetch = || {
        println!("downloading {pdb_name} ({id})");
        download(&format!("{SYMBOL_SERVER}/{pdb_name}/{id}/{pdb_name}"), &pdb)
    };
    // A symbol file that doesn't work may be damaged: get it again, but not at every new window.
    let old = std::fs::metadata(&pdb).and_then(|m| m.modified()).ok().and_then(|t| t.elapsed().ok()).is_some_and(|age| age.as_secs() > 3600);
    if !pdb.exists() {
        fetch()?;
    }
    let find = || symbol_rva(image, &dir, METHOD).and_then(|rva| one_slot(rva).map(|slot| (rva, slot)));
    let (fn_rva, slot_rva) = match find() {
        Err(_) if old => {
            fetch()?;
            find()?
        }
        found => found?,
    };
    let tmp = dir.join(format!("hook.{}.part", std::process::id()));
    if std::fs::write(&tmp, format!("{fn_rva:x}")).is_ok() {
        let _ = std::fs::rename(&tmp, &cache);
    }
    Ok(HookInfo { identity, fn_rva, slot_rva })
}
