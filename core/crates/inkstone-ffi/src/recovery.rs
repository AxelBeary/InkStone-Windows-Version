//! Immutable CPU snapshots allow compression and atomic file replacement off the UI thread.
use crate::{ffi_types::*, InkEngine};
use inkstone_engine::InkError;
use inkstone_io::{write_inkstone, PaintingDocument};
use std::os::raw::c_char;
use std::path::Path;

pub struct InkRecoverySnapshot(PaintingDocument);

/// # Safety
/// The engine handle must remain live for the duration of the call.
#[no_mangle]
pub unsafe extern "C" fn inkstone_engine_check_device(engine: *const InkEngine) -> InkStatus {
    ffi_guard(|| {
        let engine = engine
            .as_ref()
            .ok_or_else(|| InkError::NullPointer("engine".into()))?;
        engine.inner.lock().gpu.ctx.check_device()?;
        Ok(())
    })
}

/// # Safety
/// The engine must remain live. Each output must be aligned, writable and distinct.
/// Pass each returned non-null snapshot exactly once to `inkstone_doc_write_recovery`.
#[no_mangle]
pub unsafe extern "C" fn inkstone_doc_capture_recovery(
    engine: *const InkEngine,
    known_revision: u64,
    out_snapshot: *mut *mut InkRecoverySnapshot,
    out_revision: *mut u64,
) -> InkStatus {
    ffi_guard(|| {
        if engine.is_null() || out_snapshot.is_null() || out_revision.is_null() {
            return Err(InkError::NullPointer("engine or snapshot output".into()));
        }
        *out_snapshot = std::ptr::null_mut();
        *out_revision = known_revision;
        let eng = (*engine).inner.lock();
        if eng.doc.revision != known_revision && eng.can_checkpoint() {
            let snapshot = eng.to_io_document()?;
            *out_snapshot = Box::into_raw(Box::new(InkRecoverySnapshot(snapshot)));
            *out_revision = eng.doc.revision;
        }
        Ok(())
    })
}

/// # Safety
/// Transfer ownership of a snapshot returned by `inkstone_doc_capture_recovery`.
/// It is consumed even on error. The path must be NUL-terminated UTF-8.
#[no_mangle]
pub unsafe extern "C" fn inkstone_doc_write_recovery(
    snapshot: *mut InkRecoverySnapshot,
    utf8_path: *const c_char,
) -> InkStatus {
    ffi_guard(|| {
        if snapshot.is_null() {
            return Err(InkError::NullPointer("snapshot".into()));
        }
        let snapshot = Box::from_raw(snapshot);
        let path = cstr_to_str(utf8_path, "utf8_path")?;
        write_inkstone(&snapshot.0, Path::new(path))?;
        Ok(())
    })
}

/// # Safety
/// The engine must remain live and the path must reference a NUL-terminated UTF-8 string.
#[no_mangle]
pub unsafe extern "C" fn inkstone_doc_restore_recovery(
    engine: *mut InkEngine,
    utf8_path: *const c_char,
) -> InkStatus {
    ffi_guard(|| {
        let engine = engine
            .as_ref()
            .ok_or_else(|| InkError::NullPointer("engine".into()))?;
        let path = cstr_to_str(utf8_path, "utf8_path")?;
        let mut eng = engine.inner.lock();
        eng.open_inkstone(Path::new(path))?;
        eng.saved_revision = eng.doc.revision.wrapping_sub(1);
        Ok(())
    })
}
