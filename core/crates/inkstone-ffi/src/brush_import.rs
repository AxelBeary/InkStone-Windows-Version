//! Two-phase import keeps parsing and decompression off the drawing session lock.
use crate::{alloc_c_string, cstr_to_str, ffi_guard, InkLibrary, InkStatus};
use inkstone_engine::InkError;
use inkstone_io::brush_import::{read_brush_files, BrushImport};
use std::{os::raw::c_char, path::PathBuf, ptr};

pub struct InkBrushImport(BrushImport);

/// # Safety
/// Supply a NUL-terminated UTF-8 JSON string and two distinct writable output slots.
/// On success the caller owns both outputs, releasing the batch with
/// `inkstone_presets_free_import` and the report with `inkstone_string_free`.
#[no_mangle]
pub unsafe extern "C" fn inkstone_presets_read_files(
    paths_json: *const c_char,
    out_batch: *mut *mut InkBrushImport,
    out_report: *mut *mut c_char,
) -> InkStatus {
    ffi_guard(|| {
        if out_batch.is_null() || out_report.is_null() {
            return Err(InkError::NullPointer("out_batch/out_report".into()));
        }
        *out_batch = ptr::null_mut();
        *out_report = ptr::null_mut();
        let json = cstr_to_str(paths_json, "paths_json")?;
        if json.len() > (4 << 20) {
            return Err(InkError::InvalidArg("文件路径列表过大".into()));
        }
        let paths: Vec<PathBuf> = serde_json::from_str(json)?;
        let batch = read_brush_files(&paths)?;
        *out_report = alloc_c_string(serde_json::to_string(&batch.report)?);
        *out_batch = Box::into_raw(Box::new(InkBrushImport(batch)));
        Ok(())
    })
}

/// # Safety
/// Both handles must be live. The caller must have exclusive access to the batch
/// and prevent destruction of the library during this call. Ownership is retained.
#[no_mangle]
pub unsafe extern "C" fn inkstone_presets_commit_import(
    lib: *mut InkLibrary,
    batch: *mut InkBrushImport,
) -> InkStatus {
    ffi_guard(|| {
        if lib.is_null() || batch.is_null() {
            return Err(InkError::NullPointer("lib/batch".into()));
        }
        let batch = &mut (*batch).0;
        (*lib).lib.append_custom_presets(&batch.presets)?;
        batch.presets.clear();
        Ok(())
    })
}

/// # Safety
/// Pass null or a live handle returned by `inkstone_presets_read_files`.
/// This consumes the handle, which must have no concurrent users.
#[no_mangle]
pub unsafe extern "C" fn inkstone_presets_free_import(batch: *mut InkBrushImport) {
    if !batch.is_null() {
        drop(Box::from_raw(batch));
    }
}
