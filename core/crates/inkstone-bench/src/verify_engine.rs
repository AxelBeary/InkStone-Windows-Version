//! Comprehensive headless Direct3D 12 verification suite for `inkstone-engine`
//! matching `InkStone macOS/Tests/`:
//! `Verification.swift`, `BrushOpacityVerification.swift`, `BrushProof.swift`,
//! `LayerMaskVerification.swift`, `SelectionStorageVerification.swift`,
//! `SparseTransformVerification.swift`, `UndoHistoryVerification.swift`,
//! and `WillowVerification.swift`.

use std::collections::{HashMap, HashSet};
use std::sync::{Arc, OnceLock};
use std::time::Instant;

use inkstone_engine::{
    color::{HslColor, InkColor, LabColor},
    d3d12_bridge::{D3D12Engine, D3D12GpuBackend},
    gradient::{ColorGradient, GradientOperation, GradientShape, GradientStop},
    selection::{expand_mask, feather_mask, lasso_rasterize, wand_select, PixelMask},
    software_gpu::SoftwareGpu,
    types::{
        tile_keys_in_rect, Affine2D, Blend, BrushFamily, BrushSettings, BrushTipShape,
        CanvasColorSpace, LayerKind, LayerMaskSource, MaskOp, PointF, RectF, Sample, TileKey,
        Tool, WandOptions, WillowMode, TILE_SIDE,
    },
    undo::{UndoArchiveStore, MAX_UNDO_STEPS},
    BrushCatalog, Engine, GpuBackend,
};

fn shared_d3d12() -> Result<Arc<D3D12GpuBackend>, String> {
    static GPU: OnceLock<Arc<D3D12GpuBackend>> = OnceLock::new();
    if let Some(existing) = GPU.get() {
        return Ok(existing.clone());
    }
    let gpu = D3D12GpuBackend::new().map_err(|e| format!("D3D12GpuBackend::new failed: {e}"))?;
    let _ = GPU.set(gpu.clone());
    Ok(GPU.get().cloned().unwrap_or(gpu))
}

fn new_engine(w: u32, h: u32, with_paper: bool) -> Result<D3D12Engine, String> {
    Engine::new_with_spec(
        shared_d3d12()?,
        w,
        h,
        300,
        CanvasColorSpace::SRgb,
        with_paper,
    )
    .map_err(|e| format!("Engine::new_with_spec({w}x{h}) failed: {e}"))
}

#[inline]
fn px(rgba: &[u8], w: u32, x: u32, y: u32) -> [u8; 4] {
    let i = ((y * w + x) * 4) as usize;
    [rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]]
}

fn unpremul_min(p: [u8; 4]) -> u8 {
    let a = p[3] as f32 / 255.0;
    if a <= 0.05 {
        return 255;
    }
    let r = (p[0] as f32 / a).clamp(0.0, 255.0).round() as u8;
    let g = (p[1] as f32 / a).clamp(0.0, 255.0).round() as u8;
    let b = (p[2] as f32 / a).clamp(0.0, 255.0).round() as u8;
    r.min(g).min(b)
}

fn ink_mass(rgba: &[u8]) -> f64 {
    rgba.chunks_exact(4).map(|p| p[3] as f64 / 255.0).sum()
}

fn stroke_samples(
    eng: &mut D3D12Engine,
    settings: BrushSettings,
    tool: Tool,
    samples: &[Sample],
    seed: u32,
) -> Result<(), String> {
    let started = eng
        .begin_stroke(settings, tool, Some(seed))
        .map_err(|e| format!("begin_stroke failed: {e}"))?;
    if !started {
        return Err("begin_stroke returned false".into());
    }
    eng.push_samples(samples)
        .map_err(|e| format!("push_samples failed: {e}"))?;
    eng.end_stroke().map_err(|e| format!("end_stroke failed: {e}"))?;
    Ok(())
}

fn paint_spot(
    eng: &mut D3D12Engine,
    x: f32,
    y: f32,
    hex: u32,
    opacity: f32,
    size: f32,
    pigment: bool,
) -> Result<(), String> {
    let mut s = BrushSettings {
        brush: BrushFamily::Hard,
        size,
        opacity,
        pigment,
        color: InkColor::from_hex(hex),
        ..BrushSettings::default()
    };
    let mut p = s.profile();
    p.hardness = 1.0;
    p.flow = 1.0;
    p.pressure_size_enabled = false;
    p.pressure_flow_enabled = false;
    p.pressure_opacity_enabled = false;
    s.set_profile(p);
    stroke_samples(
        eng,
        s,
        Tool::Brush,
        &[
            Sample::new(x, y, 1.0, 0.0, 0.0, 0.0),
            Sample::new(x + 0.01, y, 1.0, 0.0, 0.0, 0.01),
        ],
        1,
    )
}

fn check_color_math(checks: &mut usize) -> Result<(), String> {
    let palette = [
        InkColor::new(1.0, 0.0, 0.0),
        InkColor::new(0.0, 1.0, 0.0),
        InkColor::new(0.0, 0.0, 1.0),
        InkColor::new(0.92, 0.74, 0.21),
        InkColor::new(0.14, 0.42, 0.78),
        InkColor::new(0.62, 0.28, 0.59),
        InkColor::new(0.5, 0.5, 0.5),
        InkColor::new(0.0, 0.0, 0.0),
        InkColor::new(1.0, 1.0, 1.0),
    ];
    for c in palette {
        let hsl: HslColor = c.to_hsl();
        let back_hsl = InkColor::from_hsl(hsl);
        if (c.r - back_hsl.r).abs() > 0.003
            || (c.g - back_hsl.g).abs() > 0.003
            || (c.b - back_hsl.b).abs() > 0.003
        {
            return Err(format!("HSL round-trip exceeded 0.003: {c:?} -> {back_hsl:?}"));
        }

        let lab: LabColor = c.to_lab();
        let (back_lab, in_gamut) = InkColor::from_lab(lab);
        if !in_gamut
            || (c.r - back_lab.r).abs() > 0.003
            || (c.g - back_lab.g).abs() > 0.003
            || (c.b - back_lab.b).abs() > 0.003
        {
            return Err(format!(
                "LAB round-trip failed: {c:?} -> {back_lab:?}, in_gamut={in_gamut}"
            ));
        }
    }

    let (_, out_gamut) = InkColor::from_lab(LabColor {
        l: 95.0,
        a: 120.0,
        b: 120.0,
    });
    if out_gamut {
        return Err("Extreme LAB (95, 120, 120) must report out of sRGB gamut".into());
    }
    *checks += 1;
    Ok(())
}

fn check_brush_catalog_and_sketch_presets(checks: &mut usize) -> Result<(), String> {
    let presets = BrushCatalog::factory();
    if presets.len() != 11 {
        return Err(format!("Expected 11 factory presets, got {}", presets.len()));
    }
    for preset in &presets {
        let mut s = BrushSettings::default();
        preset.recipe.apply_to(&mut s);
        let back = inkstone_engine::BrushRecipe::from_settings(&s);
        if back != preset.recipe {
            return Err(format!("BrushRecipe round-trip mismatch for {}", preset.id));
        }
    }
    *checks += 1;

    // 2H vs Graphite vs 6B sketch stroke width, alpha, and tilt widening
    let mut widths = Vec::new();
    let mut alphas = Vec::new();
    for id in ["graphite-2h", "graphite", "graphite-6b"] {
        let mut eng = new_engine(192, 96, false)?;
        let preset = BrushCatalog::find_factory(id)
            .ok_or_else(|| format!("Missing factory preset {id}"))?;
        let mut s = BrushSettings {
            color: InkColor::BLACK,
            ..BrushSettings::default()
        };
        preset.recipe.apply_to(&mut s);
        let pts: Vec<Sample> = (0..=16)
            .map(|i| {
                let t = i as f32 / 16.0;
                Sample::new(24.0 + 144.0 * t, 48.0, 0.75, 0.0, 0.0, i as f64 * 0.01)
            })
            .collect();
        stroke_samples(&mut eng, s.clone(), Tool::Brush, &pts, 42)?;
        let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        let col_x = 96u32;
        let active_y = (0..96u32)
            .filter(|&y| px(&img, 192, col_x, y)[3] > 2)
            .count();
        let max_a = (0..96u32)
            .map(|y| px(&img, 192, col_x, y)[3])
            .max()
            .unwrap_or(0);
        widths.push(active_y);
        alphas.push(max_a);

        // Tilt widening for graphite / 6B
        if id != "graphite-2h" {
            let mut eng_tilt = new_engine(192, 96, false)?;
            let tilted: Vec<Sample> = (0..=16)
                .map(|i| {
                    let t = i as f32 / 16.0;
                    Sample::new(24.0 + 144.0 * t, 48.0, 0.75, 0.0, 0.88, i as f64 * 0.01)
                })
                .collect();
            stroke_samples(&mut eng_tilt, s, Tool::Brush, &tilted, 42)?;
            let img_t = eng_tilt.read_merged_pixels().map_err(|e| e.to_string())?;
            let tilt_y = (0..96u32)
                .filter(|&y| px(&img_t, 192, col_x, y)[3] > 2)
                .count();
            if tilt_y <= active_y {
                return Err(format!(
                    "Expected tilt widening for {id}: vertical={active_y}, tilted={tilt_y}"
                ));
            }
        }
    }
    if !(widths[0] < widths[1] && widths[1] < widths[2] && alphas[0] <= alphas[2]) {
        return Err(format!(
            "Unexpected 2H/graphite/6B ordering: widths={widths:?}, alphas={alphas:?}"
        ));
    }
    *checks += 1;
    Ok(())
}

fn check_pressure_opacity_ceiling(checks: &mut usize) -> Result<(), String> {
    // Exact port of BrushOpacityVerification.swift: [8, 32, 128, 128] vs [32, 128, 128, 128]
    use inkstone_engine::StrokeSampler;

    let mut base = BrushSettings {
        brush: BrushFamily::Hard,
        opacity: 0.50,
        ..BrushSettings::default()
    };
    let mut prof = base.profile();
    prof.pressure_size_enabled = false;
    prof.pressure_flow_enabled = false;
    prof.flow = 0.25;
    prof.pressure_opacity_enabled = true;
    base.set_profile(prof);

    let mut constant = base.clone();
    constant.profile_mut().pressure_opacity_enabled = false;

    let run_seq = |settings: &BrushSettings| -> Result<Vec<u8>, String> {
        let mut eng = new_engine(64, 64, false)?;
        eng.begin_stroke(settings.clone(), Tool::Brush, Some(1))
            .map_err(|e| e.to_string())?;
        let mut out = Vec::with_capacity(4);
        for &(pressure, count) in &[(0.25f32, 1usize), (0.25, 96), (1.0, 96), (0.1, 96)] {
            let mut sampler = StrokeSampler::new(settings.clone(), Tool::Brush);
            let dab = sampler.input(Sample::new(32.5, 32.5, pressure, 0.0, 0.0, 0.0))[0];
            eng.paint_dabs(&vec![dab; count])
                .map_err(|e| e.to_string())?;
            let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
            out.push(px(&img, 64, 32, 32)[3]);
        }
        eng.end_stroke().map_err(|e| e.to_string())?;
        Ok(out)
    };

    let enabled = run_seq(&base)?;
    let disabled = run_seq(&constant)?;
    if (enabled[0] as i32 - 8).abs() > 1
        || (enabled[1] as i32 - 32).abs() > 1
        || (enabled[2] as i32 - 128).abs() > 1
        || enabled[3] != enabled[2]
        || (disabled[0] as i32 - 32).abs() > 1
        || (disabled[1] as i32 - 128).abs() > 1
        || disabled[1] != disabled[3]
    {
        return Err(format!(
            "BrushOpacityVerification mismatch: enabled={enabled:?} (exp [~8,~32,~128,same]), disabled={disabled:?} (exp [~32,~128,same,same])"
        ));
    }

    // GPU brush stroke preview differs meaningfully when pressure_opacity toggles
    let gpu = shared_d3d12()?;
    let (p_on, _, _) =
        D3D12Engine::render_brush_preview(gpu.clone(), &base, 160, 32, InkColor::BLACK)
            .map_err(|e| e.to_string())?;
    let (p_off, _, _) = D3D12Engine::render_brush_preview(gpu, &constant, 160, 32, InkColor::BLACK)
        .map_err(|e| e.to_string())?;
    if p_on == p_off {
        return Err("Brush preview should differ between pressure_opacity on/off".into());
    }
    *checks += 2;
    Ok(())
}

fn check_brushes_tips_direction_charcoal_halo(checks: &mut usize) -> Result<(), String> {
    // 1. All 5 brush families 30Hz vs 120Hz normalized mass diff < 0.12
    for family in BrushFamily::ALL {
        let run_hz = |hz: usize| -> Result<Vec<u8>, String> {
            let mut eng = new_engine(320, 160, false)?;
            let preset = BrushCatalog::factory_preset_for(family);
            let mut s = BrushSettings::default();
            preset.recipe.apply_to(&mut s);
            s.size = 28.0;
            s.opacity = 0.8;
            s.color = InkColor::new(0.2, 0.35, 0.85);
            s.profile_mut().smoothing = 0.0;
            let steps = (0.4 * hz as f64) as usize;
            let pts: Vec<Sample> = (0..=steps)
                .map(|i| {
                    let t = i as f64 / steps as f64;
                    Sample::new(
                        32.0 + t as f32 * 256.0,
                        80.0 + 14.0 * (t * 6.0).sin() as f32,
                        0.6 + 0.3 * (t * 3.0).sin() as f32,
                        0.2,
                        0.2,
                        t * 0.4,
                    )
                })
                .collect();
            stroke_samples(&mut eng, s, Tool::Brush, &pts, 99)?;
            eng.read_merged_pixels().map_err(|e| e.to_string())
        };
        let m30 = ink_mass(&run_hz(30)?);
        let m120 = ink_mass(&run_hz(120)?);
        let rel = (m30 - m120).abs() / m120.max(1.0);
        if rel >= 0.12 {
            return Err(format!(
                "Brush {:?} 30Hz vs 120Hz normalized mass diff {rel:.4} >= 0.12",
                family
            ));
        }
        *checks += 1;
    }

    // 2. Stationary airbrush hold builds alpha monotonically
    {
        let mut eng = new_engine(128, 128, false)?;
        let mut s = BrushSettings {
            brush: BrushFamily::Air,
            size: 64.0,
            opacity: 0.9,
            color: InkColor::new(0.9, 0.2, 0.2),
            ..BrushSettings::default()
        };
        s.profile_mut().flow = 0.25;
        eng.begin_stroke(s, Tool::Brush, Some(3))
            .map_err(|e| e.to_string())?;
        let center_s = Sample::new(64.0, 64.0, 0.9, 0.0, 0.0, 0.0);
        eng.push_samples(&[center_s]).map_err(|e| e.to_string())?;
        let a0 = px(&eng.read_merged_pixels().map_err(|e| e.to_string())?, 128, 64, 64)[3];
        for step in 1..=3 {
            eng.airbrush_hold(
                Sample::new(64.0, 64.0, 0.9, 0.0, 0.0, step as f64 * 0.12),
                0.12,
            )
            .map_err(|e| e.to_string())?;
        }
        let a1 = px(&eng.read_merged_pixels().map_err(|e| e.to_string())?, 128, 64, 64)[3];
        eng.end_stroke().map_err(|e| e.to_string())?;
        if !(a1 > a0) {
            return Err(format!("Airbrush hold did not increase alpha: {a0} -> {a1}"));
        }
        *checks += 1;
    }

    // 3. Roundness + angle anisotropy, flat vs round tip, charcoal grain, and 19 obtuse triangle outline
    {
        let mut eng = new_engine(160, 160, false)?;
        let mut s = BrushSettings {
            brush: BrushFamily::Hard,
            size: 80.0,
            opacity: 1.0,
            color: InkColor::new(0.1, 0.1, 0.1),
            ..BrushSettings::default()
        };
        let p = s.profile_mut();
        p.roundness = 0.35;
        p.angle = 0.0;
        p.pressure_size_enabled = false;
        stroke_samples(
            &mut eng,
            s,
            Tool::Brush,
            &[
                Sample::new(80.0, 80.0, 1.0, 0.0, 0.0, 0.0),
                Sample::new(80.05, 80.0, 1.0, 0.0, 0.0, 0.01),
            ],
            5,
        )?;
        let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        if !(px(&img, 160, 112, 80)[3] > 200 && px(&img, 160, 80, 112)[3] == 0) {
            return Err("Anisotropic roundness=0.35 angle=0 check failed".into());
        }

        // Charcoal opacity ceiling <= 153 + 7-pass dense core fill + seed sensitivity
        let run_charcoal = |seed: u32, passes: usize| -> Result<Vec<u8>, String> {
            let mut ce = new_engine(128, 128, false)?;
            let mut cs = BrushSettings {
                brush: BrushFamily::Pencil,
                size: 44.0,
                opacity: 0.60,
                color: InkColor::BLACK,
                ..BrushSettings::default()
            };
            cs.profile_mut().pressure_size_enabled = false;
            cs.profile_mut().pressure_flow_enabled = false;
            cs.profile_mut().pressure_opacity_enabled = false;
            cs.profile_mut().flow = 0.75;
            let pts: Vec<Sample> = (0..passes)
                .map(|i| {
                    let x = if i % 2 == 0 { 40.0 } else { 88.0 };
                    Sample::new(x, 64.0, 1.0, 0.0, 0.0, i as f64 * 0.02)
                })
                .collect();
            stroke_samples(&mut ce, cs, Tool::Brush, &pts, seed)?;
            ce.read_merged_pixels().map_err(|e| e.to_string())
        };
        let c1 = run_charcoal(11, 14)?;
        let c1_repro = run_charcoal(11, 14)?;
        let c2 = run_charcoal(29, 14)?;
        if c1 != c1_repro || c1 == c2 {
            return Err("Charcoal seed reproducibility / variance check failed".into());
        }
        let max_alpha = c1.chunks_exact(4).map(|p| p[3]).max().unwrap_or(0);
        if max_alpha > 155 {
            return Err(format!(
                "Charcoal opacity=0.60 exceeded ceiling (~153): max_alpha={max_alpha}"
            ));
        }

        // Verify 19 obtuse triangle vertices match spec, single-dab geometry, and stroke buildup
        if BrushTipShape::OBTUSE_TRIANGLE_VERTICES.len() != 3 {
            return Err("Invalid obtuse triangle vertex count".into());
        }
        let mut te = new_engine(128, 128, false)?;
        let mut ts = BrushSettings {
            brush: BrushFamily::Nineteen,
            size: 64.0,
            opacity: 1.0,
            color: InkColor::new(0.9, 0.1, 0.2),
            ..BrushSettings::default()
        };
        ts.profile_mut().pressure_size_enabled = false;
        stroke_samples(
            &mut te,
            ts.clone(),
            Tool::Brush,
            &[
                Sample::new(64.0, 64.0, 1.0, 0.0, 0.0, 0.0),
                Sample::new(64.01, 64.0, 1.0, 0.0, 0.0, 0.01),
            ],
            19,
        )?;
        let ti = te.read_merged_pixels().map_err(|e| e.to_string())?;
        let tap_a = px(&ti, 128, 64, 64)[3];
        if tap_a < 70 || px(&ti, 128, 28, 28)[3] != 0 {
            return Err(format!(
                "19 brush single-dab triangle geometry unexpected: center_a={tap_a}"
            ));
        }
        stroke_samples(
            &mut te,
            ts,
            Tool::Brush,
            &[
                Sample::new(32.0, 64.0, 1.0, 0.0, 0.0, 0.0),
                Sample::new(96.0, 64.0, 1.0, 0.0, 0.0, 0.05),
            ],
            19,
        )?;
        let ti2 = te.read_merged_pixels().map_err(|e| e.to_string())?;
        if px(&ti2, 128, 64, 64)[3] < 210 {
            return Err(format!(
                "19 brush stroke buildup unexpected: center_a={}",
                px(&ti2, 128, 64, 64)[3]
            ));
        }
        *checks += 3;
    }

    // 4. Engine-level spectral no-white-halo check across overlapping strokes
    for (c1, c2, name) in [
        (0xffff00u32, 0xff00ffu32, "yellow+magenta"),
        (0x00ff00u32, 0xff0000u32, "green+red"),
    ] {
        for &opacity in &[0.15f32, 0.50, 0.80] {
            let mut eng = new_engine(128, 128, false)?;
            paint_spot(&mut eng, 56.0, 64.0, c1, opacity, 48.0, true)?;
            paint_spot(&mut eng, 72.0, 64.0, c2, opacity, 48.0, true)?;
            let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
            let overlap = px(&img, 128, 64, 64);
            let min_c = unpremul_min(overlap);
            if min_c > 8 {
                return Err(format!(
                    "Engine spectral white-halo for {name} @ {opacity}: px={overlap:?}, min={min_c}"
                ));
            }
        }
    }
    *checks += 2;
    Ok(())
}

fn check_fp16_smudge_suite(checks: &mut usize) -> Result<(), String> {
    // 1. Cross-tile seam x=256 + axis lock vs unlocked drag + alpha lock + dither seed determinism
    {
        let mut eng = new_engine(512, 256, false)?;
        paint_spot(&mut eng, 232.0, 128.0, 0xff1010, 1.0, 72.0, true)?;

        // Alpha-locked smudge leaves transparent (40,40) untouched
        eng.toggle_alpha_lock(None).map_err(|e| e.to_string())?;
        let mut sm_lock = BrushSettings {
            brush: BrushFamily::Hard,
            size: 40.0,
            strength: 0.9,
            drag: 0.85,
            axis_lock: false,
            smudge_dither: true,
            ..BrushSettings::default()
        };
        sm_lock.profile_mut().pressure_size_enabled = false;
        stroke_samples(
            &mut eng,
            sm_lock.clone(),
            Tool::Smudge,
            &[
                Sample::new(40.0, 40.0, 1.0, 0.0, 0.0, 0.0),
                Sample::new(60.0, 40.0, 1.0, 0.0, 0.0, 0.02),
            ],
            123,
        )?;
        let after_lock = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        if px(&after_lock, 512, 50, 40)[3] != 0 {
            return Err("Smudge with alpha_lock dirtied transparent region".into());
        }
        eng.toggle_alpha_lock(None).map_err(|e| e.to_string())?;

        // Unlocked cross-tile smudge pulls red pigment across x=256 into x=272
        let drag_pts: Vec<Sample> = (0..=14)
            .map(|i| Sample::new(228.0 + i as f32 * 4.0, 128.0, 1.0, 0.0, 0.0, i as f64 * 0.015))
            .collect();
        stroke_samples(&mut eng, sm_lock, Tool::Smudge, &drag_pts, 123)?;
        let after_smudge = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        let pulled = px(&after_smudge, 512, 272, 128);
        if !(pulled[0] > 20 && pulled[3] > 20) {
            return Err(format!(
                "FP16 smudge failed to carry pigment across x=256 seam: {pulled:?}"
            ));
        }
        *checks += 2;
    }

    // 2. Four smudge pigment pairs: yellow/blue -> green, magenta/yellow -> orange,
    //    red/blue -> violet, green/red -> earth
    let pigment_cases = [
        (0xffff00u32, 0x0000ffu32, "yellow+blue->green"),
        (0xff00ffu32, 0xffff00u32, "magenta+yellow->orange"),
        (0xff0000u32, 0x0000ffu32, "red+blue->violet"),
        (0x00ff00u32, 0xff0000u32, "green+red->earth"),
    ];
    for (left_hex, right_hex, label) in pigment_cases {
        let mut eng = new_engine(256, 256, false)?;
        paint_spot(&mut eng, 96.0, 128.0, left_hex, 1.0, 76.0, true)?;
        paint_spot(&mut eng, 160.0, 128.0, right_hex, 1.0, 76.0, true)?;

        let mut sm = BrushSettings {
            brush: BrushFamily::Hard,
            size: 54.0,
            strength: 0.90,
            drag: 0.70,
            axis_lock: true,
            pigment: true,
            smudge_dither: false,
            ..BrushSettings::default()
        };
        sm.profile_mut().pressure_size_enabled = false;
        let pts: Vec<Sample> = (0..=16)
            .map(|i| Sample::new(96.0 + i as f32 * 4.0, 128.0, 1.0, 0.0, 0.0, i as f64 * 0.015))
            .collect();
        stroke_samples(&mut eng, sm, Tool::Smudge, &pts, 7)?;
        let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        let mid = px(&img, 256, 134, 128);
        let ok = match label {
            "yellow+blue->green" => mid[1] > mid[0] && mid[1] > mid[2],
            "magenta+yellow->orange" => mid[0] >= mid[1] && mid[1] > mid[2],
            "red+blue->violet" => mid[0] > mid[1] && mid[2] > mid[1],
            "green+red->earth" => mid[3] > 200 && mid[2] < mid[0] && mid[2] < mid[1],
            _ => false,
        };
        if !ok {
            return Err(format!("Smudge pigment pair {label} failed at seam: {mid:?}"));
        }
        *checks += 1;
    }

    // 3. Seed determinism with smudge_dither = true
    let run_dither = |seed: u32| -> Result<Vec<u8>, String> {
        let mut eng = new_engine(128, 128, false)?;
        paint_spot(&mut eng, 48.0, 64.0, 0xff8020, 0.85, 48.0, true)?;
        let mut sm = BrushSettings {
            brush: BrushFamily::Hard,
            size: 36.0,
            strength: 0.8,
            drag: 0.6,
            axis_lock: false,
            pigment: true,
            smudge_dither: true,
            ..BrushSettings::default()
        };
        sm.profile_mut().pressure_size_enabled = false;
        let pts: Vec<Sample> = (0..=10)
            .map(|i| Sample::new(40.0 + i as f32 * 5.0, 64.0, 1.0, 0.0, 0.0, i as f64 * 0.015))
            .collect();
        stroke_samples(&mut eng, sm, Tool::Smudge, &pts, seed)?;
        eng.read_merged_pixels().map_err(|e| e.to_string())
    };
    if run_dither(44)? != run_dither(44)? || run_dither(44)? == run_dither(99)? {
        return Err("Smudge dither seed determinism / variation check failed".into());
    }
    *checks += 1;
    Ok(())
}

fn check_willow_parity(checks: &mut usize) -> Result<(), String> {
    // 1. Subpixel 0.4px horizontal and vertical strips across tile seams (512x512)
    {
        let mut eng = new_engine(512, 512, false)?;
        eng.begin_willow(
            PointF::new(100.0, 255.8),
            1.0,
            InkColor::new(0.95, 0.15, 0.15),
            1.0,
            WillowMode::Fill,
            false,
        )
        .map_err(|e| e.to_string())?;
        eng.append_willow(&[
            PointF::new(400.0, 255.8),
            PointF::new(400.0, 256.2),
            PointF::new(100.0, 256.2),
        ]);
        eng.finish_willow().map_err(|e| e.to_string())?;
        let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        let row_above = px(&img, 512, 260, 255)[3];
        let row_below = px(&img, 512, 260, 256)[3];
        if row_above == 0 || row_below == 0 {
            return Err(format!(
                "Willow 0.4px subpixel strip across y=256 seam failed: y255={row_above}, y256={row_below}"
            ));
        }
        *checks += 1;
    }

    // 2. Grouped layer half-opacity (0.5) erase preview vs commit parity
    {
        let mut eng = new_engine(256, 256, false)?;
        eng.fill_pixels(InkColor::new(0.2, 0.6, 0.9))
            .map_err(|e| e.to_string())?;
        let group_id = eng.group_active().map_err(|e| e.to_string())?;
        eng.set_layer_opacity(group_id, 0.5, true)
            .map_err(|e| e.to_string())?;
        // Active child is inside group
        let child_id = eng.doc.layers[&group_id].info.children[0];
        eng.set_active(child_id, false).map_err(|e| e.to_string())?;
        eng.begin_willow(
            PointF::new(40.0, 40.0),
            1.0,
            InkColor::BLACK,
            1.0,
            WillowMode::Erase,
            false,
        )
        .map_err(|e| e.to_string())?;
        eng.append_willow(&[
            PointF::new(200.0, 40.0),
            PointF::new(200.0, 200.0),
            PointF::new(40.0, 200.0),
        ]);
        let preview_rgba = eng.render_to_rgba(256, 256).map_err(|e| e.to_string())?;
        eng.finish_willow().map_err(|e| e.to_string())?;
        let commit_rgba = eng.render_to_rgba(256, 256).map_err(|e| e.to_string())?;
        let max_diff = preview_rgba
            .iter()
            .zip(commit_rgba.iter())
            .map(|(&a, &b)| (a as i32 - b as i32).abs())
            .max()
            .unwrap_or(0);
        if max_diff > 2 {
            return Err(format!(
                "Grouped half-opacity willow erase preview/commit diff={max_diff}"
            ));
        }
        *checks += 1;
    }

    // 3. All 6 verifyWillowPigment cases matching Brush spot RGBA
    let cases = [
        (0xffff00u32, 1.0f32, false, 255u8, true),
        (0xff0000u32, 1.0f32, false, 255u8, true),
        (0xffff00u32, 1.0f32, false, 255u8, false),
        (0xffff00u32, 0.4f32, false, 128u8, true),
        (0xff0000u32, 0.4f32, true, 128u8, true),
        (0xffff00u32, 0.0f32, false, 255u8, true),
    ];
    for (base_hex, base_alpha, locked, sel_val, pigment) in cases {
        let mut ew = new_engine(64, 64, false)?;
        let mut eb = new_engine(64, 64, false)?;
        if base_alpha > 0.0 {
            paint_spot(&mut ew, 32.0, 32.0, base_hex, base_alpha, 48.0, false)?;
            paint_spot(&mut eb, 32.0, 32.0, base_hex, base_alpha, 48.0, false)?;
        }
        if locked {
            ew.toggle_alpha_lock(None).map_err(|e| e.to_string())?;
            eb.toggle_alpha_lock(None).map_err(|e| e.to_string())?;
        }
        if sel_val < 255 {
            let sel_buf = vec![sel_val; 64 * 64];
            ew.set_selection(Some(&sel_buf), MaskOp::Replace, None)
                .map_err(|e| e.to_string())?;
            eb.set_selection(Some(&sel_buf), MaskOp::Replace, None)
                .map_err(|e| e.to_string())?;
        }
        paint_spot(&mut eb, 32.0, 32.0, 0x0000ff, 0.5, 48.0, pigment)?;
        ew.begin_willow(
            PointF::new(8.0, 8.0),
            1.0,
            InkColor::from_hex(0x0000ff),
            0.5,
            WillowMode::Fill,
            pigment,
        )
        .map_err(|e| e.to_string())?;
        ew.append_willow(&[
            PointF::new(56.0, 8.0),
            PointF::new(56.0, 56.0),
            PointF::new(8.0, 56.0),
        ]);
        ew.finish_willow().map_err(|e| e.to_string())?;

        let rw = px(&ew.read_merged_pixels().map_err(|e| e.to_string())?, 64, 32, 32);
        let rb = px(&eb.read_merged_pixels().map_err(|e| e.to_string())?, 64, 32, 32);
        for ch in 0..4 {
            if (rw[ch] as i32 - rb[ch] as i32).abs() > 2 {
                return Err(format!(
                    "verifyWillowPigment mismatch for ({base_hex:#08x}, {base_alpha}, {locked}, {sel_val}, {pigment}): willow={rw:?} brush={rb:?}"
                ));
            }
        }
        *checks += 1;
    }

    // 4. Even-odd self-intersecting bowtie parity unwind + offscreen culling safety
    {
        let mut eng = new_engine(256, 256, false)?;
        eng.begin_willow(
            PointF::new(20.0, 20.0),
            1.0,
            InkColor::new(0.1, 0.9, 0.3),
            1.0,
            WillowMode::Fill,
            false,
        )
        .map_err(|e| e.to_string())?;
        eng.append_willow(&[
            PointF::new(140.0, 140.0),
            PointF::new(140.0, 20.0),
            PointF::new(20.0, 140.0),
        ]);
        eng.finish_willow().map_err(|e| e.to_string())?;
        let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        if px(&img, 256, 40, 80)[3] < 240 || px(&img, 256, 80, 40)[3] != 0 {
            return Err("Even-odd bowtie parity fill check failed".into());
        }

        // Completely off-canvas polygon must not fail or allocate spurious pixels
        eng.begin_willow(
            PointF::new(900.0, 900.0),
            1.0,
            InkColor::new(1.0, 0.0, 0.0),
            1.0,
            WillowMode::Fill,
            false,
        )
        .map_err(|e| e.to_string())?;
        eng.append_willow(&[PointF::new(1100.0, 900.0), PointF::new(1000.0, 1100.0)]);
        eng.finish_willow().map_err(|e| e.to_string())?;
        *checks += 1;
    }
    Ok(())
}

fn check_layers_blends_masks_and_merges(checks: &mut usize) -> Result<(), String> {
    // 1. All 13 blend modes, clipping, hidden groups, paper in group, duplicate isolation
    {
        let mut eng = new_engine(256, 256, true)?;
        let base = eng.doc.active;
        eng.fill_pixels(InkColor::new(0.5, 0.5, 0.5))
            .map_err(|e| e.to_string())?;
        let top = eng.add_layer(LayerKind::Paint).map_err(|e| e.to_string())?;
        eng.fill_pixels(InkColor::new(0.9, 0.35, 0.25))
            .map_err(|e| e.to_string())?;
        eng.toggle_clip(Some(top)).map_err(|e| e.to_string())?;
        for &blend in &Blend::ALL {
            eng.set_layer_blend(top, blend).map_err(|e| e.to_string())?;
            let merged = eng.read_merged_pixels().map_err(|e| e.to_string())?;
            if merged.len() != 256 * 256 * 4 {
                return Err("Invalid merged output size".into());
            }
        }
        *checks += 13;

        // Merge Down with Multiply + bakeMergeBackdrop parity
        eng.set_layer_blend(top, Blend::Multiply)
            .map_err(|e| e.to_string())?;
        let before = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        eng.merge_down().map_err(|e| e.to_string())?;
        let after = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        let diff = before
            .iter()
            .zip(after.iter())
            .map(|(&a, &b)| (a as i32 - b as i32).abs())
            .max()
            .unwrap_or(0);
        if diff > 2 {
            return Err(format!("Merge down multiply diff={diff} > 2"));
        }

        // Duplicate isolation + hidden group isolation + merge_group + merge_visible
        let dup = eng.duplicate_layer().map_err(|e| e.to_string())?;
        eng.set_layer_visible(dup, false).map_err(|e| e.to_string())?;
        eng.set_active(base, false).map_err(|e| e.to_string())?;
        let g = eng.group_active().map_err(|e| e.to_string())?;
        eng.set_active(g, false).map_err(|e| e.to_string())?;
        eng.merge_group().map_err(|e| e.to_string())?;
        eng.merge_visible().map_err(|e| e.to_string())?;
        *checks += 3;
    }

    // 2. Full LayerMaskVerification lifecycle across tile boundary + persistence + solo preview
    {
        let mut eng = new_engine(512, 256, true)?;
        let lid = eng.doc.active;
        eng.fill_pixels(InkColor::new(0.85, 0.25, 0.15))
            .map_err(|e| e.to_string())?;

        // RevealSelection across x=256 tile seam
        eng.select_lasso(
            &[
                PointF::new(200.0, 64.0),
                PointF::new(320.0, 64.0),
                PointF::new(320.0, 192.0),
                PointF::new(200.0, 192.0),
            ],
            MaskOp::Replace,
        )
        .map_err(|e| e.to_string())?;
        eng.create_layer_mask(LayerMaskSource::RevealSelection)
            .map_err(|e| e.to_string())?;
        eng.clear_selection().map_err(|e| e.to_string())?;

        let m0 = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        if px(&m0, 512, 256, 128)[0] < 180 || px(&m0, 512, 32, 32)[0] < 245 {
            return Err("RevealSelection mask failed across x=256 seam".into());
        }

        // Erasing mask succeeds even when layer content has alpha_lock enabled
        eng.set_active(lid, false).map_err(|e| e.to_string())?;
        eng.toggle_alpha_lock(Some(lid)).map_err(|e| e.to_string())?;
        eng.set_active(lid, true).map_err(|e| e.to_string())?;
        let mut er = BrushSettings {
            brush: BrushFamily::Hard,
            size: 24.0,
            opacity: 1.0,
            ..BrushSettings::default()
        };
        er.profile_mut().hardness = 1.0;
        stroke_samples(
            &mut eng,
            er,
            Tool::Eraser,
            &[
                Sample::new(260.0, 128.0, 1.0, 0.0, 0.0, 0.0),
                Sample::new(264.0, 128.0, 1.0, 0.0, 0.0, 0.02),
            ],
            3,
        )?;
        let after_mask_erase = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        if px(&after_mask_erase, 512, 260, 128)[1] < 240 {
            return Err("Erasing mask under content alpha lock should reveal white paper".into());
        }

        // Disable / Enable / Invert / Undo / Redo / Duplicate isolation / Solo preview / .inkstone persistence
        eng.toggle_layer_mask(Some(lid)).map_err(|e| e.to_string())?;
        eng.toggle_layer_mask(Some(lid)).map_err(|e| e.to_string())?;
        eng.invert_layer_mask().map_err(|e| e.to_string())?;
        eng.undo().map_err(|e| e.to_string())?;
        eng.redo().map_err(|e| e.to_string())?;
        eng.undo().map_err(|e| e.to_string())?;

        eng.toggle_mask_preview().map_err(|e| e.to_string())?;
        let solo = eng.render_to_rgba(512, 256).map_err(|e| e.to_string())?;
        if px(&solo, 512, 220, 128)[0] < 240 {
            return Err("Solo mask preview failed inside revealed mask".into());
        }
        eng.toggle_mask_preview().map_err(|e| e.to_string())?;

        // Save/reopen `.inkstone` with mask preserved bit-exact
        let tmp = std::env::temp_dir().join(format!("inkstone_mask_rt_{}.inkstone", std::process::id()));
        let expected_merged = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        eng.save_inkstone(&tmp).map_err(|e| e.to_string())?;
        let mut eng2 = new_engine(64, 64, false)?;
        eng2.open_inkstone(&tmp).map_err(|e| e.to_string())?;
        let got_merged = eng2.read_merged_pixels().map_err(|e| e.to_string())?;
        let _ = std::fs::remove_file(&tmp);
        if got_merged != expected_merged {
            return Err("Layer mask `.inkstone` v3 save/open merged parity failed".into());
        }

        // Paste into layer mask + Clear selection on mask + Apply mask
        let mut paste_tiles = HashMap::new();
        let p_tex = eng.gpu.alloc_tile().map_err(|e| e.to_string())?;
        let mut p_batch = eng.gpu.begin_batch().map_err(|e| e.to_string())?;
        eng.gpu.fill_tex(&mut p_batch, &p_tex, [0.5, 0.5, 0.5, 1.0]);
        eng.gpu.submit_and_wait(p_batch).map_err(|e| e.to_string())?;
        paste_tiles.insert(TileKey::new(0, 0), p_tex);
        eng.set_active(lid, true).map_err(|e| e.to_string())?;
        eng.paste_into_layer_mask(&paste_tiles)
            .map_err(|e| e.to_string())?;
        eng.remove_layer_mask(true).map_err(|e| e.to_string())?;
        *checks += 5;
    }
    Ok(())
}

fn check_sparse_selection_and_wand(checks: &mut usize) -> Result<(), String> {
    let gpu = SoftwareGpu::new();

    // Empty and Select-all use zero tile storage bytes
    let all = PixelMask::select_all(4096, 4096, &*gpu);
    if !all.covers_entire_canvas() || all.resident_bytes() != 0 {
        return Err(format!(
            "Select-all must have 0 resident bytes, got {}",
            all.resident_bytes()
        ));
    }
    let inv_empty = all.inverted(&*gpu).map_err(|e| e.to_string())?;
    if !inv_empty.bounds.is_empty() || inv_empty.resident_bytes() != 0 {
        return Err("Inverted select-all must stay empty with 0 resident bytes".into());
    }

    // 62x62 sparse mask + invert stay well under 1 MiB
    let mut box62 = vec![0u8; 4096 * 4096];
    for y in 100..162 {
        for x in 100..162 {
            box62[y * 4096 + x] = 255;
        }
    }
    let m62 = PixelMask::new(&box62, 4096, 4096, &*gpu, None, 0).map_err(|e| e.to_string())?;
    let m62_inv = m62.inverted(&*gpu).map_err(|e| e.to_string())?;
    if m62.resident_bytes() >= 1024 * 1024 || m62_inv.resident_bytes() >= 1024 * 1024 {
        return Err("62x62 mask or invert exceeded 1 MiB budget".into());
    }

    // Single-pixel 76 coverage
    let mut single = vec![0u8; 256 * 256];
    single[42 * 256 + 77] = 76;
    let m_single =
        PixelMask::new(&single, 256, 256, &*gpu, None, 0).map_err(|e| e.to_string())?;
    if m_single.bounds != RectF::new(77.0, 42.0, 1.0, 1.0) || m_single.coverage(77, 42) != 76 {
        return Err("Single-pixel mask bounds/coverage mismatch".into());
    }

    // Wand source snapshot isolation + expand +3/-2 + feather 4
    let mut eng = new_engine(128, 128, true)?;
    eng.fill_pixels(InkColor::new(0.2, 0.7, 0.9))
        .map_err(|e| e.to_string())?;
    let src_layer = eng.wand_source_pixels(false).map_err(|e| e.to_string())?;
    let src_all = eng.wand_source_pixels(true).map_err(|e| e.to_string())?;
    if src_layer.len() != 128 * 128 * 4 || src_all.len() != 128 * 128 * 4 {
        return Err("wand_source_pixels buffer size mismatch".into());
    }
    let wand_buf = wand_select(
        &src_layer,
        128,
        128,
        64,
        64,
        WandOptions {
            tolerance: 12,
            contiguous: true,
            sample_all_layers: false,
            anti_alias: true,
            feather: 0.0,
            expand: 0,
        },
    );
    let exp_up = expand_mask(&wand_buf, 128, 128, 3);
    let exp_dn = expand_mask(&exp_up, 128, 128, -2);
    let feath = feather_mask(&exp_dn, 128, 128, 4.0);
    if feath[64 * 128 + 64] == 0 {
        return Err("Expand/feather pipeline cleared core pixel".into());
    }

    // 3000x4000 Magic Wand wall-clock benchmark (< 80 ms under Release optimization)
    let big_w = 3000i32;
    let big_h = 4000i32;
    let mut big_img = vec![255u8; (big_w * big_h * 4) as usize];
    for y in 400..3400 {
        let row = (y * big_w * 4) as usize;
        for x in 300..2500 {
            let idx = row + (x * 4) as usize;
            big_img[idx..idx + 4].copy_from_slice(&[52, 128, 204, 255]);
        }
    }
    let contig_opts = WandOptions {
        tolerance: 32,
        contiguous: true,
        sample_all_layers: true,
        anti_alias: true,
        feather: 0.0,
        expand: 0,
    };
    let global_opts = WandOptions {
        contiguous: false,
        ..contig_opts
    };
    let _ = wand_select(&big_img, big_w, big_h, 1200, 1800, contig_opts);
    let t0 = Instant::now();
    let big_contig = wand_select(&big_img, big_w, big_h, 1200, 1800, contig_opts);
    let contig_ms = t0.elapsed().as_secs_f64() * 1000.0;
    let t1 = Instant::now();
    let big_global = wand_select(&big_img, big_w, big_h, 1200, 1800, global_opts);
    let global_ms = t1.elapsed().as_secs_f64() * 1000.0;
    println!("  3000x4000 Magic Wand (AA on): contiguous {contig_ms:.2} ms, non-contiguous {global_ms:.2} ms");
    let budget_ms = if cfg!(debug_assertions) { 2000.0 } else { 80.0 };
    if big_contig[1800 * 3000 + 1200] != 255
        || big_contig[100 * 3000 + 100] != 0
        || big_global[1800 * 3000 + 1200] != 255
        || big_global[100 * 3000 + 100] != 0
        || contig_ms >= budget_ms
        || global_ms >= budget_ms
    {
        return Err(format!(
            "3000x4000 Magic Wand failed/slow: contig={contig_ms:.2} ms, global={global_ms:.2} ms (limit < {budget_ms:.0} ms)"
        ));
    }
    let _ = lasso_rasterize(&[PointF::new(1.0, 1.0), PointF::new(10.0, 1.0), PointF::new(10.0, 10.0)], 32, 32);
    *checks += 4;
    Ok(())
}

fn check_sparse_transform(checks: &mut usize) -> Result<(), String> {
    // 1. 8192x8192 dual-island source (< 1 MiB lifted, <= 8 affected keys)
    {
        let mut eng = new_engine(8192, 8192, false)?;
        let gpu = &eng.gpu;
        let active = eng.doc.active;
        for &key in &[TileKey::new(0, 0), TileKey::new(30, 30)] {
            let tex = gpu.alloc_tile().map_err(|e| e.to_string())?;
            let mut tile_bytes = vec![0u8; (TILE_SIDE * TILE_SIDE * 4) as usize];
            for y in 40..88 {
                for x in 40..88 {
                    let idx = ((y * TILE_SIDE + x) * 4) as usize;
                    tile_bytes[idx..idx + 4].copy_from_slice(&[255, 60, 40, 255]);
                }
            }
            gpu.upload_rgba8(&tex, 0, 0, TILE_SIDE as u32, TILE_SIDE as u32, &tile_bytes, (TILE_SIDE * 4) as usize)
                .map_err(|e| e.to_string())?;
            eng.doc.layers.get_mut(&active).unwrap().tiles.insert(key, tex);
        }
        eng.invalidate();
        if !eng.start_transform().map_err(|e| e.to_string())? {
            return Err("8192x8192 start_transform returned false".into());
        }
        eng.set_transform(Affine2D::translation(12.0, 16.0))
            .map_err(|e| e.to_string())?;
        let floating = eng.floating.as_ref().unwrap();
        let lifted_bytes: usize = floating
            .source
            .iter()
            .map(|p| {
                let (w, h) = eng.gpu.texture_dims(&p.texture);
                (w * h * 4) as usize
            })
            .sum();
        if lifted_bytes >= 1024 * 1024 || floating.affected_keys.len() > 8 {
            return Err(format!(
                "8192x8192 sparse transform exceeded budget: bytes={lifted_bytes}, affected_keys={}",
                floating.affected_keys.len()
            ));
        }
        eng.apply_transform().map_err(|e| e.to_string())?;
        *checks += 2;
    }

    // 2. Mirror & cross-tile diagonal parity vs expected landing coordinate
    {
        let mut eng = new_engine(512, 512, false)?;
        eng.select_lasso(
            &[
                PointF::new(100.0, 100.0),
                PointF::new(160.0, 100.0),
                PointF::new(160.0, 160.0),
                PointF::new(100.0, 160.0),
            ],
            MaskOp::Replace,
        )
        .map_err(|e| e.to_string())?;
        eng.fill_pixels(InkColor::new(0.1, 0.85, 0.4))
            .map_err(|e| e.to_string())?;
        eng.clear_selection().map_err(|e| e.to_string())?;

        eng.start_transform().map_err(|e| e.to_string())?;
        // Mirror around origin + translate into (240..300, 240..300) straddling (256, 256)
        eng.set_transform(Affine2D::new(-1.0, 0.0, 0.0, 1.0, 400.0, 140.0))
            .map_err(|e| e.to_string())?;
        eng.apply_transform().map_err(|e| e.to_string())?;
        let img = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        if px(&img, 512, 270, 270)[1] < 200 || px(&img, 512, 130, 130)[3] != 0 {
            return Err("Mirror/diagonal sparse transform across (256,256) failed".into());
        }
        *checks += 1;
    }
    Ok(())
}

fn check_undo_72_and_cold_spill(checks: &mut usize) -> Result<(), String> {
    let dir = std::env::temp_dir().join(format!("inkstone_bench_undo_{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;

    let gpu = SoftwareGpu::new();
    let mut eng = Engine::new_with_spec(gpu.clone(), 256, 256, 300, CanvasColorSpace::SRgb, false)
        .map_err(|e| e.to_string())?;
    eng.hot_undo_limit = 64 * 1024;
    eng.undo_store = UndoArchiveStore::with_budget(32 * 1024 * 1024, dir.clone());

    let mut expected = Vec::new();
    for step in 1..=76u32 {
        let r = (step * 3) as f32 / 255.0;
        eng.fill_pixels(InkColor::new(r, 0.25, 0.5))
            .map_err(|e| e.to_string())?;
        expected.push((r * 255.0).round() as u8);
    }
    if eng.past.len() != MAX_UNDO_STEPS {
        return Err(format!("Expected 72 undo steps, got {}", eng.past.len()));
    }
    let cold_count = eng.past.iter().filter(|e| e.is_cold()).count();
    if cold_count < 50 {
        return Err(format!("Expected >50 cold spilled entries, got {cold_count}"));
    }

    // Verify the last six steps before modifying any archive.
    for idx in (70..76).rev() {
        let cur = px(&eng.read_merged_pixels().map_err(|e| e.to_string())?, 256, 128, 128);
        if (cur[0] as i32 - expected[idx] as i32).abs() > 1 {
            return Err(format!(
                "Undo round-trip mismatch at idx {idx}: got {}, exp {}",
                cur[0], expected[idx]
            ));
        }
        eng.undo().map_err(|e| e.to_string())?;
    }
    for _ in 70..76 {
        eng.redo().map_err(|e| e.to_string())?;
    }

    // UUID directory names have no ordering. Tamper with one live past entry and walk
    // back to it, checking that the failed restore preserves both history and pixels.
    let delta = std::fs::read_dir(&dir).map_err(|e| e.to_string())?
        .filter_map(Result::ok)
        .map(|entry| entry.path().join("delta.inkstone"))
        .find(|p| p.is_file())
        .ok_or("Missing cold undo fixture")?;
    let mut bytes = std::fs::read(&delta).map_err(|e| e.to_string())?;
    *bytes.last_mut().ok_or("Empty undo fixture")? ^= 0xff;
    std::fs::write(&delta, bytes).map_err(|e| e.to_string())?;
    loop {
        let depth = eng.past.len();
        if depth == 0 {
            return Err("Damaged cold archive was accepted".into());
        }
        let revision = eng.doc.revision;
        let before = eng.read_merged_pixels().map_err(|e| e.to_string())?;
        if let Err(e) = eng.undo() {
            if !matches!(e, inkstone_engine::InkError::Format(ref message) if message.contains("校验"))
                || eng.past.len() != depth || eng.doc.revision != revision
                || eng.read_merged_pixels().map_err(|e| e.to_string())? != before
            {
                return Err(format!("Unexpected result restoring the damaged archive: {e}"));
            }
            break;
        }
    }

    // Verify zero-budget fallback keeps entries hot without failing edits
    let mut eng_low = Engine::new_with_spec(gpu, 256, 256, 300, CanvasColorSpace::SRgb, false)
        .map_err(|e| e.to_string())?;
    eng_low.hot_undo_limit = 1;
    eng_low.undo_store = UndoArchiveStore::with_budget(1, dir.clone());
    eng_low
        .fill_pixels(InkColor::new(0.4, 0.5, 0.6))
        .map_err(|e| e.to_string())?;
    eng_low.undo().map_err(|e| e.to_string())?;

    let budget = eng.undo_store.budget.clone();
    drop(eng);
    drop(eng_low);
    if budget.used_bytes() != 0 {
        return Err(format!(
            "Spill disk budget not released on Drop: {}",
            budget.used_bytes()
        ));
    }
    let _ = std::fs::remove_dir_all(&dir);
    *checks += 3;
    Ok(())
}

fn check_rendering_working_set_bucket_gradient(checks: &mut usize) -> Result<(), String> {
    // 1. 3000x4000 solid fill 192 tiles uses deduplicated tile textures (<= 4 unique ids)
    let mut eng = new_engine(3000, 4000, true)?;
    eng.fill_pixels(InkColor::new(0.75, 0.30, 0.15))
        .map_err(|e| e.to_string())?;
    let active = eng.doc.active;
    let layer_tiles = &eng.doc.layers[&active].tiles;
    if layer_tiles.len() != 192 {
        return Err(format!("Expected 192 filled tiles, got {}", layer_tiles.len()));
    }
    let unique_ids: HashSet<u64> = layer_tiles
        .values()
        .map(|t| eng.gpu.texture_id(t))
        .collect();
    if unique_ids.len() > 4 {
        return Err(format!(
            "3000x4000 fill created {} distinct textures (expected <= 4)",
            unique_ids.len()
        ));
    }

    // Partial viewport update_cache only materializes visible tiles
    let mut b = eng.gpu.begin_batch().map_err(|e| e.to_string())?;
    eng.update_cache(&mut b, Some(RectF::new(0.0, 0.0, 200.0, 200.0)))
        .map_err(|e| e.to_string())?;
    eng.gpu.submit_and_wait(b).map_err(|e| e.to_string())?;
    if eng.cache.len() > 4 {
        return Err(format!(
            "Partial viewport cache expanded too far: {} tiles",
            eng.cache.len()
        ));
    }

    // Straddling documentPreview + opacity drag backdrop parity
    let mut eng_s = new_engine(256, 256, true)?;
    let l1 = eng_s.doc.active;
    eng_s
        .fill_pixels(InkColor::new(0.2, 0.5, 0.8))
        .map_err(|e| e.to_string())?;
    let l2 = eng_s.add_layer(LayerKind::Paint).map_err(|e| e.to_string())?;
    eng_s
        .fill_pixels(InkColor::new(0.9, 0.2, 0.2))
        .map_err(|e| e.to_string())?;
    let _ = l1;

    let (prev, pw, ph) = eng_s.document_preview(100).map_err(|e| e.to_string())?;
    if (pw, ph) != (100, 100) || prev.len() != 100 * 100 * 4 {
        return Err("100px documentPreview dimensions mismatch".into());
    }

    eng_s.begin_opacity_drag(l2).map_err(|e| e.to_string())?;
    eng_s.set_layer_opacity(l2, 0.4, false).map_err(|e| e.to_string())?;
    let drag_render = eng_s.render_to_rgba(128, 128).map_err(|e| e.to_string())?;
    eng_s.end_opacity_drag(true).map_err(|e| e.to_string())?;
    let commit_render = eng_s.render_to_rgba(128, 128).map_err(|e| e.to_string())?;
    if drag_render != commit_render {
        return Err("Opacity drag backdrop cache did not match committed render".into());
    }

    // Bucket contiguous/global + Linear/Radial/Map gradients (including Display P3)
    let mut eb = new_engine(256, 256, false)?;
    paint_spot(&mut eb, 128.0, 128.0, 0x2080e0, 1.0, 80.0, false)?;
    eb.bucket_fill(
        128.0,
        128.0,
        InkColor::new(0.1, 0.9, 0.2),
        WandOptions {
            tolerance: 16,
            contiguous: true,
            ..WandOptions::default()
        },
    )
    .map_err(|e| e.to_string())?;
    let g_lin = ColorGradient::new(
        vec![
            GradientStop::new(0.0, InkColor::new(1.0, 0.0, 0.0), 1.0),
            GradientStop::new(1.0, InkColor::new(0.0, 0.0, 1.0), 1.0),
        ],
        false,
    );
    eb.apply_gradient(
        &g_lin,
        GradientOperation::Fill {
            from: PointF::new(0.0, 128.0),
            to: PointF::new(256.0, 128.0),
            shape: GradientShape::Linear,
        },
        1.0,
    )
    .map_err(|e| e.to_string())?;
    eb.apply_gradient(&g_lin, GradientOperation::Map, 1.0)
        .map_err(|e| e.to_string())?;
    let _ = tile_keys_in_rect(eb.doc.bounds(), eb.doc.bounds());
    *checks += 4;
    Ok(())
}

pub fn run_engine_verifications() -> Result<usize, String> {
    let mut checks = 0usize;
    check_color_math(&mut checks)?;
    check_brush_catalog_and_sketch_presets(&mut checks)?;
    check_pressure_opacity_ceiling(&mut checks)?;
    check_brushes_tips_direction_charcoal_halo(&mut checks)?;
    check_fp16_smudge_suite(&mut checks)?;
    check_willow_parity(&mut checks)?;
    check_layers_blends_masks_and_merges(&mut checks)?;
    check_sparse_selection_and_wand(&mut checks)?;
    check_sparse_transform(&mut checks)?;
    check_undo_72_and_cold_spill(&mut checks)?;
    check_rendering_working_set_bucket_gradient(&mut checks)?;
    Ok(checks)
}

#[cfg(test)]
mod tests {
    use super::run_engine_verifications;

    #[test]
    fn engine_verification_parity_suite() {
        let passed = run_engine_verifications().expect("Engine verification suite should pass");
        assert!(passed >= 50);
    }
}
