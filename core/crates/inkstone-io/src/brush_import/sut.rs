use super::*;
use rusqlite::{limits::Limit, types::ValueRef, Connection, OpenFlags, Row};

const OPTIONAL: &[&str] = &[
    "BrushSizeUnit",
    "Opacity",
    "BrushFlow",
    "BrushHardness",
    "BrushThickness",
    "BrushRotation",
    "BrushVerticalThicknes",
    "BrushInterval",
    "BrushAutoIntervalType",
    "Stickness",
    "BrushSizeEffector",
    "BrushFlowEffector",
    "BrushOpacityEffector",
];

pub(super) fn read(path: &Path, stem: &str, group: &str, capacity: usize) -> IoResult<Pack> {
    let mut db = Connection::open_with_flags(
        path,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )
    .map_err(format_error)?;
    db.execute_batch("PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA temp_store=MEMORY;")
        .map_err(format_error)?;
    db.set_limit(Limit::SQLITE_LIMIT_LENGTH, 8 << 20)
        .map_err(format_error)?;
    let mut steps = 0;
    db.progress_handler(
        1000,
        Some(move || {
            steps += 1;
            steps > 2000
        }),
    )
    .map_err(format_error)?;

    // Subtools and their active variants must be ordinary on-disk tables.
    let tables: i32 = db
        .query_row(
            "SELECT count(*) FROM pragma_table_list WHERE schema='main'
        AND type='table' AND lower(name) IN ('node','variant')",
            [],
            |row| row.get(0),
        )
        .map_err(format_error)?;
    if tables != 2 {
        return Err(format_error("此 SQLite 文件缺少 CSP Node/Variant 数据表。"));
    }
    let columns = db
        .prepare("SELECT * FROM main.Variant LIMIT 0")
        .map_err(format_error)?;
    let column_names: Vec<_> = columns.column_names().collect();
    let mut fields = vec!["n.NodeName", "v.BrushSize"];
    fields.extend(
        OPTIONAL
            .iter()
            .copied()
            .filter(|k| column_names.iter().any(|c| c.eq_ignore_ascii_case(k))),
    );
    let sql = format!(
        "SELECT {} FROM main.Node n JOIN main.Variant v ON v.VariantID=n.NodeVariantID
        WHERE n.NodeVariantID > 0 AND v.BrushSize > 0 AND n.NodeOutputOp IN (10,11,14) LIMIT ?1",
        fields.join(",")
    );
    let mut statement = db.prepare(&sql).map_err(format_error)?;
    let mut rows = statement
        .query([capacity as i64 + 1])
        .map_err(format_error)?;
    let mut pack = Pack::default();
    while let Some(row) = rows.next().map_err(format_error)? {
        if pack.presets.len() + pack.skipped >= capacity {
            return Err(format_error("SUT 笔刷数量超过本批次上限。"));
        }
        let Some(size) = scalar(row, "BrushSize").filter(|n| *n > 0.0) else {
            pack.skipped += 1;
            continue;
        };
        // Physical units use InkStone's default canvas resolution.
        let dpi = f64::from(crate::DEFAULT_DPI);
        let scale = match scalar(row, "BrushSizeUnit").unwrap_or(0.0) as i32 {
            0 => 1.0,
            1 => dpi / 2.54,
            2 => dpi / 25.4,
            3 => dpi,
            4 => dpi / 72.0,
            _ => {
                pack.skipped += 1;
                continue;
            }
        };
        let pct = |key: &str, default, min, max| {
            number(scalar(row, key).map(|n| n / 100.0), default, min, max)
        };
        let mut recipe = base_recipe();
        recipe.size = number(Some(size * scale), recipe.size, 1.0, 512.0);
        recipe.opacity = pct("Opacity", 1.0, 0.0, 1.0);
        let p = &mut recipe.profile;
        p.flow = pct("BrushFlow", 1.0, 0.01, 1.0);
        p.hardness = pct("BrushHardness", 1.0, 0.0, 1.0);
        p.roundness = pct("BrushThickness", 1.0, 0.05, 1.0);
        p.angle = number(scalar(row, "BrushRotation"), 0.0, -360.0, 360.0);
        if scalar(row, "BrushVerticalThicknes") == Some(1.0) {
            p.angle += 90.0;
        }
        p.spacing = match scalar(row, "BrushAutoIntervalType").unwrap_or(0.0) as i32 {
            1 => 0.05,
            2 => 0.1,
            3 => 0.25,
            _ => pct("BrushInterval", p.spacing, 0.02, 1.5),
        };
        p.smoothing = pct("Stickness", 0.0, 0.0, 1.0);
        let (size, tilt) = dynamics(row, "BrushSizeEffector");
        p.tilt_enabled = tilt;
        p.pressure_size_enabled = size.is_some();
        p.size_pressure_min = size.unwrap_or(0.0);
        let (flow, _) = dynamics(row, "BrushFlowEffector");
        p.pressure_flow_enabled = flow.is_some();
        p.flow_pressure_min = flow.unwrap_or(0.0);
        p.opacity_uses_pressure = Some(dynamics(row, "BrushOpacityEffector").0.is_some());
        let title = row
            .get_ref("NodeName")
            .ok()
            .and_then(|v| v.as_str().ok())
            .unwrap_or(stem);
        pack.presets.push(preset(title, group, recipe));
    }
    if pack.presets.is_empty() {
        pack.note = Some("没有可映射的绘画子工具或尺寸单位。".into());
    }
    Ok(pack)
}

fn scalar(row: &Row<'_>, column: &str) -> Option<f64> {
    match row.get_ref(column).ok()? {
        ValueRef::Integer(n) => Some(n as f64),
        ValueRef::Real(n) if n.is_finite() => Some(n),
        _ => None,
    }
}

fn dynamics(row: &Row<'_>, key: &str) -> (Option<f32>, bool) {
    let Some(data) = row.get_ref(key).ok().and_then(|v| v.as_blob().ok()) else {
        return (None, false);
    };
    if data.len() < 16 {
        return (None, false);
    }
    let word = |i| u32::from_be_bytes(data[i..i + 4].try_into().unwrap());
    let header = word(0);
    if !matches!(header, 0x28 | 0x2c | 0x30) || data.len() < header as usize {
        return (None, false);
    }
    let flags = word(8);
    (
        (flags & 0x10 != 0).then(|| word(12).min(100) as f32 / 100.0),
        flags & 0x20 != 0,
    )
}
