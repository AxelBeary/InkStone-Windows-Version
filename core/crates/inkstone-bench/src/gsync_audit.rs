//! G-Sync / VRR Anti-Flicker Code Audit across `inkstone-gpu` and `InkStone.App`.
//!
//! Verifies all mandatory requirements from `docs/ARCHITECTURE.md` Section 2:
//! - ZERO `ALLOW_TEARING` (`DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING`, `DXGI_PRESENT_ALLOW_TEARING`)
//! - `CreateSwapChainForComposition`
//! - `DXGI_ALPHA_MODE_PREMULTIPLIED`
//! - `FRAME_LATENCY_WAITABLE_OBJECT`
//! - `SetMaximumFrameLatency(1)`
//! - `Present1(1, ...)` dirty-only presentation
//! - Fence-synchronized resize (`ResizeBuffers`)
//! - `CompositionTarget.Rendering` + dirty check in `CanvasControl`

use std::fs;
use std::path::{Path, PathBuf};

/// Results of auditing the G-Sync / VRR presentation contract in source code.
#[derive(Debug, Clone)]
pub struct GSyncAuditReport {
    pub files_scanned: Vec<PathBuf>,
    pub findings: Vec<String>,
    pub passed: bool,
}

fn collect_source_files(dir: &Path, exts: &[&str], out: &mut Vec<PathBuf>) -> std::io::Result<()> {
    if !dir.exists() {
        return Ok(());
    }
    for entry in fs::read_dir(dir)? {
        let entry = entry?;
        let path = entry.path();
        if path.is_dir() {
            let name = path.file_name().and_then(|s| s.to_str()).unwrap_or("");
            if matches!(name, "bin" | "obj" | "target" | ".git") {
                continue;
            }
            collect_source_files(&path, exts, out)?;
        } else if let Some(ext) = path.extension().and_then(|s| s.to_str()) {
            if exts.iter().any(|e| e.eq_ignore_ascii_case(ext)) {
                out.push(path);
            }
        }
    }
    Ok(())
}

/// Runs the static G-Sync Anti-Flicker Code Audit against `repo_root`.
pub fn audit_gsync_contract(repo_root: &Path) -> Result<GSyncAuditReport, String> {
    let gpu_dir = repo_root.join("core").join("crates").join("inkstone-gpu").join("src");
    let engine_file = repo_root.join("core").join("crates").join("inkstone-engine").join("src").join("engine").join("mod.rs");
    let ffi_file = repo_root.join("core").join("crates").join("inkstone-ffi").join("src").join("lib.rs");
    let app_dir = repo_root.join("app").join("InkStone.App");

    if !gpu_dir.exists() {
        return Err(format!("Missing GPU source directory: {}", gpu_dir.display()));
    }
    if !app_dir.exists() {
        return Err(format!("Missing WinUI app directory: {}", app_dir.display()));
    }

    let mut gpu_files = Vec::new();
    collect_source_files(&gpu_dir, &["rs"], &mut gpu_files).map_err(|e| e.to_string())?;

    let mut app_files = Vec::new();
    collect_source_files(&app_dir, &["cs"], &mut app_files).map_err(|e| e.to_string())?;

    let mut gpu_corpus = String::new();
    for f in &gpu_files {
        let text = fs::read_to_string(f).map_err(|e| format!("Failed reading {}: {e}", f.display()))?;
        gpu_corpus.push_str(&format!("\n// FILE: {}\n{}", f.display(), text));
    }

    let engine_corpus = fs::read_to_string(&engine_file)
        .map_err(|e| format!("Failed reading {}: {e}", engine_file.display()))?;
    let ffi_corpus = fs::read_to_string(&ffi_file)
        .map_err(|e| format!("Failed reading {}: {e}", ffi_file.display()))?;

    let mut canvas_corpus = String::new();
    let mut session_corpus = String::new();
    let mut app_corpus = String::new();
    for f in &app_files {
        let text = fs::read_to_string(f).map_err(|e| format!("Failed reading {}: {e}", f.display()))?;
        app_corpus.push_str(&format!("\n// FILE: {}\n{}", f.display(), text));
        let name = f.file_name().and_then(|s| s.to_str()).unwrap_or("");
        if name.contains("CanvasControl") {
            canvas_corpus.push_str(&format!("\n// FILE: {}\n{}", f.display(), text));
        }
        if name.contains("InkStoneSession") || name.contains("InkStoneNative") || name.contains("SwapChainPanelInterop") {
            session_corpus.push_str(&format!("\n// FILE: {}\n{}", f.display(), text));
        }
    }

    let mut findings = Vec::new();
    let mut passed = true;

    let mut add_result = |ok: bool, pass_msg: String, fail_msg: String| {
        if ok {
            findings.push(pass_msg);
        } else {
            passed = false;
            findings.push(fail_msg);
        }
    };

    // Forbidden tearing & uncapped present flags everywhere in GPU & App
    for (haystack, scope, token) in [
        (&gpu_corpus, "inkstone-gpu", "ALLOW_TEARING"),
        (&app_corpus, "InkStone.App", "ALLOW_TEARING"),
        (&gpu_corpus, "inkstone-gpu", "DXGI_PRESENT_ALLOW_TEARING"),
        (&gpu_corpus, "inkstone-gpu", "Present(0"),
        (&gpu_corpus, "inkstone-gpu", "Present1(0"),
    ] {
        add_result(
            !haystack.contains(token),
            format!("PASS [{scope}]: zero occurrences of `{token}`"),
            format!("FAIL [{scope}]: forbidden token `{token}` found"),
        );
    }

    // Required DXGI/D3D12 composition swapchain patterns & WinUI CanvasControl checks
    let required_checks: &[(&str, &str, &str, &[&str])] = &[
        (&gpu_corpus, "inkstone-gpu", "CreateSwapChainForComposition", &["CreateSwapChainForComposition"]),
        (&gpu_corpus, "inkstone-gpu", "DXGI_ALPHA_MODE_PREMULTIPLIED", &["DXGI_ALPHA_MODE_PREMULTIPLIED"]),
        (&gpu_corpus, "inkstone-gpu", "DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL", &["DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL"]),
        (&gpu_corpus, "inkstone-gpu", "DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT", &["FRAME_LATENCY_WAITABLE_OBJECT"]),
        (&gpu_corpus, "inkstone-gpu", "SetMaximumFrameLatency(1)", &["SetMaximumFrameLatency(1)"]),
        (&gpu_corpus, "inkstone-gpu", "Present1(1, 0, ...) VSync present", &["Present1(1", "DXGI_PRESENT(0)"]),
        (&gpu_corpus, "inkstone-gpu", "Fence-synchronized ResizeBuffers + SetMatrixTransform", &["ResizeBuffers", "SetMatrixTransform", "sync()"]),
        (&gpu_corpus, "inkstone-gpu", "Poll the frame latency event and backbuffer fence", &["WaitForSingleObjectEx", "latency.wait(0)", "WAIT_TIMEOUT", "is_fence_complete"]),
        (&canvas_corpus, "CanvasControl", "CompositionTarget.Rendering dirty-only guard", &["CompositionTarget.Rendering", "IsPresentDirty()", "RenderIfDirty()"]),
        (&canvas_corpus, "CanvasControl", "SwapChainPanel attach + resize handling", &["AttachPanel(", "ResizePresenter("]),
        (&session_corpus, "InkStoneSession/Native", "Native dirty-only present & resize FFI wiring", &["inkstone_present_attach_panel", "inkstone_present_resize", "inkstone_present_is_dirty", "inkstone_present_render_if_dirty"]),
        (&engine_corpus, "inkstone-engine", "resize_swap_chain immediate mark_canvas_dirty + present_if_dirty", &["pub fn resize_swap_chain", "mark_canvas_dirty()", "present_if_dirty()"]),
        (&ffi_corpus, "inkstone-ffi", "inkstone_present_resize + inkstone_present_render_if_dirty", &["inkstone_present_resize", "resize_swap_chain", "inkstone_present_render_if_dirty", "present_if_dirty"]),
    ];

    for (haystack, scope, desc, patterns) in required_checks {
        add_result(
            patterns.iter().all(|p| haystack.contains(p)),
            format!("PASS [{scope}]: {desc}"),
            format!("FAIL [{scope}]: missing {desc} (expected patterns: {:?})", patterns),
        );
    }

    let mut files_scanned = gpu_files;
    files_scanned.push(engine_file);
    files_scanned.push(ffi_file);
    files_scanned.extend(app_files);

    Ok(GSyncAuditReport {
        files_scanned,
        findings,
        passed,
    })
}
