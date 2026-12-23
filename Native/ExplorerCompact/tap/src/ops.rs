//! Property reads and writes through `IVisualTreeService2`. All of these must
//! run on the UI thread that owns the element.

use crate::xamlom::*;
use windows::core::{Interface, BSTR};
use windows::Win32::System::Com::CoTaskMemFree;

/// How to put a property back the way Explorer had it.
#[derive(Debug)]
pub enum Original {
    /// Explorer had set a local plain value: recreate it from its text.
    Text(String, String),
    /// Explorer had set a local object (a brush, say). We hold a reference
    /// (raw IInspectable) so it survives being replaced; diagnostics handles
    /// to it go stale once nothing else references it.
    Object(usize),
    /// The value came from a style, template or default: clear ours.
    Clear,
}

/// Releases what an `Original` holds without undoing (the element is gone).
pub fn forget(changes: Vec<Change>) {
    for (_, _, original, _) in changes {
        if let Original::Object(raw) = original {
            unsafe { drop(windows::core::IUnknown::from_raw(raw as *mut std::ffi::c_void)) };
        }
    }
}

/// One property we changed: (object, property index, original, path from the matched element).
pub type Change = (InstanceHandle, u32, Original, String);

/// Arrays XAML diagnostics hands out are the caller's to free, and so is every string in them
/// (WinUI source: XamlDiagnostics::Realize allocates with CoTaskMemAlloc and moves the BSTRs in).
unsafe fn free_strings(strings: &[RawBstr]) {
    for s in strings {
        drop(BSTR::from_raw(*s));
    }
}

/// The property chain of an element; frees it when dropped.
pub struct Chain {
    sources: (*mut PropertyChainSource, usize),
    values: (*mut PropertyChainValue, usize),
}

unsafe fn slice<'a, T>((p, n): (*mut T, usize)) -> &'a [T] {
    if p.is_null() { &[] } else { std::slice::from_raw_parts(p, n) }
}

impl Chain {
    unsafe fn of(vts: &IVisualTreeService2, handle: InstanceHandle) -> Chain {
        let (mut sc, mut pc) = (0u32, 0u32);
        let (mut sources, mut values) = (std::ptr::null_mut(), std::ptr::null_mut());
        let hr = vts.GetPropertyValuesChain(handle, &mut sc, &mut sources, &mut pc, &mut values);
        if hr.is_err() {
            return Chain { sources: (std::ptr::null_mut(), 0), values: (std::ptr::null_mut(), 0) };
        }
        Chain { sources: (sources as *mut PropertyChainSource, sc as usize), values: (values as *mut PropertyChainValue, pc as usize) }
    }

    /// Where a value comes from (`BaseValueSource`), -1 if unknown.
    unsafe fn source_of(&self, v: &PropertyChainValue) -> i32 {
        slice(self.sources).get(v.PropertyChainIndex as usize).map(|s| s.Source).unwrap_or(-1)
    }
}

impl Drop for Chain {
    fn drop(&mut self) {
        unsafe {
            for s in slice(self.sources) {
                free_strings(&[s.TargetType, s.Name, s.SrcInfo.FileName, s.SrcInfo.Hash]);
            }
            for v in slice(self.values) {
                free_strings(&[v.Type, v.DeclaringType, v.ValueType, v.ItemType, v.Value, v.PropertyName]);
            }
            CoTaskMemFree(Some(self.sources.0 as *const _));
            CoTaskMemFree(Some(self.values.0 as *const _));
        }
    }
}

/// Logs the properties of an element (a `?selector` line in rules.txt).
pub unsafe fn dump(vts: &IVisualTreeService2, handle: InstanceHandle, what: &str) {
    let chain = Chain::of(vts, handle);
    let values = slice(chain.values);
    crate::log(&format!("properties of {what} ({}):", values.len()));
    for v in values {
        crate::log(&format!("  {} = {} : {} (source {})", bstr_to_string(v.PropertyName), bstr_to_string(v.ValueType), bstr_to_string(v.Value), chain.source_of(v)));
    }
}

/// A property as it is now.
struct Current {
    index: u32,
    value: String,
    value_type: String,
    metadata: i64,
    source: i32,
}

/// The effective (first) chain entry for `property`.
unsafe fn find(vts: &IVisualTreeService2, handle: InstanceHandle, property: &str) -> Option<Current> {
    let chain = Chain::of(vts, handle);
    let v = slice(chain.values).iter().find(|v| bstr_to_string(v.PropertyName) == property)?;
    Some(Current { index: v.Index, value: bstr_to_string(v.Value), value_type: bstr_to_string(v.ValueType), metadata: v.MetadataBits, source: chain.source_of(v) })
}

unsafe fn create(vts: &IVisualTreeService2, value_type: &str, value: &str) -> Result<InstanceHandle, String> {
    let ty = BSTR::from(value_type);
    let val = BSTR::from(value);
    let mut handle: InstanceHandle = 0;
    let hr = vts.CreateInstance(ty.as_ptr(), val.as_ptr(), &mut handle);
    if hr.is_err() {
        return Err(format!("CreateInstance({value_type}, {value}) {:#010x}", hr.0 as u32));
    }
    Ok(handle)
}

/// Sets `property` (found by name; GetPropertyIndex is E_INVALIDARG on WinUI 3)
/// and returns how to undo it.
/// Sets the property at `path` (see `resolve`) from `element`.
pub unsafe fn set(
    vts: &IVisualTreeService2,
    diag: &IXamlDiagnostics,
    element: InstanceHandle,
    path: &str,
    value_type: &str,
    value: &str,
) -> Result<Change, String> {
    let (handle, property) = resolve(vts, element, path)?;
    let current = find(vts, handle, property).ok_or_else(|| format!("property {property} not found"))?;
    let original = if current.source != SOURCE_LOCAL || current.metadata & 0x20 != 0 {
        Original::Clear
    } else if current.metadata & 0x1 != 0 {
        let mut object = std::ptr::null_mut();
        match current.value.parse::<InstanceHandle>() {
            Ok(h) if diag.GetIInspectableFromHandle(h, &mut object).is_ok() && !object.is_null() => Original::Object(object as usize),
            _ => Original::Clear,
        }
    } else {
        Original::Text(current.value_type.clone(), current.value.clone())
    };
    let new_value = match create(vts, value_type, value) {
        Ok(v) => v,
        Err(e) => {
            forget(vec![(handle, current.index, original, String::new())]);
            return Err(e);
        }
    };
    let hr = vts.SetProperty(handle, new_value, current.index);
    if hr.is_err() {
        forget(vec![(handle, current.index, original, String::new())]);
        return Err(format!("SetProperty({property}) {:#010x}", hr.0 as u32));
    }
    Ok((handle, current.index, original, path.to_string()))
}

pub unsafe fn undo(vts: &IVisualTreeService2, diag: &IXamlDiagnostics, element: InstanceHandle, (handle, index, original, path): Change) -> Result<(), String> {
    // Look nested objects (a grid's columns) up again: a connection made since doesn't know them yet.
    let handle = resolve(vts, element, &path).map(|(h, _)| h).unwrap_or(handle);
    let hr = match &original {
        Original::Clear => vts.ClearProperty(handle, index),
        Original::Text(ty, value) => match create(vts, ty, value) {
            Ok(v) => vts.SetProperty(handle, v, index),
            // Can't rebuild it from text: fall back to the style/default value.
            Err(_) => vts.ClearProperty(handle, index),
        },
        Original::Object(raw) => {
            let mut v: InstanceHandle = 0;
            let hr = diag.RegisterInstance(*raw as *mut std::ffi::c_void, &mut v);
            if hr.is_ok() { vts.SetProperty(handle, v, index) } else { hr }
        }
    };
    let result = if hr.is_err() { Err(format!("undo {handle}[{index}] {original:?} {:#010x}", hr.0 as u32)) } else { Ok(()) };
    forget(vec![(handle, index, original, path)]);
    result
}

/// Handle of the object a property refers to (MetadataBit IsValueHandle).
unsafe fn object(vts: &IVisualTreeService2, handle: InstanceHandle, property: &str) -> Option<InstanceHandle> {
    let v = find(vts, handle, property)?;
    if v.metadata & 0x1 == 0 {
        return None;
    }
    v.value.parse().ok()
}

unsafe fn collection_item(vts: &IVisualTreeService2, coll: InstanceHandle, index: usize) -> Option<InstanceHandle> {
    let mut size = 0u32;
    if vts.GetCollectionCount(coll, &mut size).is_err() || index >= size as usize {
        return None;
    }
    let mut count = size;
    let mut values = std::ptr::null_mut();
    if vts.GetCollectionElements(coll, 0, &mut count, &mut values).is_err() || values.is_null() {
        return None;
    }
    let items = std::slice::from_raw_parts(values as *const CollectionElementValue, count as usize);
    let item = items.get(index).and_then(|i| bstr_to_string(i.Value).parse().ok());
    for i in items {
        free_strings(&[i.ValueType, i.Value]);
    }
    CoTaskMemFree(Some(values as *const _));
    item
}

/// Resolves `A[i].B[j].Prop` to (object handle, `Prop`). The final property
/// name may contain a dot (attached properties such as `Grid.Row`).
unsafe fn resolve<'a>(vts: &IVisualTreeService2, mut handle: InstanceHandle, path: &'a str) -> Result<(InstanceHandle, &'a str), String> {
    let (prefix, last) = match path.rfind("].") {
        Some(i) => (&path[..=i], &path[i + 2..]),
        None => ("", path),
    };
    for seg in prefix.split("].").filter(|s| !s.is_empty()) {
        let seg = seg.trim_end_matches(']');
        let (prop, index) = seg.split_once('[').ok_or_else(|| format!("segment {seg} needs an [index]"))?;
        let index: usize = index.parse().map_err(|_| format!("bad index in {seg}"))?;
        let coll = object(vts, handle, prop).ok_or_else(|| format!("{prop} is not an object"))?;
        handle = collection_item(vts, coll, index).ok_or_else(|| format!("{prop}[{index}] not found"))?;
    }
    Ok((handle, last))
}
