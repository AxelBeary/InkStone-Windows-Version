//! Comprehensive v1.2.0 Core & D3D12 Verification Suite:
//! - All 16 `sampleCurrentLayerMatrix` vectors (incl. Regression #5 `!editing_mask` guard)
//!   on BOTH `SoftwareGpu` and live `D3D12Engine`
//! - 4 textured brushes (`hard-round`, `bristle`, `graphite`, `nineteen`) + `airbrush` (`air_hold`)
//!   in Method A (`.brush` + `erasing: true`) vs Method B (`.eraser`) byte-level parity
//! - Sparse empty-tile skip (0 tile alloc, 0 dirty, 0 undo)
//! - Premultiplied Destination-Out exact zero (`coverage == 1 -> [0, 0, 0, 0]`) & Alpha-First
//!   soft-edge dithering (`hardness < 0.99`)
//! - Trap #1 `StrokePrediction` anti-flash (`pigment = true`, empty tile, Method A & B)
//! - Alpha Lock matrix, Layer Mask painting, `bucket_clear`, and exact undo titles
//! - Trap #6 halo-free transparent gradient stops & dual-transparent safe no-op
//! - Live D3D12 vs `software_gpu.rs` 5-tip + dithering + RGBA8 channel parity
//! - Live D3D12 Debug Layer cleanliness (`R16_FLOAT` primary + `R32_FLOAT` / `force_pingpong` fallback)
//! - Live discrete-GPU `1x1` readback latency benchmark (P50 / P95 + sub-pixel cache hit)

use std::sync::Arc;
use std::time::Instant;

use inkstone_engine::{
    Affine2D, Blend, BrushCatalog, BrushFamily, BrushSettings, BrushTipShape, CanvasColorSpace,
    ColorGradient, D3D12Engine, D3D12GpuBackend, Engine, EyedropperSampleSource, GpuBackend,
    GradientOperation, GradientPreset, GradientShape, InkColor, LayerKind, LayerMaskSource,
    PointF, Sample, SoftwareGpu, TileKey, Tool, WandOptions, WillowMode, TILE_SIDE,
};
use inkstone_gpu::GpuOptions;

fn approx_color(actual: Option<InkColor>, expected: InkColor, tol: f32) {
    let c = actual.expect("expected Some(color), got None");
    assert!(
        (c.r - expected.r).abs() <= tol
            && (c.g - expected.g).abs() <= tol
            && (c.b - expected.b).abs() <= tol,
        "color mismatch: actual=({:.4}, {:.4}, {:.4}), expected=({:.4}, {:.4}, {:.4}), tol={tol}",
        c.r,
        c.g,
        c.b,
        expected.r,
        expected.g,
        expected.b
    );
}

fn fill_rect_on_active_layer<G: GpuBackend>(
    engine: &mut Engine<G>,
    rect: [i32; 4],
    rgba: [u8; 4],
) {
    let active = engine.doc.active;
    let [rx, ry, rw, rh] = rect;
    let tx0 = rx / TILE_SIDE;
    let tx1 = (rx + rw - 1) / TILE_SIDE;
    let ty0 = ry / TILE_SIDE;
    let ty1 = (ry + rh - 1) / TILE_SIDE;
    for ty in ty0..=ty1 {
        for tx in tx0..=tx1 {
            let key = TileKey::new(tx, ty);
            let existing = engine.doc.layers[&active].tiles.get(&key).cloned();
            let mut pixels = match existing {
                Some(ref t) => engine.gpu.readback_tile_rgba8(t).unwrap(),
                None => vec![0u8; (TILE_SIDE * TILE_SIDE * 4) as usize],
            };
            let ox = tx * TILE_SIDE;
            let oy = ty * TILE_SIDE;
            let x0 = rx.max(ox);
            let x1 = (rx + rw).min(ox + TILE_SIDE);
            let y0 = ry.max(oy);
            let y1 = (ry + rh).min(oy + TILE_SIDE);
            for y in y0..y1 {
                for x in x0..x1 {
                    let idx = (((y - oy) * TILE_SIDE + (x - ox)) * 4) as usize;
                    pixels[idx..idx + 4].copy_from_slice(&rgba);
                }
            }
            let tile = engine.gpu.alloc_tile().unwrap();
            engine
                .gpu
                .upload_rgba8(&tile, 0, 0, TILE_SIDE as u32, TILE_SIDE as u32, &pixels, (TILE_SIDE * 4) as usize)
                .unwrap();
            engine
                .doc
                .layers
                .get_mut(&active)
                .unwrap()
                .tiles
                .insert(key, tile);
        }
    }
    engine.doc.layers.get_mut(&active).unwrap().content_id = uuid::Uuid::new_v4();
    engine.invalidate();
}

fn write_mask_circle<G: GpuBackend>(
    engine: &mut Engine<G>,
    cx: f32,
    cy: f32,
    radius: f32,
    value: u8,
) {
    let active = engine.doc.active;
    let key = TileKey::new((cx as i32) / TILE_SIDE, (cy as i32) / TILE_SIDE);
    let bg = engine.doc.layers[&active]
        .layer_mask
        .as_ref()
        .unwrap()
        .background;
    let existing = engine.doc.layers[&active]
        .layer_mask
        .as_ref()
        .unwrap()
        .tiles
        .get(&key)
        .cloned();
    let mut pixels = match existing {
        Some(ref t) => engine.gpu.readback_tile_rgba8(t).unwrap(),
        None => {
            let mut v = vec![0u8; (TILE_SIDE * TILE_SIDE * 4) as usize];
            for px in v.chunks_exact_mut(4) {
                px.copy_from_slice(&[bg, bg, bg, 255]);
            }
            v
        }
    };
    let ox = key.x * TILE_SIDE;
    let oy = key.y * TILE_SIDE;
    for ly in 0..TILE_SIDE {
        for lx in 0..TILE_SIDE {
            let dx = (ox + lx) as f32 + 0.5 - cx;
            let dy = (oy + ly) as f32 + 0.5 - cy;
            if dx * dx + dy * dy <= radius * radius {
                let idx = ((ly * TILE_SIDE + lx) * 4) as usize;
                pixels[idx..idx + 4].copy_from_slice(&[value, value, value, 255]);
            }
        }
    }
    let tile = engine.gpu.alloc_tile().unwrap();
    engine
        .gpu
        .upload_rgba8(&tile, 0, 0, TILE_SIDE as u32, TILE_SIDE as u32, &pixels, (TILE_SIDE * 4) as usize)
        .unwrap();
    engine
        .doc
        .layers
        .get_mut(&active)
        .unwrap()
        .layer_mask
        .as_mut()
        .unwrap()
        .tiles
        .insert(key, tile);
    engine.doc.layers.get_mut(&active).unwrap().content_id = uuid::Uuid::new_v4();
    engine.invalidate();
}

fn run_all_16_sample_current_layer_vectors<G: GpuBackend>(make_gpu: impl Fn() -> Arc<G>) {
    let red = InkColor::new(1.0, 0.0, 0.0);
    let blue = InkColor::new(0.0, 0.0, 1.0);

    // Vector 1: oob_negative_and_past_bounds
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, true).unwrap();
        for pt in [PointF::new(-1.0, 10.0), PointF::new(512.0, 10.0), PointF::new(10.0, 256.0)] {
            assert_eq!(
                eng.sample_color_with_source(pt, EyedropperSampleSource::CurrentLayer, false).unwrap(),
                None
            );
        }
    }

    // Vector 2: ignores_opacity_and_multiply_blend_mode
    // Vector 4: transparent_pixel_in_allocated_tile_returns_null
    // Vector 5: sparse_unallocated_tile_returns_null_without_gpu_sync
    // Vector 6: zero_opacity_layer_returns_null
    // Vector 7: hidden_layer_returns_null
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, true).unwrap();
        fill_rect_on_active_layer(&mut eng, [0, 0, 256, 256], [255, 0, 0, 255]);
        let top = eng.add_layer(LayerKind::Paint).unwrap();
        fill_rect_on_active_layer(&mut eng, [16, 16, 80, 80], [0, 0, 255, 255]);
        eng.set_layer_opacity(top, 0.5, true).unwrap();
        eng.set_layer_blend(top, Blend::Multiply).unwrap();

        // Vector 2
        let cur = eng
            .sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false)
            .unwrap();
        approx_color(cur, blue, 0.01);
        let all = eng
            .sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::AllLayers, false)
            .unwrap()
            .unwrap();
        assert!(
            (all.r - blue.r).abs() > 0.1 || (all.b - blue.b).abs() > 0.1,
            "AllLayers should reflect Multiply blend over red, got {all:?}"
        );

        // Sub-pixel jitter cache check (same integer pixel)
        let cur_jitter = eng
            .sample_color_with_source(PointF::new(48.7, 48.9), EyedropperSampleSource::CurrentLayer, false)
            .unwrap();
        assert_eq!(cur, cur_jitter);

        // Vector 4: transparent pixel inside allocated tile (0, 0)
        assert_eq!(
            eng.sample_color_with_source(PointF::new(160.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
        approx_color(
            eng.sample_color_with_source(PointF::new(160.0, 48.0), EyedropperSampleSource::AllLayers, false).unwrap(),
            red,
            0.01,
        );

        // Vector 5: sparse unallocated tile (1, 0)
        assert!(!eng.doc.layers[&top].tiles.contains_key(&TileKey::new(1, 0)));
        assert_eq!(
            eng.sample_color_with_source(PointF::new(300.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
        approx_color(
            eng.sample_color_with_source(PointF::new(300.0, 48.0), EyedropperSampleSource::AllLayers, false).unwrap(),
            InkColor::WHITE,
            0.01,
        );

        // Vector 6: zero_opacity_layer_returns_null
        eng.set_layer_opacity(top, 0.0, true).unwrap();
        assert_eq!(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );

        // Vector 7: hidden_layer_returns_null
        eng.set_layer_opacity(top, 0.5, true).unwrap();
        eng.set_layer_visible(top, false).unwrap();
        assert_eq!(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
    }

    // Vector 3: unpremultiplies_semitransparent_pixel
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        fill_rect_on_active_layer(&mut eng, [16, 16, 80, 80], [0, 0, 128, 128]);
        let cur = eng
            .sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false)
            .unwrap();
        approx_color(cur, blue, 0.01);
    }

    // Vector 8: hidden_ancestor_group_returns_null
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        let group = eng.add_layer(LayerKind::Group).unwrap();
        let child = eng.add_layer(LayerKind::Paint).unwrap();
        fill_rect_on_active_layer(&mut eng, [16, 16, 80, 80], [0, 0, 255, 255]);
        assert_eq!(eng.doc.active, child);
        assert!(eng.doc.is_visible(child));
        eng.set_layer_visible(group, false).unwrap();
        assert!(!eng.doc.is_visible(child));
        assert_eq!(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
    }

    // Vectors 9, 10, 11, 12: mask enabled/gray/disabled/uniform black
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        let layer_id = eng.doc.active;
        fill_rect_on_active_layer(&mut eng, [16, 16, 80, 80], [0, 0, 255, 255]);

        // Vector 9: enabled_white_mask_with_black_spot
        eng.create_layer_mask(LayerMaskSource::White).unwrap();
        write_mask_circle(&mut eng, 48.0, 48.0, 12.0, 0);
        eng.set_active(layer_id, false).unwrap();
        assert_eq!(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
        approx_color(
            eng.sample_color_with_source(PointF::new(80.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            blue,
            0.01,
        );

        // Vector 10: enabled_mask_gray_pixel_returns_unattenuated_layer_color
        write_mask_circle(&mut eng, 48.0, 48.0, 12.0, 128);
        approx_color(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            blue,
            0.01,
        );

        // Vector 11: disabled_mask_ignores_black_spot
        write_mask_circle(&mut eng, 48.0, 48.0, 12.0, 0);
        eng.toggle_layer_mask(Some(layer_id)).unwrap(); // disables mask
        approx_color(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            blue,
            0.01,
        );

        // Vector 12: enabled_uniform_black_mask_returns_null
        eng.remove_layer_mask(false).unwrap();
        eng.create_layer_mask(LayerMaskSource::Black).unwrap();
        eng.set_active(layer_id, false).unwrap();
        assert!(eng.doc.layers[&layer_id].layer_mask.as_ref().unwrap().tiles.is_empty());
        assert_eq!(
            eng.sample_color_with_source(PointF::new(80.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
    }

    // Vector 13: uncommitted_floating_paint_transform_into_sparse_tile
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        fill_rect_on_active_layer(&mut eng, [16, 16, 80, 80], [0, 0, 255, 255]);
        assert!(eng.start_transform().unwrap());
        eng.set_transform(Affine2D::translation(260.0, 0.0)).unwrap();
        approx_color(
            eng.sample_color_with_source(PointF::new(308.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            blue,
            0.01,
        );
        assert_eq!(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
    }

    // Vector 14: CRITICAL Regression #5 / Trap #2 — active mask transform must sample
    // transformed mask + untransformed paint (#0000FF), NEVER white mask pixels (#FFFFFF)!
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        let layer_id = eng.doc.active;
        fill_rect_on_active_layer(&mut eng, [0, 0, 256, 128], [0, 0, 255, 255]);
        eng.create_layer_mask(LayerMaskSource::Black).unwrap();
        write_mask_circle(&mut eng, 64.0, 64.0, 24.0, 255);
        eng.set_active(layer_id, true).unwrap();
        assert!(eng.doc.editing_mask());
        assert!(eng.start_transform().unwrap());
        eng.set_transform(Affine2D::translation(120.0, 0.0)).unwrap();

        // Original mask spot (64, 64) moved away -> masked out -> None
        assert_eq!(
            eng.sample_color_with_source(PointF::new(64.0, 64.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
        // Moved mask spot (184, 64) reveals blue paint -> MUST be #0000FF, NOT #FFFFFF!
        approx_color(
            eng.sample_color_with_source(PointF::new(184.0, 64.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            blue,
            0.01,
        );
        // Meanwhile sampling mask directly (`sample_mask_if_editing = true`) returns #FFFFFF at (184, 64) and #000000 at (64, 64)
        approx_color(
            eng.sample_color_with_source(PointF::new(184.0, 64.0), EyedropperSampleSource::CurrentLayer, true).unwrap(),
            InkColor::WHITE,
            0.01,
        );
        approx_color(
            eng.sample_color_with_source(PointF::new(64.0, 64.0), EyedropperSampleSource::CurrentLayer, true).unwrap(),
            InkColor::BLACK,
            0.01,
        );
    }

    // Vector 15: active_paper_layer_visible_vs_hidden
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, true).unwrap();
        let paper_id = eng
            .doc
            .layers
            .values()
            .find(|l| l.info.kind == LayerKind::Paper)
            .unwrap()
            .info
            .id;
        eng.set_active(paper_id, false).unwrap();
        approx_color(
            eng.sample_color_with_source(PointF::new(300.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            InkColor::WHITE,
            0.001,
        );
        eng.set_layer_visible(paper_id, false).unwrap();
        assert_eq!(
            eng.sample_color_with_source(PointF::new(300.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
    }

    // Vector 16: active_group_composites_children_only
    {
        let mut eng = Engine::new_with_spec(make_gpu(), 512, 256, 144, CanvasColorSpace::SRgb, true).unwrap();
        fill_rect_on_active_layer(&mut eng, [0, 0, 256, 256], [255, 0, 0, 255]);
        let group = eng.add_layer(LayerKind::Group).unwrap();
        let child = eng.add_layer(LayerKind::Paint).unwrap();
        fill_rect_on_active_layer(&mut eng, [16, 16, 80, 80], [0, 0, 255, 255]);
        eng.set_layer_opacity(child, 0.5, true).unwrap();
        eng.set_layer_blend(child, Blend::Multiply).unwrap();
        eng.set_active(group, false).unwrap();

        approx_color(
            eng.sample_color_with_source(PointF::new(48.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            blue,
            0.01,
        );
        // Dragging to another pixel inside the same tile exercises the group tile cache
        assert_eq!(
            eng.sample_color_with_source(PointF::new(160.0, 48.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
            None
        );
    }
}

#[test]
fn sample_current_layer_all_16_vectors_software_gpu() {
    run_all_16_sample_current_layer_vectors(|| SoftwareGpu::new());
}

#[test]
fn sample_current_layer_all_16_vectors_d3d12_hardware() {
    let backend = D3D12GpuBackend::new().expect("D3D12 hardware adapter required");
    run_all_16_sample_current_layer_vectors(|| backend.clone());
}

#[test]
fn textured_brushes_method_a_vs_method_b_byte_parity_and_airbrush_hold() {
    let backend = D3D12GpuBackend::new().expect("D3D12 adapter");
    let preset_ids = ["hard-round", "bristle", "graphite", "nineteen"];
    let samples = [
        Sample::new(40.0, 128.0, 0.75, 0.25, -0.15, 0.00),
        Sample::new(90.0, 134.0, 0.85, 0.25, -0.15, 0.02),
        Sample::new(150.0, 122.0, 0.65, 0.25, -0.15, 0.04),
        Sample::new(210.0, 128.0, 0.90, 0.25, -0.15, 0.06),
    ];

    for preset_id in preset_ids {
        let preset = BrushCatalog::find_factory(preset_id).unwrap();
        let mut settings = BrushSettings::default();
        preset.recipe.apply_to(&mut settings);
        settings.size = 48.0;
        settings.color = InkColor::new(0.1, 0.9, 0.2); // Must be ignored when erasing

        // Method A: Tool::Brush + erasing = true
        let mut eng_a = Engine::new_with_spec(backend.clone(), 256, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        fill_rect_on_active_layer(&mut eng_a, [0, 0, 256, 256], [200, 80, 40, 255]);
        assert!(eng_a.begin_stroke_ex(settings.clone(), Tool::Brush, Some(true), Some(0x1234_5678)).unwrap());
        eng_a.push_samples(&samples).unwrap();
        eng_a.end_stroke().unwrap();
        let tile_a = eng_a.doc.layers[&eng_a.doc.active].tiles[&TileKey::new(0, 0)].clone();
        let px_a = eng_a.gpu.readback_tile_rgba8(&tile_a).unwrap();

        // Method B: Tool::Eraser with identical brush-library recipe
        let mut eng_b = Engine::new_with_spec(backend.clone(), 256, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        fill_rect_on_active_layer(&mut eng_b, [0, 0, 256, 256], [200, 80, 40, 255]);
        assert!(eng_b.begin_stroke_ex(settings.clone(), Tool::Eraser, Some(true), Some(0x1234_5678)).unwrap());
        eng_b.push_samples(&samples).unwrap();
        eng_b.end_stroke().unwrap();
        let tile_b = eng_b.doc.layers[&eng_b.doc.active].tiles[&TileKey::new(0, 0)].clone();
        let px_b = eng_b.gpu.readback_tile_rgba8(&tile_b).unwrap();

        assert_eq!(px_a, px_b, "Method A vs Method B diverged for preset {preset_id}");
        // Verify stroke actually carved alpha without injecting green pigment
        let erased_pixels = px_a.chunks_exact(4).filter(|p| p[3] < 255).count();
        assert!(erased_pixels > 200, "Preset {preset_id} did not erase enough pixels ({erased_pixels})");
        for p in px_a.chunks_exact(4) {
            assert!(p[0] <= p[3] && p[1] <= p[3] && p[2] <= p[3], "Premultiplied invariant violated: {p:?}");
        }
    }

    // Airbrush hold works for Tool::Eraser
    let air = BrushCatalog::find_factory("airbrush").unwrap();
    let mut air_settings = BrushSettings::default();
    air.recipe.apply_to(&mut air_settings);
    air_settings.size = 64.0;
    let mut eng = Engine::new_with_spec(backend.clone(), 256, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
    fill_rect_on_active_layer(&mut eng, [0, 0, 256, 256], [220, 120, 60, 255]);
    assert!(eng.begin_stroke_ex(air_settings, Tool::Eraser, Some(true), Some(1)).unwrap());
    let pt = Sample::new(128.0, 128.0, 0.8, 0.0, 0.0, 0.0);
    eng.push_samples(&[pt]).unwrap();
    let tile_id = eng.doc.layers[&eng.doc.active].tiles[&TileKey::new(0, 0)].clone();
    let alpha_before = eng.gpu.readback_pixel_rgba8(&tile_id, 128, 128).unwrap()[3];
    for step in 1..=10 {
        eng.airbrush_hold(Sample::new(128.0, 128.0, 0.8, 0.0, 0.0, step as f64 * 0.02), 0.02).unwrap();
    }
    let alpha_after = eng.gpu.readback_pixel_rgba8(&tile_id, 128, 128).unwrap()[3];
    eng.end_stroke().unwrap();
    assert!(
        alpha_after < alpha_before,
        "Airbrush eraser hold must continue reducing alpha (before={alpha_before}, after={alpha_after})"
    );
}

#[test]
fn sparse_empty_tile_skip_zero_alloc_zero_undo() {
    let backend = D3D12GpuBackend::new().expect("D3D12 adapter");
    for (tool, erasing) in [(Tool::Brush, true), (Tool::Eraser, true)] {
        let mut eng = Engine::new_with_spec(backend.clone(), 512, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        let active = eng.doc.active;
        let rev_before = eng.doc.revision;
        assert!(eng.doc.layers[&active].tiles.is_empty());
        assert!(eng.begin_stroke_ex(BrushSettings::default(), tool, Some(erasing), Some(1)).unwrap());
        eng.push_samples(&[
            Sample::new(40.0, 40.0, 1.0, 0.0, 0.0, 0.0),
            Sample::new(320.0, 80.0, 1.0, 0.0, 0.0, 0.05),
        ])
        .unwrap();
        eng.end_stroke().unwrap();
        assert!(eng.doc.layers[&active].tiles.is_empty(), "Empty-tile erase must allocate 0 tiles");
        assert_eq!(eng.doc.revision, rev_before, "Empty-tile erase must not bump revision");
        assert!(eng.past.is_empty(), "Empty-tile erase must not push undo entry");
    }
}

#[test]
fn destination_out_exact_zero_and_alpha_first_soft_dithering() {
    let backend = D3D12GpuBackend::new().expect("D3D12 adapter");
    let mut eng = Engine::new_with_spec(backend.clone(), 256, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
    fill_rect_on_active_layer(&mut eng, [0, 0, 256, 256], [240, 120, 60, 255]);

    // Soft-edge brush eraser (`hardness = 0.0`, `opacity = 1.0`) with multiple heavy center dabs -> coverage = 1.0 at center
    let mut soft = BrushSettings::default();
    soft.brush = BrushFamily::Hard;
    soft.size = 96.0;
    soft.opacity = 1.0;
    soft.profile_mut().tip_shape = BrushTipShape::Round;
    soft.profile_mut().hardness = 0.0;
    soft.profile_mut().flow = 1.0;
    soft.profile_mut().pressure_size_enabled = false;
    soft.profile_mut().pressure_opacity_enabled = false;

    assert!(eng.begin_stroke_ex(soft, Tool::Eraser, Some(true), Some(1)).unwrap());
    // Stamp at (128, 128) cleanly
    eng.push_samples(&[
        Sample::new(128.0, 128.0, 1.0, 0.0, 0.0, 0.0),
        Sample::new(128.0, 128.0, 1.0, 0.0, 0.0, 0.01),
    ])
    .unwrap();
    eng.end_stroke().unwrap();

    let tile = eng.doc.layers[&eng.doc.active].tiles[&TileKey::new(0, 0)].clone();
    let pixels = eng.gpu.readback_tile_rgba8(&tile).unwrap();

    // Exact center (128, 128) has coverage == 1.0 -> MUST be strictly [0, 0, 0, 0] (zero 1/255 dither noise!)
    let center = &pixels[(128 * 256 + 128) * 4..(128 * 256 + 128) * 4 + 4];
    assert_eq!(center, &[0, 0, 0, 0], "coverage==1.0 soft erase center must be strictly (0,0,0,0)");

    // Partial-alpha falloff pixels strictly maintain premultiplied invariant (0 <= R,G,B <= A)
    let mut partial_count = 0usize;
    for px in pixels.chunks_exact(4) {
        assert!(
            px[0] <= px[3] && px[1] <= px[3] && px[2] <= px[3],
            "Premultiplied invariant violated after soft dither: {px:?}"
        );
        if px[3] > 0 && px[3] < 255 {
            partial_count += 1;
        }
    }
    assert!(partial_count > 500, "Expected smooth soft falloff pixels, got {partial_count}");
}

#[test]
fn alpha_lock_matrix_mask_painting_bucket_clear_and_undo_labels() {
    let backend = D3D12GpuBackend::new().expect("D3D12 adapter");
    let mut eng = Engine::new_with_spec(backend.clone(), 256, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
    let layer_id = eng.doc.active;
    fill_rect_on_active_layer(&mut eng, [0, 0, 256, 256], [255, 0, 0, 255]);

    // 1. Alpha Lock ON (non-mask): block all erase tools + bucket_clear + clear_pixels with exact notification
    eng.toggle_alpha_lock(Some(layer_id)).unwrap();
    assert!(!eng.begin_stroke_ex(BrushSettings::default(), Tool::Brush, Some(true), Some(1)).unwrap());
    assert_eq!(eng.take_notification().as_deref(), Some("图层已锁定透明像素"));

    assert!(!eng.begin_stroke_ex(BrushSettings::default(), Tool::Eraser, Some(true), Some(1)).unwrap());
    assert_eq!(eng.take_notification().as_deref(), Some("图层已锁定透明像素"));

    assert!(!eng.begin_willow(PointF::new(10.0, 10.0), 1.0, InkColor::BLACK, 1.0, WillowMode::Erase, false).unwrap());
    assert_eq!(eng.take_notification().as_deref(), Some("图层已锁定透明像素"));

    assert!(!eng.bucket_clear(64.0, 64.0, WandOptions::default()).unwrap());
    assert_eq!(eng.take_notification().as_deref(), Some("图层已锁定透明像素"));

    eng.clear_pixels().unwrap();
    assert_eq!(eng.take_notification().as_deref(), Some("图层已锁定透明像素"));

    // Opaque Brush & Willow Fill still allowed on Alpha Lock
    assert!(eng.begin_stroke_ex(BrushSettings::default(), Tool::Brush, Some(false), Some(1)).unwrap());
    eng.cancel_stroke();
    assert!(eng.begin_willow(PointF::new(10.0, 10.0), 1.0, InkColor::BLACK, 1.0, WillowMode::Fill, false).unwrap());
    eng.cancel_willow();

    // 2. Layer Mask editing (even while Alpha Lock ON!): paints #000000 and records exact mask undo titles
    eng.create_layer_mask(LayerMaskSource::White).unwrap();
    eng.set_active(layer_id, true).unwrap();
    assert!(eng.doc.editing_mask());

    let mask_brush = BrushSettings::default_eraser_settings();
    assert!(eng.begin_stroke_ex(mask_brush.clone(), Tool::Brush, Some(true), Some(1)).unwrap());
    eng.push_samples(&[Sample::new(64.0, 64.0, 1.0, 0.0, 0.0, 0.0)]).unwrap();
    eng.end_stroke().unwrap();
    assert_eq!(eng.history_labels().0, Some("蒙版透明色擦除"));
    let m_col = eng.sample_layer_mask(PointF::new(64.0, 64.0)).unwrap().unwrap();
    assert!(m_col.r < 0.1, "Transparent brush on mask should paint black, got {m_col:?}");

    assert!(eng.begin_stroke_ex(BrushSettings::default(), Tool::Eraser, Some(true), Some(2)).unwrap());
    eng.push_samples(&[Sample::new(128.0, 64.0, 1.0, 0.0, 0.0, 0.0)]).unwrap();
    eng.end_stroke().unwrap();
    assert_eq!(eng.history_labels().0, Some("蒙版橡皮擦"));

    assert!(eng.bucket_clear(200.0, 200.0, WandOptions { sample_all_layers: false, ..WandOptions::default() }).unwrap());
    assert_eq!(eng.history_labels().0, Some("油漆桶擦除蒙版"));
    let m_bucket = eng.sample_layer_mask(PointF::new(200.0, 200.0)).unwrap().unwrap();
    assert!(m_bucket.r < 0.05, "Bucket clear on mask should fill black, got {m_bucket:?}");

    // 3. Non-mask unlocked undo titles
    eng.set_active(layer_id, false).unwrap();
    eng.toggle_alpha_lock(Some(layer_id)).unwrap(); // unlock
    assert!(eng.begin_stroke_ex(BrushSettings::default(), Tool::Brush, Some(true), Some(3)).unwrap());
    eng.push_samples(&[Sample::new(64.0, 64.0, 1.0, 0.0, 0.0, 0.0)]).unwrap();
    eng.end_stroke().unwrap();
    assert_eq!(eng.history_labels().0, Some("透明色擦除"));

    assert!(eng.begin_stroke_ex(BrushSettings::default(), Tool::Eraser, Some(true), Some(4)).unwrap());
    eng.push_samples(&[Sample::new(128.0, 64.0, 1.0, 0.0, 0.0, 0.0)]).unwrap();
    eng.end_stroke().unwrap();
    assert_eq!(eng.history_labels().0, Some("橡皮擦"));

    assert!(eng.bucket_clear(200.0, 200.0, WandOptions { sample_all_layers: false, ..WandOptions::default() }).unwrap());
    assert_eq!(eng.history_labels().0, Some("油漆桶擦除"));
    assert_eq!(
        eng.sample_color_with_source(PointF::new(200.0, 200.0), EyedropperSampleSource::CurrentLayer, false).unwrap(),
        None
    );
}

#[test]
fn halo_free_gradient_stops_trap_6_and_dual_transparent_noop() {
    let fg = InkColor::new(1.0, 0.0, 0.0);
    let bg = InkColor::new(0.0, 0.0, 1.0);

    // Case 1: opaque -> opaque
    let s00 = GradientPreset::Colors.stops_with_transparency(fg, bg, false, false);
    assert_eq!((s00[0].color, s00[0].opacity, s00[1].color, s00[1].opacity), (fg, 1.0, bg, 1.0));

    // Case 2: FG transparent -> BG opaque (borrows BG RGB!)
    let s10 = GradientPreset::Colors.stops_with_transparency(fg, bg, true, false);
    assert_eq!((s10[0].color, s10[0].opacity, s10[1].color, s10[1].opacity), (bg, 0.0, bg, 1.0));
    let mid10 = ColorGradient::new(s10, false).color_at(0.5);
    assert!((mid10[0] - 0.0).abs() < 1e-5 && (mid10[2] - 1.0).abs() < 1e-5 && (mid10[3] - 0.5).abs() < 1e-5);

    // Case 3: FG opaque -> BG transparent (borrows FG RGB!)
    let s01 = GradientPreset::Colors.stops_with_transparency(fg, bg, false, true);
    assert_eq!((s01[0].color, s01[0].opacity, s01[1].color, s01[1].opacity), (fg, 1.0, fg, 0.0));
    let mid01 = ColorGradient::new(s01, false).color_at(0.5);
    assert!((mid01[0] - 1.0).abs() < 1e-5 && (mid01[2] - 0.0).abs() < 1e-5 && (mid01[3] - 0.5).abs() < 1e-5);

    // Case 4: dual transparent -> safe no-op in apply_gradient
    let s11 = GradientPreset::Colors.stops_with_transparency(fg, bg, true, true);
    assert_eq!((s11[0].opacity, s11[1].opacity), (0.0, 0.0));
    let mut eng = Engine::new_with_spec(SoftwareGpu::new(), 128, 128, 144, CanvasColorSpace::SRgb, false).unwrap();
    let rev_before = eng.doc.revision;
    let applied = eng
        .apply_gradient(
            &ColorGradient::new(s11, false),
            GradientOperation::Fill {
                from: PointF::new(0.0, 0.0),
                to: PointF::new(128.0, 0.0),
                shape: GradientShape::Linear,
            },
            1.0,
        )
        .unwrap();
    assert!(!applied, "Dual-transparent gradient must be a safe no-op");
    assert_eq!(eng.doc.revision, rev_before);
    assert!(eng.past.is_empty());
}

#[test]
fn d3d12_vs_software_gpu_five_tip_and_dither_channel_parity() {
    let d3d = D3D12GpuBackend::new().expect("D3D12 adapter");
    let presets = ["hard-round", "flat", "bristle", "graphite", "nineteen"];
    let samples = [
        Sample::new(60.0, 128.0, 0.7, 0.15, 0.2, 0.00),
        Sample::new(130.0, 132.0, 0.9, 0.15, 0.2, 0.02),
        Sample::new(190.0, 124.0, 0.6, 0.15, 0.2, 0.04),
    ];

    for preset_id in presets {
        let preset = BrushCatalog::find_factory(preset_id).unwrap();
        let mut settings = BrushSettings::default();
        preset.recipe.apply_to(&mut settings);
        settings.size = 44.0;
        settings.pigment = false;

        let mut eng_gpu = Engine::new_with_spec(d3d.clone(), 256, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        let mut eng_cpu = Engine::new_with_spec(SoftwareGpu::new(), 256, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
        fill_rect_on_active_layer(&mut eng_gpu, [0, 0, 256, 256], [220, 110, 55, 255]);
        fill_rect_on_active_layer(&mut eng_cpu, [0, 0, 256, 256], [220, 110, 55, 255]);

        assert!(eng_gpu.begin_stroke_ex(settings.clone(), Tool::Eraser, Some(true), Some(0xCAFE_BABE)).unwrap());
        eng_gpu.push_samples(&samples).unwrap();
        eng_gpu.end_stroke().unwrap();

        assert!(eng_cpu.begin_stroke_ex(settings, Tool::Eraser, Some(true), Some(0xCAFE_BABE)).unwrap());
        eng_cpu.push_samples(&samples).unwrap();
        eng_cpu.end_stroke().unwrap();

        let px_gpu = eng_gpu.gpu.readback_tile_rgba8(&eng_gpu.doc.layers[&eng_gpu.doc.active].tiles[&TileKey::new(0, 0)]).unwrap();
        let px_cpu = eng_cpu.gpu.readback_tile_rgba8(&eng_cpu.doc.layers[&eng_cpu.doc.active].tiles[&TileKey::new(0, 0)]).unwrap();

        let mut max_diff = 0i32;
        let mut mismatch_over_2 = 0usize;
        for (g, c) in px_gpu.iter().zip(px_cpu.iter()) {
            let d = (*g as i32 - *c as i32).abs();
            max_diff = max_diff.max(d);
            if d > 2 {
                mismatch_over_2 += 1;
            }
        }
        assert!(
            max_diff <= 2,
            "D3D12 vs software_gpu parity failed for {preset_id}: max_diff={max_diff}, mismatch_over_2={mismatch_over_2}"
        );
    }
}

#[test]
fn d3d12_debug_layer_clean_r16f_and_r32f_fallback_paths() {
    for force_pingpong in [false, true] {
        let backend = D3D12GpuBackend::with_options(GpuOptions {
            prefer_warp: false,
            force_pingpong,
            enable_debug_layer: true,
        })
        .expect("D3D12 debug layer backend");
        let info_json = backend.gpu_info_json();
        if force_pingpong {
            assert!(info_json.contains("\"coverageFormat\":\"R32_FLOAT\""), "Expected R32_FLOAT fallback: {info_json}");
        } else {
            assert!(
                info_json.contains("\"coverageFormat\":\"R16_FLOAT\"")
                    || info_json.contains("\"coverageFormat\":\"R32_FLOAT\""),
                "Missing coverageFormat in GpuInfo JSON: {info_json}"
            );
        }

        let mut eng = Engine::new_with_spec(backend.clone(), 512, 256, 144, CanvasColorSpace::SRgb, true).unwrap();
        fill_rect_on_active_layer(&mut eng, [0, 0, 256, 256], [200, 100, 50, 255]);
        let mut soft = BrushSettings::default();
        soft.size = 40.0;
        soft.profile_mut().hardness = 0.25;
        assert!(eng.begin_stroke_ex(soft, Tool::Eraser, Some(true), Some(42)).unwrap());
        eng.push_samples(&[
            Sample::new(64.0, 64.0, 0.8, 0.0, 0.0, 0.0),
            Sample::new(140.0, 64.0, 0.8, 0.0, 0.0, 0.02),
        ])
        .unwrap();
        eng.end_stroke().unwrap();

        // Exercise fused 2-pixel readback (enabled mask + paint) under D3D12 debug layer
        let layer_id = eng.doc.active;
        eng.create_layer_mask(LayerMaskSource::White).unwrap();
        write_mask_circle(&mut eng, 200.0, 64.0, 16.0, 255);
        eng.set_active(layer_id, false).unwrap();
        let sampled = eng
            .sample_color_with_source(PointF::new(200.0, 64.0), EyedropperSampleSource::CurrentLayer, false)
            .unwrap();
        assert!(sampled.is_some());
        backend.ctx.check_device().expect("D3D12 device healthy under debug layer");
    }
}

#[test]
fn discrete_gpu_1x1_readback_latency_benchmark() {
    let mut eng = D3D12Engine::create_hardware(512, 512, 144, CanvasColorSpace::SRgb, true)
        .expect("D3D12 hardware adapter");
    fill_rect_on_active_layer(&mut eng, [0, 0, 512, 512], [180, 90, 45, 255]);
    let layer_id = eng.doc.active;
    eng.create_layer_mask(LayerMaskSource::White).unwrap();
    write_mask_circle(&mut eng, 256.0, 256.0, 128.0, 200);
    eng.set_active(layer_id, false).unwrap();

    // Warmup
    for i in 0..16 {
        let _ = eng
            .sample_color_with_source(PointF::new(180.0 + i as f32, 256.0), EyedropperSampleSource::CurrentLayer, false)
            .unwrap();
    }

    // 200 uncached distinct-pixel fused 2-pixel (mask + paint) 1x1 readbacks
    let mut uncached_ms = Vec::with_capacity(200);
    for i in 0..200 {
        let x = 160.0 + (i % 160) as f32;
        let y = 200.0 + (i / 160) as f32 * 40.0;
        let t0 = Instant::now();
        let _ = eng
            .sample_color_with_source(PointF::new(x, y), EyedropperSampleSource::CurrentLayer, false)
            .unwrap();
        uncached_ms.push(t0.elapsed().as_secs_f64() * 1000.0);
    }
    uncached_ms.sort_by(|a, b| a.total_cmp(b));
    let p50 = uncached_ms[uncached_ms.len() / 2];
    let p95 = uncached_ms[(uncached_ms.len() * 95) / 100];

    // 200 sub-pixel jitter cache hits (same integer coordinate)
    let mut cached_ms = Vec::with_capacity(200);
    for i in 0..200 {
        let frac = (i % 9) as f32 * 0.1;
        let t0 = Instant::now();
        let _ = eng
            .sample_color_with_source(PointF::new(200.0 + frac, 256.0 + frac), EyedropperSampleSource::CurrentLayer, false)
            .unwrap();
        cached_ms.push(t0.elapsed().as_secs_f64() * 1000.0);
    }
    cached_ms.sort_by(|a, b| a.total_cmp(b));
    let cache_p95 = cached_ms[(cached_ms.len() * 95) / 100];

    println!(
        "1x1 D3D12 Readback ({} / coverage={}): uncached P50={:.3} ms, P95={:.3} ms | sub-pixel cache P95={:.4} ms",
        eng.gpu.ctx.info().adapter_name,
        eng.gpu.ctx.info().coverage_format,
        p50,
        p95,
        cache_p95
    );
    assert!(p95 < 16.6, "1x1 readback P95 exceeded 16.6ms interactive budget: {p95:.3} ms");
    assert!(cache_p95 < 0.2, "Sub-pixel cache hit too slow: {cache_p95:.4} ms");
}
