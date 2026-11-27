//! Headless Direct3D 12 performance benchmark matching `InkStone macOS/README.md`
//! and `Tests/Verification.swift` (`benchmark(_ gpu:)`).
//!
//! Canvas: 3000x4000 (2 full paint layers + paper = 192 tiles/layer), Display P3, spectral on,
//! 2 samples/frame, brush/smudge + dirty tile composite + 2048x1800 offscreen display render
//! (`zoom=0.212`, `offset=(194, 26)`, `dpi=2.0`) + GPU fence sync without CPU readback.
//! Measures 8 warmup + 120 timed frames per tool and computes P50/P95/P99 latencies.

use std::time::Instant;

use inkstone_engine::{
    types::tile_keys_in_rect, BrushFamily, BrushSettings, CanvasColorSpace, D3D12Engine,
    InkColor, LayerKind, Sample, StrokeSampler, Tool, Viewport,
};
use inkstone_gpu::{GpuInfo, TextureFormat};

use crate::stats::{duration_ms, summarize_ms, LatencySummary};

#[derive(Debug, Clone)]
pub struct BenchmarkRowResult {
    pub label: String,
    pub brush: BrushFamily,
    pub tool: Tool,
    pub size_px: f32,
    pub summary: LatencySummary,
}

#[derive(Debug, Clone)]
pub struct BenchmarkSuiteResult {
    pub gpu_info: GpuInfo,
    pub rows: Vec<BenchmarkRowResult>,
    pub working_raster_tiles: usize,
    pub composited_tiles: usize,
}

fn fill_active_test_layer(engine: &mut D3D12Engine, split_x: i32) -> Result<(), String> {
    let bounds = engine.doc.bounds();
    let keys = tile_keys_in_rect(bounds, bounds);
    let mut batch = engine.gpu.ctx.begin_batch();
    let mut new_tiles = Vec::with_capacity(keys.len());
    for key in keys {
        let tex = engine.gpu.ctx.create_document_tile().map_err(|e| e.to_string())?;
        let color = if key.x < split_x {
            [0.82f32, 0.24, 0.16, 1.0]
        } else {
            [0.12f32, 0.35, 0.77, 1.0]
        };
        batch.fill_texture(&tex, color);
        new_tiles.push((key, tex));
    }
    batch.submit_and_wait().map_err(|e| e.to_string())?;

    let active = engine.doc.active;
    if let Some(layer) = engine.doc.layers.get_mut(&active) {
        for (key, tex) in new_tiles {
            layer.tiles.insert(key, tex);
        }
    }
    engine.invalidate();
    Ok(())
}

pub fn run_rtx5070ti_benchmark() -> Result<BenchmarkSuiteResult, String> {
    let mut engine = D3D12Engine::create_hardware(
        3000,
        4000,
        300,
        CanvasColorSpace::DisplayP3,
        true,
    )
    .map_err(|e| format!("Failed creating 3000x4000 D3D12Engine: {e}"))?;

    let gpu_info = engine.gpu.ctx.info().clone();

    fill_active_test_layer(&mut engine, 6)?;

    let _second_layer = engine
        .add_layer(LayerKind::Paint)
        .map_err(|e| format!("Failed adding second paint layer: {e}"))?;
    fill_active_test_layer(&mut engine, 6)?;

    engine.viewport = Viewport {
        offset_x: 194.0,
        offset_y: 26.0,
        zoom: 0.212,
        rotation: 0.0,
        dpi_scale_x: 2.0,
        dpi_scale_y: 2.0,
        ..Viewport::default()
    };

    let target = engine
        .gpu
        .ctx
        .create_texture(2048, 1800, TextureFormat::Bgra8Unorm, true)
        .map_err(|e| format!("Failed creating 2048x1800 offscreen Bgra8Unorm target: {e}"))?;

    // Warm up caches and shaders identically to macOS `try frame()`.
    engine
        .render_to_texture(&target)
        .map_err(|e| format!("Warmup render_to_texture failed: {e}"))?;

    let specs: [(&str, BrushFamily, Tool, f32); 8] = [
        ("硬边圆", BrushFamily::Hard, Tool::Brush, 64.0),
        ("喷枪", BrushFamily::Air, Tool::Brush, 128.0),
        ("19 号笔刷", BrushFamily::Nineteen, Tool::Brush, 19.0),
        ("实感鬃毛", BrushFamily::Bristle, Tool::Brush, 70.0),
        ("石墨铅笔", BrushFamily::Pencil, Tool::Brush, 10.0),
        ("双轴涂抹", BrushFamily::Hard, Tool::Smudge, 96.0),
        ("大笔尖鬃毛", BrushFamily::Bristle, Tool::Brush, 512.0),
        ("大笔尖涂抹", BrushFamily::Hard, Tool::Smudge, 512.0),
    ];

    let mut rows = Vec::with_capacity(specs.len());

    for (index, &(label, brush, tool, size)) in specs.iter().enumerate() {
        let settings = BrushSettings {
            brush,
            size,
            color: InkColor::from_hex(0xe9b843),
            pigment: true,
            ..BrushSettings::default()
        };
        let mut sampler = StrokeSampler::new(settings.clone(), tool);
        let started = engine
            .begin_stroke(settings, tool, Some((index as u32) + 1))
            .map_err(|e| format!("begin_stroke failed for {label}: {e}"))?;
        if !started {
            return Err(format!("begin_stroke returned false for {label}"));
        }

        let mut samples_ms = Vec::with_capacity(120);
        for f in 0..128 {
            let t0 = Instant::now();
            let mut dabs = Vec::new();
            for j in 0..2 {
                let t = ((f * 2 + j) as f64) / 255.0;
                let x = (640.0 + 1690.0 * t) as f32;
                let y = (1580.0 + 120.0 * (t * 11.0).sin() + (index as f64) * 10.0) as f32;
                let pressure = (0.55 + 0.38 * (t * 4.1).sin()) as f32;
                dabs.extend(sampler.input(Sample::new(x, y, pressure, 0.2, 0.3, t)));
            }
            engine
                .paint_dabs(&dabs)
                .map_err(|e| format!("paint_dabs failed for {label} frame {f}: {e}"))?;
            engine
                .render_to_texture(&target)
                .map_err(|e| format!("render_to_texture failed for {label} frame {f}: {e}"))?;
            let ms = duration_ms(t0.elapsed());
            if f >= 8 {
                samples_ms.push(ms);
            }
        }
        engine
            .end_stroke()
            .map_err(|e| format!("end_stroke failed for {label}: {e}"))?;

        let summary = summarize_ms(&samples_ms);
        rows.push(BenchmarkRowResult {
            label: label.to_string(),
            brush,
            tool,
            size_px: size,
            summary,
        });
    }

    let working_raster_tiles: usize = engine.doc.layers.values().map(|l| l.tiles.len()).sum();
    let composited_tiles = engine.cache.len();
    if working_raster_tiles != 384 || composited_tiles != 192 {
        return Err(format!(
            "Unexpected benchmark tile counts: working={working_raster_tiles} (exp 384), composited={composited_tiles} (exp 192)"
        ));
    }
    let center_bgra = engine
        .gpu
        .ctx
        .read_pixel_rgba8(&target, 1024, 900)
        .map_err(|e| e.to_string())?;
    if center_bgra[3] != 255 {
        return Err(format!(
            "Expected opaque 2048x1800 render target center alpha=255, got {center_bgra:?}"
        ));
    }

    Ok(BenchmarkSuiteResult {
        gpu_info,
        rows,
        working_raster_tiles,
        composited_tiles,
    })
}
