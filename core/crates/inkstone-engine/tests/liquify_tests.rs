//! Liquify transaction regressions and optional replay of the Windows handoff pack.

use std::fs;
use std::path::Path;
use std::sync::Arc;
use std::time::Instant;

use inkstone_engine::{
    d3d12_bridge::D3D12GpuBackend,
    document::LayerMask,
    engine::liquify::LiquifyMode,
    gpu_backend::GpuBackend,
    selection::PixelMask,
    software_gpu::SoftwareGpu,
    types::{tile_keys_in_rect, CanvasColorSpace, Sample, TILE_SIDE},
    Engine,
};
use inkstone_gpu::TextureFormat;
use inkstone_io::ExportImageFormat;
use serde::Deserialize;

fn seed<G: GpuBackend>(gpu: Arc<G>, w: u32, h: u32, rgba: &[u8], mask: bool) -> Engine<G> {
    let mut engine =
        Engine::new_with_spec(gpu.clone(), w, h, 300, CanvasColorSpace::SRgb, false).unwrap();
    let canvas = engine.doc.bounds();
    let layer = engine.doc.layers.get_mut(&engine.doc.active).unwrap();
    if mask {
        layer.layer_mask = Some(LayerMask::new(255, gpu.as_ref()).unwrap());
        engine.doc.mask_target = Some(engine.doc.active);
    }
    let stride = w as usize * 4;
    let side = TILE_SIDE as usize;
    for key in tile_keys_in_rect(canvas, canvas) {
        let rect = key.rect().intersection(canvas);
        let mut pixels = if mask {
            vec![255; side * side * 4]
        } else {
            vec![0; side * side * 4]
        };
        for y in 0..rect.height as usize {
            let src = (rect.y as usize + y) * stride + rect.x as usize * 4;
            let dst = y * side * 4;
            let len = rect.width as usize * 4;
            pixels[dst..dst + len].copy_from_slice(&rgba[src..src + len]);
        }
        let value = u8::from(mask) * 255;
        if pixels.iter().all(|&byte| byte == value) {
            continue;
        }
        let tile = gpu.alloc_tile().unwrap();
        gpu.upload_rgba8(&tile, 0, 0, side as u32, side as u32, &pixels, side * 4)
            .unwrap();
        layer.set_plane_tile(mask, key, Some(tile));
    }
    engine.invalidate();
    engine
}

fn plane<G: GpuBackend>(engine: &Engine<G>, on_mask: bool) -> Vec<u8> {
    let layer = &engine.doc.layers[&engine.doc.active];
    let canvas = engine.doc.bounds();
    let stride = canvas.width as usize * 4;
    let mut bytes = vec![0; stride * canvas.height as usize];
    for key in tile_keys_in_rect(canvas, canvas) {
        let rect = key.rect().intersection(canvas);
        let Some(tex) = layer.plane_tile(on_mask, key) else {
            continue;
        };
        let offset = rect.y as usize * stride + rect.x as usize * 4;
        engine
            .gpu
            .readback_rgba8(
                tex,
                0,
                0,
                rect.width as u32,
                rect.height as u32,
                &mut bytes[offset..],
                stride,
            )
            .unwrap();
    }
    bytes
}

fn sample(x: f32, y: f32, t: f64) -> Sample {
    Sample::new(x, y, 1.0, 0.0, 0.0, t)
}

fn edge(w: u32, h: u32, x: u32) -> Vec<u8> {
    (0..w * h)
        .flat_map(|i| if i % w < x { [128, 24, 8, 255] } else { [0; 4] })
        .collect()
}

#[test]
fn liquify_is_atomic_and_preserves_redo_for_zero_net_changes() {
    let original = edge(520, 128, 267);
    let mut engine = seed(SoftwareGpu::new(), 520, 128, &original, false);
    let a = sample(244.5, 64.5, 0.0);
    let b = sample(284.5, 64.5, 0.25);
    engine.begin_liquify(a, LiquifyMode::Push, 32.0).unwrap();
    engine.move_liquify(&[b]).unwrap();
    assert!(!engine.can_checkpoint());
    engine.end_liquify().unwrap();
    let changed = plane(&engine, false);
    assert_ne!(changed, original);
    assert_eq!(engine.history_labels(), (Some("液化"), None));

    engine.undo().unwrap();
    assert_eq!(plane(&engine, false), original);
    engine.begin_liquify(a, LiquifyMode::Push, 32.0).unwrap();
    engine.end_liquify().unwrap();
    engine
        .begin_liquify(sample(495.0, 30.0, 0.0), LiquifyMode::Expand, 8.0)
        .unwrap();
    engine.end_liquify().unwrap();
    assert_eq!(engine.history_labels(), (None, Some("液化")));

    let mut selection = vec![255; 520 * 128];
    selection[0] = 0;
    engine.mask = Some(PixelMask::new(&selection, 520, 128, engine.gpu.as_ref(), None, 0).unwrap());
    engine.begin_liquify(a, LiquifyMode::Push, 32.0).unwrap();
    engine.move_liquify(&[b]).unwrap();
    engine.cancel_liquify();
    assert_eq!(engine.mask.as_ref().unwrap().bytes(), selection);
    assert_eq!(plane(&engine, false), original);

    engine.begin_liquify(a, LiquifyMode::Expand, 32.0).unwrap();
    engine.move_liquify(&[sample(244.5, 64.5, 0.08)]).unwrap();
    engine.redo().unwrap();
    assert_eq!(plane(&engine, false), changed);
    assert!(!engine.is_liquifying());
    engine.undo().unwrap();
    assert_eq!(plane(&engine, false), original);
    engine.redo().unwrap();
    assert_eq!(plane(&engine, false), changed);
}

#[test]
fn liquify_push_matches_split_packets() {
    let original = edge(520, 128, 267);
    let start = sample(244.5, 64.5, 0.0);
    let end = sample(284.5, 64.5, 0.4);
    let gpu = SoftwareGpu::new();
    let mut unsplit = seed(gpu.clone(), 520, 128, &original, false);
    let mut split = seed(gpu, 520, 128, &original, false);
    unsplit
        .begin_liquify(start, LiquifyMode::Push, 8.0)
        .unwrap();
    unsplit.move_liquify(&[end]).unwrap();
    unsplit.end_liquify().unwrap();
    split.begin_liquify(start, LiquifyMode::Push, 8.0).unwrap();
    for i in 1..=40 {
        split
            .move_liquify(&[sample(244.5 + i as f32, 64.5, f64::from(i) / 100.0)])
            .unwrap();
    }
    split.end_liquify().unwrap();
    let result = plane(&unsplit, false);
    assert_ne!(result, original);
    assert_eq!(result, plane(&split, false));
}

#[test]
fn liquify_save_reopen_and_export() {
    let original = edge(520, 128, 267);
    let gpu = D3D12GpuBackend::new().unwrap();
    let mut engine = seed(gpu.clone(), 520, 128, &original, false);
    engine
        .begin_liquify(sample(244.5, 64.5, 0.0), LiquifyMode::Push, 64.0)
        .unwrap();
    engine.move_liquify(&[sample(284.5, 64.5, 0.15)]).unwrap();
    let dir = std::env::temp_dir().join(format!("inkstone-liquify-{}", uuid::Uuid::new_v4()));
    fs::create_dir_all(&dir).unwrap();
    let document = dir.join("test.inkstone");
    let png = dir.join("test.png");
    engine.save_inkstone(&document).unwrap();
    assert!(!engine.is_liquifying());
    assert!(!engine.is_edited());
    let expected = plane(&engine, false);
    assert!(expected != original);
    let mut reopened = Engine::new(gpu, 1, 1).unwrap();
    reopened.open_inkstone(&document).unwrap();
    assert!(plane(&reopened, false) == expected);
    reopened
        .export_file(&png, ExportImageFormat::Png, 1.0)
        .unwrap();
    let imported = inkstone_io::import_image(&png).unwrap();
    assert_eq!((imported.width, imported.height), (520, 128));
    assert!(!imported.layers[&imported.active].tiles.is_empty());
    fs::remove_file(document).unwrap();
    fs::remove_file(png).unwrap();
    fs::remove_dir(dir).unwrap();
}

#[test]
fn liquify_atlas_grows_during_a_single_stroke() {
    let (w, h) = (1537, 96);
    let colors: Vec<u8> = (0..w * h)
        .flat_map(|index| {
            let (x, y) = (index % w, index / w);
            [(x % 251) as u8, (x / 9) as u8, (y * 2) as u8, 255]
        })
        .collect();
    fn sweep<G: GpuBackend>(gpu: Arc<G>, colors: &[u8], w: u32, h: u32) -> Vec<u8> {
        let mut engine = seed(gpu, w, h, colors, false);
        engine
            .begin_liquify(sample(70.5, 42.5, 0.0), LiquifyMode::Push, 256.0)
            .unwrap();
        for i in 1..=60 {
            engine
                .move_liquify(&[sample(70.5 + 23.0 * i as f32, 42.5, f64::from(i) / 50.0)])
                .unwrap();
        }
        engine.end_liquify().unwrap();
        plane(&engine, false)
    }
    let software = sweep(SoftwareGpu::new(), &colors, w, h);
    let hardware = sweep(D3D12GpuBackend::new().unwrap(), &colors, w, h);
    assert!(hardware.chunks_exact(4).all(|pixel| pixel[3] == 255));
    let i = ((42 * w + 1410) * 4) as usize;
    assert_ne!(&hardware[i..i + 4], &colors[i..i + 4]);
    assert!(hardware
        .iter()
        .zip(&software)
        .all(|(a, b)| a.abs_diff(*b) <= 1));
}

#[derive(Deserialize)]
struct Cases {
    width: u32,
    height: u32,
    cases: Vec<Case>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Case {
    id: String,
    input: String,
    mode: String,
    diameter: f32,
    events: Vec<Event>,
    selection: Option<Selection>,
    #[serde(default)]
    alpha_lock: bool,
    #[serde(default)]
    mask_plane: bool,
}

#[derive(Deserialize)]
struct Event {
    x: f32,
    y: f32,
    time: f64,
    pressure: f32,
}

#[derive(Deserialize)]
struct Selection {
    x: usize,
    y: usize,
    value: u8,
}

fn replay<G: GpuBackend>(gpu: Arc<G>, root: &Path, backend: &str) {
    let fixtures = root.join("fixtures");
    let cases: Cases =
        serde_json::from_slice(&fs::read(fixtures.join("cases.json")).unwrap()).unwrap();
    let (w, h) = (cases.width, cases.height);
    let output =
        std::env::var_os("INKSTONE_LIQUIFY_OUTPUT").map(|path| Path::new(&path).join(backend));
    if let Some(dir) = &output {
        fs::create_dir_all(dir).unwrap();
    }
    let mut failures = Vec::new();
    let mut outside_one = Vec::new();
    for case in cases.cases {
        let input = fs::read(fixtures.join("input").join(format!("{}.rgba", case.input))).unwrap();
        let expected =
            fs::read(fixtures.join("expected").join(format!("{}.rgba", case.id))).unwrap();
        let mut engine = seed(gpu.clone(), w, h, &input, case.mask_plane);
        engine
            .doc
            .layers
            .get_mut(&engine.doc.active)
            .unwrap()
            .info
            .alpha_lock = case.alpha_lock;
        if let Some(s) = case.selection {
            let mut coverage = vec![0; (w * h) as usize];
            coverage[s.y * w as usize + s.x] = s.value;
            engine.mask =
                Some(PixelMask::new(&coverage, w as i32, h as i32, gpu.as_ref(), None, 0).unwrap());
        }
        let mode = match case.mode.as_str() {
            "push" => LiquifyMode::Push,
            "expand" => LiquifyMode::Expand,
            "pinch" => LiquifyMode::Pinch,
            "clockwise" => LiquifyMode::Clockwise,
            "counterclockwise" => LiquifyMode::Counterclockwise,
            mode => panic!("unexpected mode: {mode}"),
        };
        let mut inputs = case
            .events
            .into_iter()
            .map(|e| Sample::new(e.x, e.y, e.pressure, 0.0, 0.0, e.time));
        assert!(engine
            .begin_liquify(inputs.next().unwrap(), mode, case.diameter)
            .unwrap());
        for s in inputs {
            engine.move_liquify(&[s]).unwrap();
        }
        engine.end_liquify().unwrap();
        let actual = plane(&engine, case.mask_plane);
        if let Some(dir) = &output {
            fs::write(dir.join(format!("{}.rgba", case.id)), &actual).unwrap();
        }

        assert_eq!(actual.len(), expected.len());
        let diff = actual.iter().zip(&expected).map(|(a, b)| a.abs_diff(*b));
        let max = diff.clone().max().unwrap();
        let differences = diff.clone().filter(|&delta| delta > 1).count();
        println!(
            "{backend} {}: max {max}, {differences} channels beyond tolerance 1",
            case.id
        );
        if differences > 0 {
            let first = diff.enumerate().find(|&(_, d)| d > 1).unwrap().0;
            failures.push(format!(
                "{}: first mismatch at ({}, {}), channel {}: {} vs {}",
                case.id,
                first / 4 % w as usize,
                first / 4 / w as usize,
                first % 4,
                actual[first],
                expected[first]
            ));
        }
        if case.id == "outside-1" {
            outside_one.clone_from(&actual);
        }
        if case.id == "outside-80" {
            assert!(
                outside_one == actual,
                "off-canvas push depends on packet size"
            );
        }
        if actual != input {
            engine.undo().unwrap();
            assert!(plane(&engine, case.mask_plane) == input, "undo {}", case.id);
            engine.redo().unwrap();
            assert!(
                plane(&engine, case.mask_plane) == actual,
                "redo {}",
                case.id
            );
        }
    }
    assert!(failures.is_empty(), "{}", failures.join("\n"));
}

#[test]
#[ignore = "set INKSTONE_LIQUIFY_HANDOFF to the extracted Windows handoff directory"]
fn liquify_metal_goldens() {
    let path = std::env::var_os("INKSTONE_LIQUIFY_HANDOFF").expect("path to extracted handoff");
    let root = Path::new(&path);
    replay(SoftwareGpu::new(), root, "software");
    let gpu = D3D12GpuBackend::new().unwrap();
    println!("{}", gpu.gpu_info_json());
    replay(gpu, root, "d3d12");
}

#[test]
#[ignore = "interactive D3D12 performance measurement"]
fn liquify_d3d12_latency() {
    let gpu = D3D12GpuBackend::new().unwrap();
    println!("{}", gpu.gpu_info_json());
    let (w, h) = (3000, 4000);
    let original = edge(w, h, 1450);
    let target = gpu
        .ctx
        .create_texture(w, h, TextureFormat::Bgra8Unorm, true)
        .unwrap();
    for diameter in [180.0, 512.0, 1024.0] {
        let mut engine = seed(gpu.clone(), w, h, &original, false);
        engine.read_merged_pixels().unwrap();
        engine
            .begin_liquify(sample(1400.0, 1800.0, 0.0), LiquifyMode::Push, diameter)
            .unwrap();
        let mut latency = Vec::with_capacity(60);
        for i in 1..=70 {
            let start = Instant::now();
            engine
                .move_liquify(&[sample(
                    1400.0 + i as f32 * 2.5,
                    1800.0 + (i as f32 * 0.2).sin() * 3.0,
                    f64::from(i) / 60.0,
                )])
                .unwrap();
            engine.render_to_texture(&target).unwrap();
            gpu.sync().unwrap();
            if i > 10 {
                latency.push(start.elapsed().as_secs_f64() * 1000.0);
            }
        }
        let start = Instant::now();
        engine.end_liquify().unwrap();
        latency.sort_by(f64::total_cmp);
        println!(
            "{} px: P50 {:.2} ms, P95 {:.2} ms, commit {:.2} ms",
            diameter,
            latency[29],
            latency[56],
            start.elapsed().as_secs_f64() * 1000.0
        );
    }
}
