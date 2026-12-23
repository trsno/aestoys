//! Property reads and writes through `IVisualTreeService2`. All of these must
//! run on the UI thread that owns the element.

use crate::xamlom::*;
use windows::core::{Interface, BSTR};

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
    for (_, _, original) in changes {
        if let Original::Object(raw) = original {
            unsafe { drop(windows::core::IUnknown::from_raw(raw as *mut std::ffi::c_void)) };
        }
    }
}

/// One property we changed: (object, property index, original).
pub type Change = (InstanceHandle, u32, Original);

/// The property chain of `handle`. The arrays are leaked; this only runs for
/// elements matched by a rule.
pub unsafe fn chain(vts: &IVisualTreeService2, handle: InstanceHandle) -> (&'static [PropertyChainSource], &'static [PropertyChainValue]) {
    let (mut sc, mut pc) = (0u32, 0u32);
    let (mut sources, mut values) = (std::ptr::null_mut(), std::ptr::null_mut());
    let hr = vts.GetPropertyValuesChain(handle, &mut sc, &mut sources, &mut pc, &mut values);
    if hr.is_err() || values.is_null() {
        return (&[], &[]);
    }
    let sources = if sources.is_null() {
        &[][..]
    } else {
        std::slice::from_raw_parts(sources as *const PropertyChainSource, sc as usize)
    };
    (sources, std::slice::from_raw_parts(values as *const PropertyChainValue, pc as usize))
}

/// Logs the properties of an element (a `?selector` line in rules.txt).
pub unsafe fn dump(vts: &IVisualTreeService2, handle: InstanceHandle, what: &str) {
    let (sources, values) = chain(vts, handle);
    crate::log(&format!("properties of {what} ({}):", values.len()));
    for v in values {
        let source = sources.get(v.PropertyChainIndex as usize).map(|s| s.Source).unwrap_or(-1);
        crate::log(&format!("  {} = {} : {} (source {source})", bstr_to_string(v.PropertyName), bstr_to_string(v.ValueType), bstr_to_string(v.Value)));
    }
}

/// The effective (first) chain entry for `property`.
unsafe fn find(vts: &IVisualTreeService2, handle: InstanceHandle, property: &str) -> Option<(PropertyChainValue, i32)> {
    let (sources, values) = chain(vts, handle);
    let v = values.iter().find(|v| bstr_to_string(v.PropertyName) == property)?;
    let source = sources.get(v.PropertyChainIndex as usize).map(|s| s.Source).unwrap_or(-1);
    Some((*v, source))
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
pub unsafe fn set(
    vts: &IVisualTreeService2,
    diag: &IXamlDiagnostics,
    handle: InstanceHandle,
    property: &str,
    value_type: &str,
    value: &str,
) -> Result<Change, String> {
    let (current, source) = find(vts, handle, property).ok_or_else(|| format!("property {property} not found"))?;
    let original = if source != SOURCE_LOCAL || current.MetadataBits & 0x20 != 0 {
        Original::Clear
    } else if current.MetadataBits & 0x1 != 0 {
        let mut object = std::ptr::null_mut();
        match bstr_to_string(current.Value).parse::<InstanceHandle>() {
            Ok(h) if diag.GetIInspectableFromHandle(h, &mut object).is_ok() && !object.is_null() => Original::Object(object as usize),
            _ => Original::Clear,
        }
    } else {
        Original::Text(bstr_to_string(current.ValueType), bstr_to_string(current.Value))
    };
    let new_value = create(vts, value_type, value)?;
    let hr = vts.SetProperty(handle, new_value, current.Index);
    if hr.is_err() {
        forget(vec![(handle, current.Index, original)]);
        return Err(format!("SetProperty({property}) {:#010x}", hr.0 as u32));
    }
    Ok((handle, current.Index, original))
}

pub unsafe fn undo(vts: &IVisualTreeService2, diag: &IXamlDiagnostics, (handle, index, original): Change) -> Result<(), String> {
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
    forget(vec![(handle, index, original)]);
    result
}

/// Handle of the object a property refers to (MetadataBit IsValueHandle).
unsafe fn object(vts: &IVisualTreeService2, handle: InstanceHandle, property: &str) -> Option<InstanceHandle> {
    let (v, _) = find(vts, handle, property)?;
    if v.MetadataBits & 0x1 == 0 {
        return None;
    }
    bstr_to_string(v.Value).parse().ok()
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
    bstr_to_string(items.get(index)?.Value).parse().ok()
}

/// Resolves `A[i].B[j].Prop` to (object handle, `Prop`). The final property
/// name may contain a dot (attached properties such as `Grid.Row`).
pub unsafe fn resolve<'a>(vts: &IVisualTreeService2, mut handle: InstanceHandle, path: &'a str) -> Result<(InstanceHandle, &'a str), String> {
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
