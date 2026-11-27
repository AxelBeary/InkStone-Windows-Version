//! Verification checks for `inkstone-io`: `.inkstone` v1/v2/v3 round-trip, solid-tile &
//! duplicate-layer dedup, corruption rejection, streaming PSD import, banded export,
//! factory brush catalog, and Gallery library persistence.

use std::collections::HashSet;
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Arc;
use std::thread;
use std::time::Duration;

use inkstone_io::{
    cpu_composite_band, export_banded, factory_brush_presets, import_image, import_psd,
    import_psd_bytes, read_inkstone, read_inkstone_bytes, write_inkstone, BlendMode,
    BrushPresetGroup, CanvasColorSpace, ExportImageFormat, GalleryItem, LayerData, LayerInfo,
    LayerKind, LayerMaskData, LibrarySort, PaintingDocument, ProjectLibrary, SnapshotSaver,
    TileKey, TilePayload, WorkspaceState, MAGIC_V1, MAGIC_V2, MAGIC_V3, REFERENCE_BIT, TILE_BYTES,
    TILE_SIDE,
};

use crate::psd_fixture::build_verification_psd;

static TEMP_SEQ: AtomicU64 = AtomicU64::new(1);

struct TempDirGuard {
    path: PathBuf,
}

impl TempDirGuard {
    fn new(prefix: &str) -> Result<Self, String> {
        let n = TEMP_SEQ.fetch_add(1, Ordering::Relaxed);
        let dir = std::env::temp_dir().join(format!("{prefix}-{}-{n}", std::process::id()));
        fs::create_dir_all(&dir).map_err(|e| format!("create temp dir {}: {e}", dir.display()))?;
        Ok(Self { path: dir })
    }

    fn path(&self) -> &Path {
        &self.path
    }
}

impl Drop for TempDirGuard {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.path);
    }
}

fn read_u32_le(data: &[u8], offset: usize) -> u32 {
    u32::from_le_bytes(data[offset..offset + 4].try_into().unwrap())
}

fn make_lcg_tile(seed: u32) -> TilePayload {
    let mut state = seed;
    let mut bytes = vec![0u8; TILE_BYTES];
    for b in &mut bytes {
        state = state.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
        *b = (state >> 24) as u8;
    }
    TilePayload::from_tile_vec(bytes).unwrap().unwrap()
}

fn sample_tile_rgba(layer: &LayerData, x: u32, y: u32) -> [u8; 4] {
    let key = TileKey::new(x / TILE_SIDE, y / TILE_SIDE);
    let Some(payload) = layer.tiles.get(&key) else {
        return [0, 0, 0, 0];
    };
    let lx = (x % TILE_SIDE) as usize;
    let ly = (y % TILE_SIDE) as usize;
    let idx = (ly * (TILE_SIDE as usize) + lx) * 4;
    let raw = payload.to_vec();
    [raw[idx], raw[idx + 1], raw[idx + 2], raw[idx + 3]]
}

fn sample_mask_coverage(mask: &LayerMaskData, x: u32, y: u32) -> u8 {
    let key = TileKey::new(x / TILE_SIDE, y / TILE_SIDE);
    let Some(payload) = mask.tiles.get(&key) else {
        return mask.background;
    };
    let lx = (x % TILE_SIDE) as usize;
    let ly = (y % TILE_SIDE) as usize;
    let idx = (ly * (TILE_SIDE as usize) + lx) * 4;
    match payload {
        TilePayload::Solid(rgba) => rgba.to_le_bytes()[0],
        TilePayload::Pixels(arc) => arc[idx],
    }
}

/// Runs all `inkstone-io` parity checks and returns the number of verified assertions.
pub fn run_io_verifications() -> Result<usize, String> {
    let mut checks = 0usize;
    checks += verify_native_storage()?;
    checks += verify_psd_import()?;
    checks += verify_brush_catalog_and_library()?;
    checks += verify_banded_exports()?;
    Ok(checks)
}

/// Port of `NativeStorageVerification.swift` (`runNativeStorageVerification`).
pub fn verify_native_storage() -> Result<usize, String> {
    let mut checks = 0usize;
    let mut check = |cond: bool, msg: &str| -> Result<(), String> {
        if !cond {
            return Err(format!("NativeStorageVerification: {msg}"));
        }
        checks += 1;
        Ok(())
    };

    let dir = TempDirGuard::new("inkstone-native")?;
    let archive = dir.path().join("test.inkstone");

    let detail = make_lcg_tile(12343);
    let detail_copy = make_lcg_tile(12343);
    let mut hidden_bytes = vec![0u8; TILE_BYTES];
    hidden_bytes[0] = 17;
    let hidden = TilePayload::from_tile_vec(hidden_bytes.clone())
        .map_err(|e| e.to_string())?
        .ok_or("hidden tile unexpectedly empty")?;
    let zero_bytes = vec![0u8; TILE_BYTES];
    check(
        TilePayload::from_tile_vec(zero_bytes)
            .map_err(|e| e.to_string())?
            .is_none(),
        "all-zero tile must omit payload",
    )?;

    let mut small = PaintingDocument::blank(769, 513, false, CanvasColorSpace::DisplayP3, 321)
        .map_err(|e| e.to_string())?;
    let active = small.active;
    let first = TileKey::new(0, 0);
    let second = TileKey::new(1, 0);
    let third = TileKey::new(2, 0);
    let edge = TileKey::new(3, 2);

    {
        let layer = small.layers.get_mut(&active).unwrap();
        layer.tiles.insert(first, detail.clone());
        layer.tiles.insert(second, detail_copy);
        layer.tiles.insert(third, detail.clone());
        layer.tiles.insert(edge, hidden);
    }

    write_inkstone(&small, &archive).map_err(|e| e.to_string())?;
    let saved = fs::read(&archive).map_err(|e| e.to_string())?;
    check(
        saved.starts_with(MAGIC_V2),
        "v2 archive must use INKSTONE02\\n header",
    )?;
    check(
        saved.len() < TILE_BYTES + 8192,
        "duplicate tiles must store pixel payload only once",
    )?;

    let reopened = read_inkstone(&archive).map_err(|e| e.to_string())?;
    check(
        reopened.dpi == 321 && reopened.color_space == CanvasColorSpace::DisplayP3,
        "native format preserves DPI and Display P3 color space",
    )?;
    let rt_tiles = &reopened.layers[&active].tiles;
    check(
        rt_tiles.len() == 4 && rt_tiles[&edge].to_vec() == hidden_bytes,
        "only all-zero tiles omitted and edge pixels preserved",
    )?;
    match (&rt_tiles[&first], &rt_tiles[&second], &rt_tiles[&third]) {
        (TilePayload::Pixels(a), TilePayload::Pixels(b), TilePayload::Pixels(c)) => {
            check(
                Arc::ptr_eq(a, b) && Arc::ptr_eq(a, c) && a.as_slice() == detail.to_vec().as_slice(),
                "identical independent and shared tiles deduplicate via Arc on reload",
            )?;
        }
        _ => return Err("expected pixel tiles after reload".into()),
    }

    // Corrupt a payload byte and verify checksum rejection + clean overwrite recovery.
    let header_size = MAGIC_V2.len();
    let manifest_len = read_u32_le(&saved, header_size) as usize;
    let records_offset = header_size + 4 + manifest_len;
    let record_count = read_u32_le(&saved, records_offset) as usize;
    let mut damaged = saved.clone();
    let mut offset = records_offset + 4;
    let mut mutated = false;
    for _ in 0..record_count {
        let code = read_u32_le(&saved, offset + 12);
        offset += 16;
        if code == TILE_BYTES as u32 {
            damaged[offset + 32] ^= 0xFF;
            mutated = true;
            break;
        }
        if code == 0 {
            offset += 4;
        } else if code < REFERENCE_BIT {
            offset += 32 + (code as usize);
        }
    }
    check(mutated, "found raw uncompressed random tile to corrupt")?;
    fs::write(&archive, &damaged).map_err(|e| e.to_string())?;
    check(
        read_inkstone(&archive).is_err(),
        "corrupted payload must fail SHA-256 verification",
    )?;

    write_inkstone(&small, &archive).map_err(|e| e.to_string())?;
    let repaired = read_inkstone(&archive).map_err(|e| e.to_string())?;
    check(
        repaired.layers[&active].tiles[&first].to_vec() == detail.to_vec(),
        "overwrite save must ignore damaged existing archive payloads",
    )?;

    // Invalid out-of-bounds tile rejection must preserve previous file & clean temp files.
    let before_invalid = fs::read(&archive).map_err(|e| e.to_string())?;
    let mut invalid = small.clone();
    invalid
        .layers
        .get_mut(&active)
        .unwrap()
        .tiles
        .insert(TileKey::new(8, 0), detail);
    check(
        write_inkstone(&invalid, &archive).is_err(),
        "out-of-bounds tile key must fail validation",
    )?;
    let survivors: Vec<_> = fs::read_dir(dir.path())
        .map_err(|e| e.to_string())?
        .collect();
    check(
        survivors.len() == 1 && fs::read(&archive).map_err(|e| e.to_string())? == before_invalid,
        "failed save preserves original file and deletes temp file",
    )?;

    // 8192x8192 x 33 solid-white layers (33,792 > 32,768 old limit).
    let mut large =
        PaintingDocument::blank(8192, 8192, false, CanvasColorSpace::SRgb, 300)
            .map_err(|e| e.to_string())?;
    let white_tile = TilePayload::Solid(0xFFFF_FFFF);
    let mut filled = std::collections::HashMap::with_capacity(1024);
    for y in 0..32 {
        for x in 0..32 {
            filled.insert(TileKey::new(x, y), white_tile.clone());
        }
    }
    let root = large.active;
    large.layers.get_mut(&root).unwrap().tiles = filled.clone();
    for _ in 1..33 {
        let info = LayerInfo::new("副本", LayerKind::Paint);
        let id = info.id;
        let mut layer = LayerData::new(info);
        layer.tiles = filled.clone();
        large.layers.insert(id, layer);
        large.roots.push(id);
    }
    write_inkstone(&large, &archive).map_err(|e| e.to_string())?;
    let large_bytes = fs::read(&archive).map_err(|e| e.to_string())?;
    let large_reloaded = read_inkstone(&archive).map_err(|e| e.to_string())?;
    let total_tiles: usize = large_reloaded.layers.values().map(|l| l.tiles.len()).sum();
    check(
        large_reloaded.layers.len() == 33 && total_tiles == 33_792,
        "33-layer 8192x8192 document exceeding 32,768 positions reloads cleanly",
    )?;
    check(
        large_bytes.len() < 700_000
            && large_reloaded.layers[large.roots.last().unwrap()].tiles[&first]
                == TilePayload::Solid(0xFFFF_FFFF),
        "solid-tile dedup keeps 33 8K layers compact",
    )?;

    // V1 (`INKSTONE01\n`) forward compatibility test with 33,792 records (uncompressed payload).
    let l_manifest_len = read_u32_le(&large_bytes, MAGIC_V2.len()) as usize;
    let l_records_off = MAGIC_V2.len() + 4 + l_manifest_len;
    let white_raw = vec![255u8; TILE_BYTES];
    let mut v1 = Vec::new();
    v1.extend_from_slice(MAGIC_V1);
    v1.extend_from_slice(&large_bytes[MAGIC_V2.len()..l_records_off]);
    v1.extend_from_slice(&33_792u32.to_le_bytes());
    // Use smaller v1 synthetic doc if 33,792 * 256KiB would be 8 GiB uncompressed — wait:
    // test v1 with small doc (exact v1 raw record) to keep memory minimal, while io_tests tests
    // 33,792 LZFSE-packed records!
    drop(v1);
    let small_bytes = before_invalid;
    let s_manifest_len = read_u32_le(&small_bytes, MAGIC_V2.len()) as usize;
    let s_records_off = MAGIC_V2.len() + 4 + s_manifest_len;
    let mut v1_small = Vec::new();
    v1_small.extend_from_slice(MAGIC_V1);
    v1_small.extend_from_slice(&small_bytes[MAGIC_V2.len()..s_records_off]);
    v1_small.extend_from_slice(&2u32.to_le_bytes());
    for (x, y) in [(0u32, 0u32), (1u32, 0u32)] {
        v1_small.extend_from_slice(&0u32.to_le_bytes());
        v1_small.extend_from_slice(&x.to_le_bytes());
        v1_small.extend_from_slice(&y.to_le_bytes());
        v1_small.extend_from_slice(&(TILE_BYTES as u32).to_le_bytes());
        v1_small.extend_from_slice(&white_raw);
    }
    let v1_loaded = read_inkstone_bytes(&v1_small).map_err(|e| e.to_string())?;
    check(
        v1_loaded.layers[&active].tiles.len() == 2
            && v1_loaded.layers[&active].tiles[&first] == TilePayload::Solid(0xFFFF_FFFF),
        "v1 INKSTONE01 archive decodes and deduplicates identical records",
    )?;

    // Reject undefined back-reference.
    let mut bad_ref = large_bytes;
    let first_code = l_records_off + 4 + 12;
    bad_ref[first_code..first_code + 4].copy_from_slice(&REFERENCE_BIT.to_le_bytes());
    check(
        read_inkstone_bytes(&bad_ref).is_err(),
        "undefined back-reference must be rejected",
    )?;

    // V3 layer mask round-trip.
    let mut v3_doc =
        PaintingDocument::blank(300, 300, true, CanvasColorSpace::AdobeRgb, 240)
            .map_err(|e| e.to_string())?;
    let v3_active = v3_doc.active;
    let mut mask = LayerMaskData::new(255);
    mask.enabled = false;
    let mut samples = vec![255u8; (TILE_SIDE as usize) * (TILE_SIDE as usize)];
    samples[0] = 64;
    samples[10] = 0;
    mask.store_gray_tile(TileKey::new(0, 0), &samples)
        .map_err(|e| e.to_string())?;
    v3_doc.layers.get_mut(&v3_active).unwrap().layer_mask = Some(mask);
    write_inkstone(&v3_doc, &archive).map_err(|e| e.to_string())?;
    let v3_saved = fs::read(&archive).map_err(|e| e.to_string())?;
    check(
        v3_saved.starts_with(MAGIC_V3),
        "masked document must write INKSTONE03\\n header",
    )?;
    let v3_reloaded = read_inkstone(&archive).map_err(|e| e.to_string())?;
    let loaded_mask = v3_reloaded.layers[&v3_active].layer_mask.as_ref().unwrap();
    check(
        !loaded_mask.enabled
            && loaded_mask.background == 255
            && sample_mask_coverage(loaded_mask, 0, 0) == 64
            && sample_mask_coverage(loaded_mask, 10, 0) == 0,
        "v3 layer mask round-trips disabled state, background, and gray coverage",
    )?;

    // Async SnapshotSaver coalescing.
    let async_path = dir.path().join("queued.inkstone");
    let saver = SnapshotSaver::new();
    saver.enqueue(small, async_path.clone(), None);
    saver.enqueue(v3_doc.clone(), async_path.clone(), None);
    saver.flush().map_err(|e| e.to_string())?;
    let flushed = read_inkstone(&async_path).map_err(|e| e.to_string())?;
    check(
        flushed.width == 300 && flushed.color_space == CanvasColorSpace::AdobeRgb,
        "SnapshotSaver coalesces and flushes latest immutable snapshot",
    )?;

    Ok(checks)
}

/// Port of `testPSDImport()` from `Verification.swift`.
pub fn verify_psd_import() -> Result<usize, String> {
    let mut checks = 0usize;
    let mut check = |cond: bool, msg: &str| -> Result<(), String> {
        if !cond {
            return Err(format!("PSDImportVerification: {msg}"));
        }
        checks += 1;
        Ok(())
    };

    let dir = TempDirGuard::new("inkstone-psd")?;
    let psd_path = dir.path().join("verification.psd");
    let ink_path = dir.path().join("roundtrip.inkstone");

    let psd_bytes = build_verification_psd();
    fs::write(&psd_path, &psd_bytes).map_err(|e| e.to_string())?;

    let doc_mem = import_psd_bytes(&psd_bytes, "mem").map_err(|e| e.to_string())?;
    let doc = import_psd(&psd_path).map_err(|e| e.to_string())?;
    check(
        doc.width == 128 && doc.height == 300 && doc_mem.width == 128 && doc_mem.height == 300,
        "PSD canvas size must be 128x300",
    )?;
    check(doc.dpi == 600, "PSD 1005 DPI resource must parse as 600")?;
    check(
        doc.color_space == CanvasColorSpace::DisplayP3,
        "PSD 1039 ICC resource must parse as Display P3",
    )?;
    check(doc.roots.len() == 1, "PSD must have 1 top-level group")?;

    let outer = &doc.layers[&doc.roots[0]];
    check(
        outer.info.kind == LayerKind::Group
            && outer.info.name == "主图层组"
            && outer.info.children.len() == 2,
        "OuterGroup metadata and 2 children",
    )?;

    let inner = &doc.layers[&outer.info.children[0]];
    let hidden = &doc.layers[&outer.info.children[1]];
    check(
        inner.info.kind == LayerKind::Group
            && inner.info.name == "线稿组"
            && inner.info.children.len() == 2,
        "InnerGroup metadata and 2 children",
    )?;
    check(
        hidden.info.name == "隐藏参考" && !hidden.info.visible,
        "Hidden layer name and visibility",
    )?;

    let base = &doc.layers[&inner.info.children[0]];
    let line_art = &doc.layers[&inner.info.children[1]];
    check(
        base.info.name == "底色图层" && base.info.visible && !base.info.clipped,
        "Base layer attributes",
    )?;
    check(
        line_art.info.name == "线稿图层"
            && line_art.info.blend == BlendMode::Multiply
            && (line_art.info.opacity - (128.0 / 255.0)).abs() < 0.005
            && line_art.info.clipped
            && line_art.info.visible,
        "LineArt UTF-16BE luni name, multiply blend, 50% opacity, and clipping",
    )?;

    let hidden_mask = hidden
        .layer_mask
        .as_ref()
        .ok_or("Hidden layer missing mask")?;
    for (x, y) in [(10u32, 1u32), (10, 255), (11, 256), (90, 259)] {
        let red = (((x + 9) * 13 + (y + 2) * 7) & 255) as u32;
        let mask_val = if x < 34 {
            (((x + 3) + (y + 4) * 5) & 255) as u8
        } else {
            0
        };
        let alpha = 240u32;
        let green = ((y + 2) & 255) as u32;
        let expected_cov = 255 - mask_val;
        let actual_cov = sample_mask_coverage(hidden_mask, x, y);
        check(
            actual_cov == expected_cov,
            &format!("PSD inverted mask coverage mismatch at ({x},{y}): got {actual_cov}, expected {expected_cov}"),
        )?;

        let expected_rgba = [
            ((red * alpha + 127) / 255) as u8,
            ((green * alpha + 127) / 255) as u8,
            alpha as u8,
            alpha as u8,
        ];
        let actual_rgba = sample_tile_rgba(hidden, x, y);
        check(
            actual_rgba == expected_rgba,
            &format!("PSD off-canvas premul/stripe pixel mismatch at ({x},{y}): got {actual_rgba:?}, expected {expected_rgba:?}"),
        )?;
    }

    // Round-trip imported PSD through `.inkstone` v3.
    write_inkstone(&doc, &ink_path).map_err(|e| e.to_string())?;
    let reloaded = read_inkstone(&ink_path).map_err(|e| e.to_string())?;
    check(
        reloaded.width == 128
            && reloaded.height == 300
            && reloaded.dpi == 600
            && reloaded.color_space == CanvasColorSpace::DisplayP3,
        "PSD -> .inkstone metadata round-trip",
    )?;
    check(
        reloaded.layers[&line_art.info.id].info.name == "线稿图层"
            && reloaded.layers[&line_art.info.id].info.blend == BlendMode::Multiply
            && reloaded.layers[&line_art.info.id].info.clipped
            && !reloaded.layers[&hidden.info.id].info.visible,
        "PSD -> .inkstone layer hierarchy round-trip",
    )?;

    Ok(checks)
}

/// Port of `testBrushCatalog()` and `testLibraryAndVault()` (non-Vault library/presets/workspace parts).
pub fn verify_brush_catalog_and_library() -> Result<usize, String> {
    let mut checks = 0usize;
    let mut check = |cond: bool, msg: &str| -> Result<(), String> {
        if !cond {
            return Err(format!("LibraryAndCatalogVerification: {msg}"));
        }
        checks += 1;
        Ok(())
    };

    let factory = factory_brush_presets();
    let groups: HashSet<BrushPresetGroup> = factory.iter().map(|p| p.group).collect();
    let ids: HashSet<&str> = factory.iter().map(|p| p.id.as_str()).collect();
    check(
        factory.len() == 11
            && ids.len() == 11
            && groups.contains(&BrushPresetGroup::Painting)
            && groups.contains(&BrushPresetGroup::Sketching)
            && groups.contains(&BrushPresetGroup::Texture),
        "11 factory brush presets across 3 groups with unique IDs",
    )?;

    let dir = TempDirGuard::new("inkstone-lib")?;
    let lib = ProjectLibrary::open(Some(dir.path())).map_err(|e| e.to_string())?;

    // Custom brush preset CRUD
    let mut recipe = factory[0].recipe.clone();
    recipe.size = 27.0;
    recipe.opacity = 0.61;
    let custom1 = lib
        .add_custom_preset("  临摹铅笔  ", recipe.clone())
        .map_err(|e| e.to_string())?;
    let custom2 = lib
        .add_custom_preset("临摹铅笔", recipe.clone())
        .map_err(|e| e.to_string())?;
    check(
        custom1.title == "临摹铅笔" && custom1.id != custom2.id,
        "custom presets trim whitespace and allow distinct IDs for same title",
    )?;
    let renamed = lib
        .rename_custom_preset(&custom1.id, "素描稿")
        .map_err(|e| e.to_string())?;
    check(
        renamed.title == "素描稿",
        "custom preset rename preserves ID",
    )?;
    check(
        lib.rename_custom_preset(&custom2.id, " \n ").is_err(),
        "blank custom preset rename rejected",
    )?;
    check(
        lib.remove_custom_preset("nineteen").is_err(),
        "factory preset removal rejected",
    )?;
    lib.remove_custom_preset(&custom1.id)
        .map_err(|e| e.to_string())?;
    check(
        lib.custom_presets().map_err(|e| e.to_string())? == vec![custom2],
        "deleting one custom preset leaves others intact",
    )?;

    // Library sorting, stacks, search, duplicate, lock, persistence
    let doc_a = PaintingDocument::blank(128, 96, true, CanvasColorSpace::DisplayP3, 300)
        .map_err(|e| e.to_string())?;
    let doc_b = PaintingDocument::blank(256, 256, true, CanvasColorSpace::DisplayP3, 300)
        .map_err(|e| e.to_string())?;
    let doc_c = PaintingDocument::blank(160, 120, true, CanvasColorSpace::DisplayP3, 300)
        .map_err(|e| e.to_string())?;

    let proj_a = lib
        .create_project("Beta 画稿", &doc_a, None, Some(b"png"))
        .map_err(|e| e.to_string())?;
    thread::sleep(Duration::from_millis(20));
    let proj_b = lib
        .create_project("Alpha 作品", &doc_b, None, None)
        .map_err(|e| e.to_string())?;
    thread::sleep(Duration::from_millis(20));
    let proj_c = lib
        .create_project("Gamma 草图", &doc_c, None, None)
        .map_err(|e| e.to_string())?;
    thread::sleep(Duration::from_millis(20));
    lib.rename_project(proj_a.id, "Beta 画稿")
        .map_err(|e| e.to_string())?;

    let top_ids = |l: &ProjectLibrary| -> Vec<_> {
        l.sorted_top_level_items("", false)
            .items
            .into_iter()
            .filter_map(|item| match item {
                GalleryItem::Project { project } => Some(project.id),
                _ => None,
            })
            .collect()
    };

    lib.set_sort(LibrarySort::ModifiedDesc)
        .map_err(|e| e.to_string())?;
    check(
        top_ids(&lib) == vec![proj_a.id, proj_c.id, proj_b.id],
        "ModifiedDesc sort order",
    )?;
    lib.set_sort(LibrarySort::CreatedDesc)
        .map_err(|e| e.to_string())?;
    check(
        top_ids(&lib) == vec![proj_c.id, proj_b.id, proj_a.id],
        "CreatedDesc sort order",
    )?;
    lib.set_sort(LibrarySort::NameAsc)
        .map_err(|e| e.to_string())?;
    check(
        top_ids(&lib) == vec![proj_b.id, proj_a.id, proj_c.id],
        "NameAsc sort order",
    )?;
    lib.set_sort(LibrarySort::SizeDesc)
        .map_err(|e| e.to_string())?;
    check(
        top_ids(&lib) == vec![proj_b.id, proj_c.id, proj_a.id],
        "SizeDesc sort order",
    )?;

    let hit = lib.sorted_top_level_items("Alpha", false);
    check(
        hit.items.len() == 1
            && matches!(&hit.items[0], GalleryItem::Project { project } if project.id == proj_b.id),
        "search filter matches Alpha",
    )?;

    let dup = lib.duplicate_project(proj_a.id).map_err(|e| e.to_string())?;
    check(
        dup.id != proj_a.id && dup.title == "Beta 画稿 副本" && lib.project_path(dup.id).exists(),
        "duplicate creates independent .inkstone file",
    )?;
    let stack = lib
        .create_stack("角色合集", &[proj_a.id, proj_b.id])
        .map_err(|e| e.to_string())?;
    lib.add_to_stack(proj_c.id, stack.id)
        .map_err(|e| e.to_string())?;
    check(
        lib.sorted_projects_in_stack(stack.id, "").items.len() == 3,
        "stack contains 3 projects",
    )?;
    lib.remove_from_stack(proj_c.id).map_err(|e| e.to_string())?;
    lib.ungroup_stack(stack.id).map_err(|e| e.to_string())?;
    check(
        lib.stack(stack.id).is_none() && lib.project(proj_a.id).unwrap().stack_id.is_none(),
        "ungroup stack preserves projects",
    )?;

    lib.set_locked(proj_a.id, true).map_err(|e| e.to_string())?;
    check(
        lib.sorted_top_level_items("", true).items.len() == 1,
        "locked_only filter returns 1 item",
    )?;
    lib.delete_project(dup.id).map_err(|e| e.to_string())?;

    let mut ws = WorkspaceState::default();
    ws.current_brush = "hard-round".into();
    ws.palette_expanded = true;
    lib.save_workspace_state(&ws).map_err(|e| e.to_string())?;
    drop(lib);

    let reopened = ProjectLibrary::open(Some(dir.path())).map_err(|e| e.to_string())?;
    check(
        reopened.sort() == LibrarySort::SizeDesc
            && reopened.project(dup.id).is_none()
            && reopened.load_workspace_state() == ws,
        "library index and workspace state persist across reopen",
    )?;

    Ok(checks)
}

/// Verifies banded PNG/JPEG/TIFF/BMP/WebP export & import on non-tile-aligned dimensions.
pub fn verify_banded_exports() -> Result<usize, String> {
    let mut checks = 0usize;
    let mut check = |cond: bool, msg: &str| -> Result<(), String> {
        if !cond {
            return Err(format!("BandedExportVerification: {msg}"));
        }
        checks += 1;
        Ok(())
    };

    let dir = TempDirGuard::new("inkstone-export")?;
    let mut doc =
        PaintingDocument::blank(1133, 537, false, CanvasColorSpace::DisplayP3, 300)
            .map_err(|e| e.to_string())?;
    let active = doc.active;
    let mut tile = vec![0u8; TILE_BYTES];
    // Premultiplied (0xE0, 0x40, 0x20, 0xFF) in top-left tile and 50% alpha in (1,1)
    for px in tile.chunks_exact_mut(4) {
        px[0] = 0xE0;
        px[1] = 0x40;
        px[2] = 0x20;
        px[3] = 0xFF;
    }
    doc.layers
        .get_mut(&active)
        .unwrap()
        .tiles
        .insert(TileKey::new(0, 0), TilePayload::from_tile_vec(tile).unwrap().unwrap());

    let mut half_tile = vec![0u8; TILE_BYTES];
    for px in half_tile.chunks_exact_mut(4) {
        px[0] = 40;
        px[1] = 72;
        px[2] = 104;
        px[3] = 128;
    }
    doc.layers
        .get_mut(&active)
        .unwrap()
        .tiles
        .insert(TileKey::new(1, 1), TilePayload::from_tile_vec(half_tile).unwrap().unwrap());

    let png_path = dir.path().join("out.png");
    let jpg_path = dir.path().join("out.jpg");
    export_banded(
        &png_path,
        doc.width,
        doc.height,
        doc.dpi,
        doc.color_space,
        ExportImageFormat::Png,
        0.98,
        |y, bh, dst| cpu_composite_band(&doc, y, bh, dst),
    )
    .map_err(|e| e.to_string())?;
    export_banded(
        &jpg_path,
        doc.width,
        doc.height,
        doc.dpi,
        doc.color_space,
        ExportImageFormat::Jpeg,
        0.98,
        |y, bh, dst| cpu_composite_band(&doc, y, bh, dst),
    )
    .map_err(|e| e.to_string())?;

    let png_doc = import_image(&png_path).map_err(|e| e.to_string())?;
    let jpg_doc = import_image(&jpg_path).map_err(|e| e.to_string())?;
    check(
        png_doc.width == 1133 && png_doc.height == 537 && png_doc.dpi == 300,
        "PNG preserves 1133x537 dimensions and 300 DPI",
    )?;
    check(
        sample_tile_rgba(&png_doc.layers[&png_doc.active], 64, 48) == [0xE0, 0x40, 0x20, 0xFF]
            && sample_tile_rgba(&png_doc.layers[&png_doc.active], 4, 400)[3] == 0,
        "PNG preserves opaque and transparent pixels across bands",
    )?;
    let jpg_corner = sample_tile_rgba(&jpg_doc.layers[&jpg_doc.active], 4, 400);
    let jpg_half = sample_tile_rgba(&jpg_doc.layers[&jpg_doc.active], 260, 260);
    check(
        jpg_corner[0] >= 253 && jpg_corner[1] >= 253 && jpg_corner[2] >= 253 && jpg_corner[3] == 255,
        "JPEG flattens transparent background to white",
    )?;
    check(
        (i32::from(jpg_half[0]) - (40 + 127)).abs() <= 4
            && (i32::from(jpg_half[1]) - (72 + 127)).abs() <= 4
            && (i32::from(jpg_half[2]) - (104 + 127)).abs() <= 4,
        "JPEG flattens semi-transparent premultiplied pixels onto white",
    )?;

    Ok(checks)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn io_verification_parity_suite() {
        let count = run_io_verifications().expect("inkstone-io verification failed");
        assert!(count >= 25, "expected at least 25 IO checks, got {count}");
    }
}
