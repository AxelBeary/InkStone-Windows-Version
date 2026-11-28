//! Convert external brush settings to engine recipes without installing or extracting source assets.
mod abr;
mod procreate;
mod sut;
mod tip;

use crate::{
    BrushFamily, BrushPreset, BrushPresetGroup, BrushProfile, BrushRecipe, IoError, IoResult,
};
use serde::Serialize;
use std::fs::File;
use std::io::Read;
use std::path::{Path, PathBuf};
use uuid::Uuid;

const MAX_FILE_BYTES: u64 = 256 << 20;
const MAX_BATCH_BYTES: u64 = 1 << 30;
const MAX_PRESETS: usize = 4096;
const MAX_FILES: usize = 256;

#[derive(Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ImportReport {
    pub imported: usize,
    pub failed_files: usize,
    pub skipped_presets: usize,
    pub first_id: Option<String>,
    pub details: Vec<String>,
}

#[derive(Default)]
pub struct BrushImport {
    pub presets: Vec<BrushPreset>,
    pub report: ImportReport,
}

#[derive(Default)]
struct Pack {
    presets: Vec<BrushPreset>,
    skipped: usize,
    note: Option<String>,
}

fn format_error(reason: impl std::fmt::Display) -> IoError {
    IoError::Format(reason.to_string())
}

fn label(source: &str, fallback: &str) -> String {
    let name: String = source
        .trim()
        .chars()
        .filter(|c| !c.is_control())
        .take(120)
        .collect();
    if name.is_empty() {
        fallback.to_owned()
    } else {
        name
    }
}

fn folder(source: &str) -> String {
    label(source, "导入笔刷").replace(['/', '\\'], "／")
}

fn preset(name: &str, folder: &str, recipe: BrushRecipe) -> BrushPreset {
    BrushPreset {
        id: format!("custom.{}", Uuid::new_v4().hyphenated()),
        title: label(name, "未命名笔刷"),
        folder: folder.to_owned(),
        group: BrushPresetGroup::Custom,
        recipe,
    }
}

fn base_recipe() -> BrushRecipe {
    let brush = BrushFamily::Hard;
    let profile = BrushProfile {
        flow: 1.0,
        pressure_size_enabled: false,
        size_pressure_curve: 1.0,
        size_pressure_min: 0.0,
        flow_pressure_min: 0.0,
        ..BrushProfile::default_for(brush)
    };
    BrushRecipe {
        brush,
        profile,
        size: brush.default_size(),
        opacity: 1.0,
        pigment: false,
    }
}

fn number(value: Option<f64>, default: f32, min: f32, max: f32) -> f32 {
    value
        .filter(|x| x.is_finite())
        .map_or(default, |x| x.clamp(min as f64, max as f64) as f32)
}

pub fn read_brush_files(paths: &[PathBuf]) -> IoResult<BrushImport> {
    if paths.is_empty() || paths.len() > MAX_FILES {
        return Err(IoError::InvalidArg("每次可选择 1–256 个笔刷文件。".into()));
    }
    let mut batch = BrushImport::default();
    let mut remaining = MAX_BATCH_BYTES;
    for path in paths {
        let name = label(
            path.file_name().and_then(|p| p.to_str()).unwrap_or(""),
            "笔刷文件",
        );
        let remaining_presets = MAX_PRESETS - batch.presets.len();
        let result = read_file(path, &mut remaining, remaining_presets);
        let detail = match result {
            Ok(pack) => {
                batch.report.skipped_presets += pack.skipped;
                if pack.presets.is_empty() {
                    batch.report.failed_files += 1;
                }
                batch.presets.extend(pack.presets);
                pack.note
            }
            Err(err) => {
                batch.report.failed_files += 1;
                Some(err.to_string())
            }
        };
        if let Some(detail) = detail {
            if batch.report.details.len() < 20 {
                batch
                    .report
                    .details
                    .push(format!("{name}：{}", label(&detail, "无法读取")));
            }
        }
    }
    batch.report.imported = batch.presets.len();
    batch.report.first_id = batch.presets.first().map(|p| p.id.clone());
    Ok(batch)
}

fn read_file(path: &Path, remaining: &mut u64, capacity: usize) -> IoResult<Pack> {
    if capacity == 0 {
        return Err(format_error("每批最多导入 4096 支笔刷。"));
    }
    let input = File::open(path)?;
    let meta = input.metadata()?;
    if !meta.is_file() || meta.len() > MAX_FILE_BYTES || meta.len() > *remaining {
        return Err(format_error("文件超过 256 MiB 或本批文件超过 1 GiB。"));
    }
    *remaining -= meta.len();
    let stem = label(
        path.file_stem().and_then(|p| p.to_str()).unwrap_or(""),
        "导入笔刷",
    );
    let parent = folder(
        path.parent()
            .and_then(Path::file_name)
            .and_then(|s| s.to_str())
            .unwrap_or(""),
    );
    let ext = path
        .extension()
        .and_then(|s| s.to_str())
        .unwrap_or("")
        .to_ascii_lowercase();
    if ext == "sut" {
        return sut::read(path, &stem, &parent, capacity);
    }
    let mut bytes = Vec::new();
    input.take(meta.len() + 1).read_to_end(&mut bytes)?;
    if bytes.len() as u64 != meta.len() {
        return Err(format_error("文件在导入期间发生变化。"));
    }
    match ext.as_str() {
        "abr" => abr::read(&bytes, &stem, capacity),
        "brush" | "brushset" => {
            procreate::read(&bytes, &stem, &parent, ext == "brushset", capacity)
        }
        _ => Err(IoError::Unsupported(
            "请选择 .abr、.sut、.brush 或 .brushset 文件。".into(),
        )),
    }
}
