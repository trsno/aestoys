//! Hand-written bindings for the XAML Diagnostics interfaces in the Windows SDK's
//! `um/xamlOM.idl` (SDK 10.0.28000). The `windows` crate doesn't ship them.
//! Method order and struct layout must match the IDL exactly: a mismatch crashes
//! the host process instead of failing cleanly.
//!
//! BSTR fields and parameters are raw `*const u16` on purpose. Strings in
//! structs handed to callbacks belong to the caller and must not be freed here.
#![allow(non_snake_case, non_camel_case_types, dead_code)]

use std::ffi::c_void;
use windows::core::{interface, IUnknown, IUnknown_Vtbl, HRESULT, PCWSTR};

pub type InstanceHandle = u64;
pub type RawBstr = *const u16;

pub const MUTATION_ADD: i32 = 0;
pub const MUTATION_REMOVE: i32 = 1;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct SourceInfo {
    pub FileName: RawBstr,
    pub LineNumber: u32,
    pub ColumnNumber: u32,
    pub CharPosition: u32,
    pub Hash: RawBstr,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct ParentChildRelation {
    pub Parent: InstanceHandle,
    pub Child: InstanceHandle,
    pub ChildIndex: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct VisualElement {
    pub Handle: InstanceHandle,
    pub SrcInfo: SourceInfo,
    pub Type: RawBstr,
    pub Name: RawBstr,
    pub NumChildren: u32,
}

/// `BaseValueSource::BaseValueSourceLocal`.
pub const SOURCE_LOCAL: i32 = 4;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PropertyChainSource {
    pub Handle: InstanceHandle,
    pub TargetType: RawBstr,
    pub Name: RawBstr,
    pub Source: i32,
    pub SrcInfo: SourceInfo,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PropertyChainValue {
    pub Index: u32,
    pub Type: RawBstr,
    pub DeclaringType: RawBstr,
    pub ValueType: RawBstr,
    pub ItemType: RawBstr,
    pub Value: RawBstr,
    pub Overridden: i32,
    pub MetadataBits: i64,
    pub PropertyName: RawBstr,
    pub PropertyChainIndex: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct CollectionElementValue {
    pub Index: u32,
    pub ValueType: RawBstr,
    pub Value: RawBstr,
    pub MetadataBits: i64,
}

#[interface("AA7A8931-80E4-4FEC-8F3B-553F87B4966E")]
pub unsafe trait IVisualTreeServiceCallback: IUnknown {
    pub fn OnVisualTreeChange(
        &self,
        relation: ParentChildRelation,
        element: VisualElement,
        mutation_type: i32,
    ) -> HRESULT;
}

#[interface("BAD9EB88-AE77-4397-B948-5FA2DB0A19EA")]
pub unsafe trait IVisualTreeServiceCallback2: IVisualTreeServiceCallback {
    pub fn OnElementStateChanged(&self, element: InstanceHandle, state: i32, context: PCWSTR) -> HRESULT;
}

#[interface("A593B11A-D17F-48BB-8F66-83910731C8A5")]
pub unsafe trait IVisualTreeService: IUnknown {
    pub fn AdviseVisualTreeChange(&self, callback: *mut c_void) -> HRESULT;
    pub fn UnadviseVisualTreeChange(&self, callback: *mut c_void) -> HRESULT;
    pub fn GetEnums(&self, count: *mut u32, enums: *mut *mut c_void) -> HRESULT;
    pub fn CreateInstance(&self, type_name: RawBstr, value: RawBstr, instance: *mut InstanceHandle) -> HRESULT;
    pub fn GetPropertyValuesChain(
        &self,
        instance: InstanceHandle,
        source_count: *mut u32,
        sources: *mut *mut c_void,
        property_count: *mut u32,
        values: *mut *mut c_void,
    ) -> HRESULT;
    pub fn SetProperty(&self, instance: InstanceHandle, value: InstanceHandle, property_index: u32) -> HRESULT;
    pub fn ClearProperty(&self, instance: InstanceHandle, property_index: u32) -> HRESULT;
    pub fn GetCollectionCount(&self, instance: InstanceHandle, size: *mut u32) -> HRESULT;
    pub fn GetCollectionElements(
        &self,
        instance: InstanceHandle,
        start: u32,
        count: *mut u32,
        values: *mut *mut c_void,
    ) -> HRESULT;
    pub fn AddChild(&self, parent: InstanceHandle, child: InstanceHandle, index: u32) -> HRESULT;
    pub fn RemoveChild(&self, parent: InstanceHandle, index: u32) -> HRESULT;
    pub fn ClearChildren(&self, parent: InstanceHandle) -> HRESULT;
}

#[interface("130F5136-EC43-4F61-89C7-9801A36D2E95")]
pub unsafe trait IVisualTreeService2: IVisualTreeService {
    pub fn GetPropertyIndex(&self, object: InstanceHandle, name: PCWSTR, index: *mut u32) -> HRESULT;
    pub fn GetProperty(&self, object: InstanceHandle, index: u32, value: *mut InstanceHandle) -> HRESULT;
    pub fn ReplaceResource(&self, dict: InstanceHandle, key: InstanceHandle, value: InstanceHandle) -> HRESULT;
    pub fn RenderTargetBitmap(
        &self,
        handle: InstanceHandle,
        options: i32,
        max_w: u32,
        max_h: u32,
        bitmap: *mut *mut c_void,
    ) -> HRESULT;
}

#[interface("18C9E2B6-3F43-4116-9F2B-FF935D7770D2")]
pub unsafe trait IXamlDiagnostics: IUnknown {
    pub fn GetDispatcher(&self, dispatcher: *mut *mut c_void) -> HRESULT;
    pub fn GetUiLayer(&self, layer: *mut *mut c_void) -> HRESULT;
    pub fn GetApplication(&self, app: *mut *mut c_void) -> HRESULT;
    pub fn GetIInspectableFromHandle(&self, handle: InstanceHandle, out: *mut *mut c_void) -> HRESULT;
    pub fn GetHandleFromIInspectable(&self, inspectable: *mut c_void, handle: *mut InstanceHandle) -> HRESULT;
    pub fn HitTest(&self, rect: windows::Win32::Foundation::RECT, count: *mut u32, handles: *mut *mut InstanceHandle) -> HRESULT;
    pub fn RegisterInstance(&self, inspectable: *mut c_void, handle: *mut InstanceHandle) -> HRESULT;
    pub fn GetInitializationData(&self, data: *mut *mut u16) -> HRESULT;
}

/// Reads a BSTR/PWSTR owned by someone else into a String without freeing it.
pub fn bstr_to_string(p: RawBstr) -> String {
    if p.is_null() {
        return String::new();
    }
    unsafe {
        let mut len = 0usize;
        while *p.add(len) != 0 {
            len += 1;
        }
        String::from_utf16_lossy(std::slice::from_raw_parts(p, len))
    }
}
