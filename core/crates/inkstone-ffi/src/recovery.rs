//! Immutable CoW GPU snapshots allow batched readback, cover rendering, LZFSE compression,
//! and atomic file replacement completely off the interactive engine lock and UI thread.
use crate::{ffi_types::*, InkEngine};
use inkstone_engine::{
    painting_to_io_document, D3D12Engine, D3D12GpuBackend, Engine, InkError, Painting,
};
use inkstone_gpu::GpuTexture;
use inkstone_io::{encode_png_bytes, write_inkstone, PaintingDocument};
use std::os::raw::c_char;
use std::path::Path;
use std::sync::Arc;

pub struct InkRecoverySnapshot {
    pub(crate) gpu: Arc<D3D12GpuBackend>,
    pub(crate) doc: Painting<Arc<GpuTexture>>,
    pub(crate) revision: u64,
}

impl InkRecoverySnapshot {
    pub(crate) fn from_engine_committed(eng: &mut D3D12Engine) -> Result<Self, InkError> {
        eng.end_stroke()?;
        if eng.floating.is_some() {
            eng.apply_transform()?;
        }
        Ok(Self {
            gpu: eng.gpu.clone(),
            doc: eng.doc.clone(),
            revision: eng.doc.revision,
        })
    }

    pub(crate) fn into_io_document(&self) -> Result<PaintingDocument, InkError> {
        painting_to_io_document(self.gpu.as_ref(), &self.doc)
    }

    pub(crate) fn into_io_document_and_cover(
        self,
        cover_max_side: u32,
    ) -> Result<(PaintingDocument, Option<Vec<u8>>), InkError> {
        let io_doc = painting_to_io_document(self.gpu.as_ref(), &self.doc)?;
        let (rgba, width, height) =
            Engine::render_painting_preview(self.gpu, self.doc, cover_max_side)?;
        let cover = encode_png_bytes(&rgba, width, height, 144).ok();
        Ok((io_doc, cover))
    }
}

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
/// Pass each returned non-null snapshot exactly once to `inkstone_doc_write_recovery`,
/// `inkstone_library_save_snapshot`, or `inkstone_doc_snapshot_free`.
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
            let revision = eng.doc.revision;
            let snapshot = InkRecoverySnapshot {
                gpu: eng.gpu.clone(),
                doc: eng.doc.clone(),
                revision,
            };
            *out_snapshot = Box::into_raw(Box::new(snapshot));
            *out_revision = revision;
        }
        Ok(())
    })
}

/// # Safety
/// The engine must remain live. Each output must be aligned, writable and distinct.
/// Commits any active stroke or floating transform and captures an immutable CoW snapshot
/// for off-lock persistence. Pass the returned snapshot exactly once to
/// `inkstone_doc_write_recovery`, `inkstone_library_save_snapshot`, or `inkstone_doc_snapshot_free`.
#[no_mangle]
pub unsafe extern "C" fn inkstone_doc_capture_save_snapshot(
    engine: *mut InkEngine,
    out_snapshot: *mut *mut InkRecoverySnapshot,
    out_revision: *mut u64,
) -> InkStatus {
    ffi_guard(|| {
        if engine.is_null() || out_snapshot.is_null() || out_revision.is_null() {
            return Err(InkError::NullPointer("engine or snapshot output".into()));
        }
        *out_snapshot = std::ptr::null_mut();
        *out_revision = 0;
        let mut eng = (*engine).inner.lock();
        let snapshot = InkRecoverySnapshot::from_engine_committed(&mut eng)?;
        let revision = snapshot.revision;
        *out_snapshot = Box::into_raw(Box::new(snapshot));
        *out_revision = revision;
        Ok(())
    })
}

/// # Safety
/// Frees an unconsumed snapshot handle (NULL is a no-op). Do not call after transferring
/// ownership to `inkstone_doc_write_recovery` or `inkstone_library_save_snapshot`.
#[no_mangle]
pub unsafe extern "C" fn inkstone_doc_snapshot_free(snapshot: *mut InkRecoverySnapshot) {
    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        if !snapshot.is_null() {
            drop(Box::from_raw(snapshot));
        }
    }));
}

/// # Safety
/// Transfer ownership of a snapshot returned by `inkstone_doc_capture_recovery` or
/// `inkstone_doc_capture_save_snapshot`. It is consumed even on error.
/// The path must be NUL-terminated UTF-8.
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
        let io_doc = snapshot.into_io_document()?;
        write_inkstone(&io_doc, Path::new(path))?;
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
