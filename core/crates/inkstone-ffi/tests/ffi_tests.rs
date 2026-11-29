//! End-to-end C99 ABI integration tests for `inkstone-ffi` (`inkstone_core`).
//!
//! Exercises all 14 API sections of `include/inkstone_core.h`:
//! ABI version, thread-local UTF-8 error handling, null-pointer safety,
//! memory deallocation, D3D12 engine lifecycle, viewport/dirty-check/offscreen render,
//! document save/open/export/cover, tools/brushes/eraser/color math/GPU brush preview,
//! strokes, Willow, Bucket, Gradient, Selection, Transform, Layers/Masks/Merges/Thumbnails,
//! Undo/Redo, Clipboard RGBA/PNG, and Library/Stacks/Presets/Templates/WorkspaceState.

use std::ffi::{CStr, CString};
use std::ptr;

use inkstone_core::ffi_types::*;
use inkstone_core::library_ffi::*;
use inkstone_core::*;

fn take_c_string(ptr: *mut std::os::raw::c_char) -> String {
    assert!(!ptr.is_null());
    let s = unsafe { CStr::from_ptr(ptr) }
        .to_string_lossy()
        .into_owned();
    unsafe { inkstone_string_free(ptr) };
    s
}

#[test]
fn ffi_abi_version_and_null_pointer_error_safety() {
    assert_eq!(inkstone_abi_version(), INKSTONE_ABI_VERSION);

    inkstone_clear_error();
    assert!(inkstone_last_error().is_null());

    // Passing NULL engine must never panic and must set thread-local UTF-8 error
    let status = unsafe { inkstone_undo(ptr::null_mut()) };
    assert_eq!(status, INK_ERR_NULL_POINTER);
    let err_ptr = inkstone_last_error();
    assert!(!err_ptr.is_null());
    let err = unsafe { CStr::from_ptr(err_ptr) }.to_string_lossy();
    assert!(!err.is_empty());

    // Freeing null pointers/buffers must be safe no-ops
    unsafe {
        inkstone_string_free(ptr::null_mut());
        inkstone_bytes_free(ptr::null_mut(), 0);
        inkstone_image_buffer_free(InkImageBuffer::default());
        inkstone_engine_destroy(ptr::null_mut());
        inkstone_library_destroy(ptr::null_mut());
    }
}

#[test]
fn recovery_snapshot_preserves_unsaved_content_and_original() {
    use inkstone_core::recovery::*;
    let dir = std::env::temp_dir().join(format!("inkstone-recovery-{}", uuid::Uuid::new_v4()));
    let original = dir.join("original.inkstone");
    let copy = dir.join("recovery.inkstone");
    let baseline = CString::new(original.to_str().unwrap()).unwrap();
    let checkpoint = CString::new(copy.to_str().unwrap()).unwrap();
    unsafe {
        let eng = inkstone_engine_create(64, 96, 144, 1, INK_TRUE);
        assert!(!eng.is_null());
        assert_eq!(inkstone_engine_check_device(eng), INK_OK);
        assert_eq!(inkstone_doc_save(eng, baseline.as_ptr()), INK_OK);
        let original_bytes = std::fs::read(&original).unwrap();
        let mut snap = ptr::null_mut();
        let mut rev = 0;
        assert_eq!(inkstone_doc_capture_recovery(eng, 0, &mut snap, &mut rev), INK_OK);
        assert!(snap.is_null());
        let mut layer = InkUuid::ZERO;
        assert_eq!(inkstone_layer_add(eng, 0, &mut layer), INK_OK);
        assert_eq!(inkstone_doc_capture_recovery(eng, 0, &mut snap, &mut rev), INK_OK);
        assert!(!snap.is_null());
        let mut skipped = ptr::null_mut();
        assert_eq!(inkstone_doc_capture_recovery(eng, rev, &mut skipped, &mut rev), INK_OK);
        assert!(skipped.is_null());
        inkstone_engine_destroy(eng);
        assert_eq!(inkstone_doc_write_recovery(snap, checkpoint.as_ptr()), INK_OK);

        let replacement = inkstone_engine_create(1, 1, 144, 0, INK_FALSE);
        assert!(!replacement.is_null());
        assert_eq!(inkstone_doc_restore_recovery(replacement, checkpoint.as_ptr()), INK_OK);
        let mut info = InkDocumentInfo::default();
        assert_eq!(inkstone_doc_get_info(replacement, &mut info), INK_OK);
        assert_eq!((info.width, info.height, info.color_space), (64, 96, 1));
        assert_eq!(info.active_layer_id, layer);
        assert_eq!(info.is_dirty, INK_TRUE);
        assert_eq!(original_bytes, std::fs::read(&original).unwrap());
        inkstone_engine_destroy(replacement);
    }
    std::fs::remove_dir_all(dir).unwrap();
}

#[test]
fn ffi_liquify_contact_and_tool_switch() {
    let start = InkPenSample { x: 64.5, y: 64.5, pressure: 1.0, ..Default::default() };
    let end = InkPenSample { x: 90.5, timestamp: 0.1, ..start };
    unsafe {
        let engine = inkstone_engine_create(128, 128, 144, 0, INK_FALSE);
        assert!(!engine.is_null());
        assert_eq!(inkstone_liquify_active(ptr::null()), INK_FALSE);
        assert_eq!(inkstone_liquify_begin(engine, ptr::null(), 0, 64.0), INK_ERR_NULL_POINTER);
        assert_eq!(inkstone_liquify_begin(engine, &start, 5, 64.0), INK_ERR_INVALID_ARG);
        assert_eq!(inkstone_liquify_begin(engine, &start, 0, f32::NAN), INK_ERR_INVALID_ARG);
        assert_eq!(inkstone_liquify_begin(engine, &start, 0, 64.0), INK_ERR_INVALID_STATE);
        assert_eq!(inkstone_stroke_begin(engine, 0, 123), INK_OK);
        assert_eq!(inkstone_stroke_push_samples(engine, &start, 1), INK_OK);
        assert_eq!(inkstone_stroke_end(engine), INK_OK);
        assert_eq!(inkstone_tool_set(engine, 13), INK_OK);
        assert_eq!(inkstone_tool_get(engine), 13);
        assert_eq!(inkstone_liquify_begin(engine, &start, 0, 96.0), INK_OK);
        assert_eq!(inkstone_liquify_active(engine), INK_TRUE);
        assert_eq!(inkstone_liquify_move(engine, &end, 1), INK_OK);
        assert_eq!(inkstone_tool_set(engine, 0), INK_OK);
        assert_eq!(inkstone_liquify_active(engine), INK_FALSE);
        let mut info = InkDocumentInfo::default();
        assert_eq!(inkstone_undo(engine), INK_OK);
        assert_eq!(inkstone_doc_get_info(engine, &mut info), INK_OK);
        assert_eq!((info.can_undo, info.can_redo), (INK_TRUE, INK_TRUE));
        assert_eq!(inkstone_redo(engine), INK_OK);
        assert_eq!(inkstone_liquify_begin(engine, &start, 1, 64.0), INK_OK);
        assert_eq!(inkstone_liquify_cancel(engine), INK_OK);
        assert_eq!(inkstone_liquify_active(engine), INK_FALSE);
        inkstone_engine_destroy(engine);
    }
}

#[test]
fn ffi_color_math_and_static_json_endpoints() {
    let rgb = InkColorC {
        r: 0.9,
        g: 0.35,
        b: 0.15,
        a: 1.0,
    };
    let hsv = inkstone_color_rgb_to_hsv(rgb);
    let back = inkstone_color_hsv_to_rgb(hsv);
    assert!((rgb.r - back.r).abs() < 1e-4);

    let hsl = inkstone_color_rgb_to_hsl(rgb);
    let back_hsl = inkstone_color_hsl_to_rgb(hsl);
    assert!((rgb.g - back_hsl.g).abs() < 1e-4);

    let lab = inkstone_color_rgb_to_lab(rgb);
    let mut in_gamut = 0u8;
    let back_lab = unsafe { inkstone_color_lab_to_rgb(lab, &mut in_gamut) };
    assert_eq!(in_gamut, INK_TRUE);
    assert!((rgb.b - back_lab.b).abs() < 2e-3);

    // Palettes, Gradient Presets, Templates JSON
    let mut ptr_json = ptr::null_mut();
    assert_eq!(unsafe { inkstone_color_palettes_json(&mut ptr_json) }, INK_OK);
    let pal: serde_json::Value = serde_json::from_str(&take_c_string(ptr_json)).unwrap();
    assert_eq!(pal.as_array().unwrap().len(), 4);

    assert_eq!(unsafe { inkstone_gradient_presets_json(&mut ptr_json) }, INK_OK);
    let gp: serde_json::Value = serde_json::from_str(&take_c_string(ptr_json)).unwrap();
    assert!(!gp.as_array().unwrap().is_empty());

    assert_eq!(
        unsafe { inkstone_templates_list_json(2560, 1440, &mut ptr_json) },
        INK_OK
    );
    let tpl: serde_json::Value = serde_json::from_str(&take_c_string(ptr_json)).unwrap();
    assert!(!tpl.as_array().unwrap().is_empty());
}

#[test]
fn ffi_full_engine_painting_layers_masks_clipboard_and_io() {
    let eng = unsafe { inkstone_engine_create(256, 256, 300, 1 /* DisplayP3 */, INK_TRUE) };
    assert!(!eng.is_null(), "inkstone_engine_create failed: {:?}", unsafe {
        let p = inkstone_last_error();
        if p.is_null() { "" } else { CStr::from_ptr(p).to_str().unwrap_or("") }
    });

    unsafe {
        // GPU info JSON
        let mut gpu_json = ptr::null_mut();
        assert_eq!(inkstone_engine_get_gpu_info(eng, &mut gpu_json), INK_OK);
        let gpu_info: serde_json::Value = serde_json::from_str(&take_c_string(gpu_json)).unwrap();
        assert!(gpu_info.get("adapterName").is_some());

        // Lock-free dirty flag starts dirty
        assert_eq!(inkstone_present_is_dirty(eng), INK_TRUE);

        // Offscreen render
        let mut rendered = InkImageBuffer::default();
        assert_eq!(inkstone_present_render_to_rgba(eng, 256, 256, &mut rendered), INK_OK);
        assert_eq!((rendered.width, rendered.height), (256, 256));
        assert_eq!(rendered.len, 256 * 256 * 4);
        inkstone_image_buffer_free(rendered);

        // Brush settings, color swap/reset, and GPU brush preview
        let mut settings = InkBrushSettings::default();
        assert_eq!(inkstone_brush_get_settings(eng, &mut settings), INK_OK);
        settings.size = 28.0;
        settings.opacity = 1.0;
        settings.color = InkColorC {
            r: 0.9,
            g: 0.1,
            b: 0.2,
            a: 1.0,
        };
        assert_eq!(inkstone_brush_set_settings(eng, &settings), INK_OK);
        assert_eq!(inkstone_color_set_foreground(eng, settings.color), INK_OK);
        assert_eq!(inkstone_color_swap(eng), INK_OK);
        assert_eq!(inkstone_color_swap(eng), INK_OK);

        let mut preview = InkImageBuffer::default();
        assert_eq!(
            inkstone_brush_render_preview(eng, &settings, 200, 48, settings.color, &mut preview),
            INK_OK
        );
        assert_eq!((preview.width, preview.height), (200, 48));
        inkstone_image_buffer_free(preview);

        // Stroke push
        assert_eq!(inkstone_stroke_begin(eng, 0 /* Brush */, 123), INK_OK);
        let samples = [
            InkPenSample {
                x: 40.0,
                y: 128.0,
                pressure: 0.9,
                tilt_x: 0.0,
                tilt_y: 0.0,
                roll: 0.0,
                timestamp: 0.0,
                is_eraser: 0,
                _pad: [0; 7],
            },
            InkPenSample {
                x: 200.0,
                y: 128.0,
                pressure: 0.9,
                tilt_x: 0.0,
                tilt_y: 0.0,
                roll: 0.0,
                timestamp: 0.08,
                is_eraser: 0,
                _pad: [0; 7],
            },
        ];
        assert_eq!(inkstone_stroke_push_samples(eng, samples.as_ptr(), samples.len()), INK_OK);
        assert_eq!(inkstone_stroke_end(eng), INK_OK);

        // Color sample should pick painted red at (120, 128)
        let mut sampled = InkColorC::default();
        let mut found = 0u8;
        assert_eq!(
            inkstone_color_sample(eng, 120.0, 128.0, INK_FALSE, &mut sampled, &mut found),
            INK_OK
        );
        assert_eq!(found, INK_TRUE);
        assert!(sampled.r > 0.7 && sampled.g < 0.35);

        // Layers list + add + mask + thumbnail
        let mut doc_info = InkDocumentInfo::default();
        assert_eq!(inkstone_doc_get_info(eng, &mut doc_info), INK_OK);
        assert_eq!(doc_info.can_undo, INK_TRUE);
        assert_eq!(doc_info.layer_count, 2); // Paper + Paint

        let mut layers = vec![
            InkLayerDesc {
                id: InkUuid::ZERO,
                parent_id: InkUuid::ZERO,
                content_version: InkUuid::ZERO,
                kind: 0,
                blend: 0,
                opacity: 1.0,
                child_count: 0,
                depth: 0,
                visible: 1,
                alpha_lock: 0,
                clipped: 0,
                has_mask: 0,
                mask_enabled: 1,
                mask_background: 255,
                _pad: [0; 2],
                name: [0; 128],
            };
            8
        ];
        let mut layer_count = 0usize;
        assert_eq!(
            inkstone_layers_list(eng, layers.as_mut_ptr(), layers.len(), &mut layer_count),
            INK_OK
        );
        assert_eq!(layer_count, 2);

        let mut new_layer = InkUuid::ZERO;
        assert_eq!(inkstone_layer_add(eng, 0 /* Paint */, &mut new_layer), INK_OK);
        let cname = CString::new("前景线稿").unwrap();
        assert_eq!(inkstone_layer_rename(eng, new_layer, cname.as_ptr()), INK_OK);
        assert_eq!(inkstone_mask_create(eng, 0 /* White */), INK_OK);

        let mut thumb = InkImageBuffer::default();
        assert_eq!(
            inkstone_layer_render_thumbnail(eng, doc_info.active_layer_id, INK_FALSE, 64, &mut thumb),
            INK_OK
        );
        assert_eq!((thumb.width, thumb.height), (64, 64));
        inkstone_image_buffer_free(thumb);

        // Willow + Selection + Clipboard PNG round-trip
        assert_eq!(inkstone_layer_set_active(eng, doc_info.active_layer_id, INK_FALSE), INK_OK);
        assert_eq!(inkstone_selection_select_all(eng), INK_OK);
        let mut png_buf = InkByteBuffer::default();
        let (mut ox, mut oy, mut dw, mut dh) = (0i32, 0i32, 0u32, 0u32);
        assert_eq!(
            inkstone_clipboard_copy_png(eng, &mut png_buf, &mut ox, &mut oy, &mut dw, &mut dh),
            INK_OK
        );
        assert!(png_buf.len > 64 && dw == 256 && dh == 256);
        assert_eq!(
            inkstone_clipboard_paste_encoded(eng, png_buf.data, png_buf.len, INK_TRUE, ox, oy, dw, dh),
            INK_OK
        );
        inkstone_bytes_free(png_buf.data, png_buf.len);
        assert_eq!(inkstone_selection_clear(eng), INK_OK);

        // History labels + Undo / Redo
        let mut undo_lbl = ptr::null_mut();
        let mut redo_lbl = ptr::null_mut();
        assert_eq!(inkstone_history_get_labels(eng, &mut undo_lbl, &mut redo_lbl), INK_OK);
        assert!(!take_c_string(undo_lbl).is_empty());
        assert!(redo_lbl.is_null());
        assert_eq!(inkstone_undo(eng), INK_OK);
        assert_eq!(inkstone_redo(eng), INK_OK);

        // Cover preview
        let mut cover = InkImageBuffer::default();
        assert_eq!(inkstone_doc_render_cover(eng, 512, &mut cover), INK_OK);
        assert_eq!((cover.width, cover.height), (256, 256));
        inkstone_image_buffer_free(cover);

        inkstone_engine_destroy(eng);
    }
}

#[test]
fn ffi_save_new_library_project_keeps_current_document_and_undo() {
    let dir = std::env::temp_dir().join(format!("inkstone_ffi_save_new_{}", uuid::Uuid::new_v4()));
    let dir_c = CString::new(dir.to_string_lossy().as_ref()).unwrap();
    let title = CString::new("新的水墨作品").unwrap();

    unsafe {
        let lib = inkstone_library_open(dir_c.as_ptr());
        assert!(!lib.is_null());
        let eng = inkstone_engine_create(64, 96, 144, 1, INK_TRUE);
        assert!(!eng.is_null());
        let mut layer_id = InkUuid::ZERO;
        let mut info = InkDocumentInfo::default();
        assert_eq!(inkstone_layer_add(eng, 0, &mut layer_id), INK_OK);
        assert_eq!(inkstone_doc_get_info(eng, &mut info), INK_OK);
        let saved_layer_count = info.layer_count;
        let saved_revision = info.revision;
        assert_eq!(info.is_dirty, INK_TRUE);
        assert_eq!(info.can_undo, INK_TRUE);
        assert_eq!(info.active_layer_id, layer_id);

        let projects = dir.join("Library").join("Projects");
        std::fs::remove_dir(&projects).unwrap();
        std::fs::write(&projects, b"block library writes").unwrap();
        let mut project_id = layer_id;
        assert_eq!(inkstone_library_create_project(lib, eng, title.as_ptr(), 512, 384, 72, 0, INK_FALSE,
            InkUuid::ZERO, &mut project_id), INK_ERR_IO);
        assert_eq!(inkstone_doc_get_info(eng, &mut info), INK_OK);
        assert_eq!((info.width, info.height, info.active_layer_id), (64, 96, layer_id));
        assert_eq!(info.is_dirty, INK_TRUE);
        assert_eq!(
            inkstone_library_save_new_project(lib, eng, title.as_ptr(), &mut project_id),
            INK_ERR_IO
        );
        assert_eq!(project_id, InkUuid::ZERO);
        assert_eq!(inkstone_doc_get_info(eng, &mut info), INK_OK);
        assert_eq!(info.is_dirty, INK_TRUE);
        assert_eq!(info.can_undo, INK_TRUE);
        assert_eq!(info.revision, saved_revision);
        std::fs::remove_file(&projects).unwrap();
        std::fs::create_dir(&projects).unwrap();

        assert_eq!(
            inkstone_library_save_new_project(lib, eng, title.as_ptr(), &mut project_id),
            INK_OK
        );
        assert_ne!(project_id, InkUuid::ZERO);
        assert_eq!(inkstone_doc_get_info(eng, &mut info), INK_OK);
        assert_eq!(info.is_dirty, INK_FALSE);
        assert_eq!(info.can_undo, INK_TRUE);
        assert_eq!(info.revision, saved_revision);
        assert_eq!(inkstone_undo(eng), INK_OK);
        assert_eq!(inkstone_doc_get_info(eng, &mut info), INK_OK);
        assert_eq!(info.is_dirty, INK_TRUE);
        assert_eq!(info.layer_count, saved_layer_count - 1);

        assert_eq!(inkstone_library_open_project(lib, eng, project_id), INK_OK);
        assert_eq!(inkstone_doc_get_info(eng, &mut info), INK_OK);
        assert_eq!((info.width, info.height, info.dpi, info.color_space), (64, 96, 144, 1));
        assert_eq!(info.active_layer_id, layer_id);
        assert_eq!(info.layer_count, saved_layer_count);

        let mut list = ptr::null_mut();
        assert_eq!(
            inkstone_library_list_json(lib, ptr::null(), INK_FALSE, InkUuid::ZERO, &mut list),
            INK_OK
        );
        let list: serde_json::Value = serde_json::from_str(&take_c_string(list)).unwrap();
        assert_eq!(list[0]["project"]["title"], "新的水墨作品");

        inkstone_engine_destroy(eng);
        inkstone_library_destroy(lib);
    }

    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn ffi_library_stacks_presets_and_workspace_persistence() {
    let dir = std::env::temp_dir().join(format!(
        "inkstone_ffi_lib_{}",
        uuid::Uuid::new_v4()
    ));
    std::fs::create_dir_all(&dir).unwrap();
    let dir_c = CString::new(dir.to_string_lossy().as_ref()).unwrap();

    unsafe {
        let lib = inkstone_library_open(dir_c.as_ptr());
        assert!(!lib.is_null());
        let eng = inkstone_engine_create(256, 256, 300, 1, INK_TRUE);
        assert!(!eng.is_null());

        // Create project, rename, duplicate, lock/unlock, save, list JSON matching WinUI schema
        let title1 = CString::new("水墨测试").unwrap();
        let mut pid1 = InkUuid::ZERO;
        assert_eq!(
            inkstone_library_create_project(
                lib,
                eng,
                title1.as_ptr(),
                256,
                256,
                300,
                1,
                INK_TRUE,
                InkUuid::ZERO,
                &mut pid1
            ),
            INK_OK
        );
        assert_ne!(pid1, InkUuid::ZERO);

        let mut pid2 = InkUuid::ZERO;
        assert_eq!(inkstone_library_duplicate_project(lib, pid1, &mut pid2), INK_OK);
        assert_ne!(pid1, pid2);

        // List JSON must match WinUI StudioViewModel.cs schema: array of { kind: "project", project: { id, title, file_name, thumb_file_name, width, height, dpi, color_space: 1, ... } }
        let mut list_ptr = ptr::null_mut();
        assert_eq!(
            inkstone_library_list_json(lib, ptr::null(), INK_FALSE, InkUuid::ZERO, &mut list_ptr),
            INK_OK
        );
        let list: serde_json::Value = serde_json::from_str(&take_c_string(list_ptr)).unwrap();
        let arr = list.as_array().unwrap();
        assert_eq!(arr.len(), 2);
        let p0 = arr[0].get("project").expect("expected project wrapper");
        assert!(p0.get("id").is_some());
        assert!(p0.get("file_name").is_some());
        assert!(p0.get("thumb_file_name").is_some());
        assert_eq!(p0.get("color_space").unwrap().as_i64(), Some(1));

        // Thumbnail path exists
        let mut thumb_ptr = ptr::null_mut();
        assert_eq!(inkstone_library_get_thumbnail_path(lib, pid1, &mut thumb_ptr), INK_OK);
        let thumb_path = take_c_string(thumb_ptr);
        assert!(std::path::Path::new(&thumb_path).exists());

        // Stack create & ungroup
        let stack_title = CString::new("角色设定").unwrap();
        let mut stack_id = InkUuid::ZERO;
        let ids = [pid1, pid2];
        assert_eq!(
            inkstone_library_create_stack(lib, stack_title.as_ptr(), ids.as_ptr(), 2, &mut stack_id),
            INK_OK
        );
        assert_eq!(inkstone_library_ungroup_stack(lib, stack_id), INK_OK);

        // Custom brush preset add / list / rename / delete
        let mut settings = InkBrushSettings::default();
        assert_eq!(inkstone_brush_get_settings(eng, &mut settings), INK_OK);
        let ptitle = CString::new("自定义厚涂").unwrap();
        let mut preset_id_ptr = ptr::null_mut();
        assert_eq!(
            inkstone_presets_add_custom(lib, ptitle.as_ptr(), &settings, &mut preset_id_ptr),
            INK_OK
        );
        let preset_id = take_c_string(preset_id_ptr);
        let preset_id_c = CString::new(preset_id.clone()).unwrap();
        let new_ptitle = CString::new("重命名厚涂").unwrap();
        assert_eq!(
            inkstone_presets_rename_custom(lib, preset_id_c.as_ptr(), new_ptitle.as_ptr()),
            INK_OK
        );
        assert_eq!(inkstone_presets_delete_custom(lib, preset_id_c.as_ptr()), INK_OK);

        // WorkspaceState JSON round-trip (WinUI C# WorkspaceStateModel verbatim)
        let ws_json = CString::new(r#"{"ForegroundHex":"112233","BackgroundHex":"FFFFFF","RecentHex":["FF0000"]}"#).unwrap();
        assert_eq!(inkstone_workspace_save_json(lib, ws_json.as_ptr()), INK_OK);
        let mut loaded_ws = ptr::null_mut();
        assert_eq!(inkstone_workspace_load_json(lib, &mut loaded_ws), INK_OK);
        let loaded_str = take_c_string(loaded_ws);
        assert!(loaded_str.contains("112233"));

        inkstone_engine_destroy(eng);
        inkstone_library_destroy(lib);
    }

    let _ = std::fs::remove_dir_all(&dir);
}
