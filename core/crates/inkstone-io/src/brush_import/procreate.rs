use super::*;
use brushkit_preview::procreate::{decode_tip_png, parse_brushset_plist, parse_plist_guarded, Zip};
use plist::Value;
use std::collections::HashSet;

pub(super) fn read(
    bytes: &[u8],
    stem: &str,
    parent: &str,
    set: bool,
    capacity: usize,
) -> IoResult<Pack> {
    let mut zip = Zip::open(bytes).map_err(format_error)?;
    if !zip.conflicting_names().is_empty() {
        return Err(format_error("ZIP 含有重名成员。"));
    }
    let mut tip_budget = 128 << 20;
    if !set {
        let data = zip.read_plist("Brush.archive").map_err(format_error)?;
        let shape = read_shape(&mut zip, "Shape.png", &mut tip_budget);
        return Ok(Pack {
            presets: vec![brush(&data, stem, parent, shape)?],
            ..Pack::default()
        });
    }
    let (name, members) = if zip.contains("brushset.plist") {
        let manifest = zip.read_plist("brushset.plist").map_err(format_error)?;
        parse_brushset_plist(&manifest).map_err(format_error)?
    } else {
        (None, zip.members_in_zip_order())
    };
    if members.is_empty() || members.len() > capacity {
        return Err(format_error("笔刷组为空或数量超过本批次上限。"));
    }
    let group = folder(&label(name.as_deref().unwrap_or(""), stem));
    let mut seen = HashSet::new();
    let mut bytes_left = 64 << 20;
    let mut pack = Pack::default();
    for (i, member) in members.iter().enumerate() {
        if member.is_empty()
            || member.len() > 256
            || member.contains(['/', '\\'])
            || !seen.insert(member)
        {
            pack.skipped += 1;
            continue;
        }
        let entry = format!("{member}/Brush.archive");
        let result = zip
            .read_entry_within(&entry, bytes_left.min(1 << 20))
            .map_err(format_error)
            .and_then(|data| {
                bytes_left -= data.len();
                let shape = read_shape(&mut zip, &format!("{member}/Shape.png"), &mut tip_budget);
                brush(&data, &format!("{stem} {}", i + 1), &group, shape)
            });
        match result {
            Ok(preset) => pack.presets.push(preset),
            Err(err) => {
                pack.skipped += 1;
                if pack.note.is_none() {
                    pack.note = Some(format!("成员 {}：{err}", i + 1));
                }
            }
        }
    }
    if pack.skipped != 0 && pack.note.is_none() {
        pack.note = Some("笔刷组包含重复或无效的成员。".into());
    }
    Ok(pack)
}

fn read_shape(zip: &mut Zip<'_>, name: &str, budget: &mut usize) -> Option<BrushRecipe> {
    if *budget == 0 || !zip.contains(name) {
        return None;
    }
    let data = zip.read_entry_within(name, (*budget).min(8 << 20)).ok()?;
    *budget -= data.len();
    if data.get(..16)? != b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR" {
        return None;
    }
    let width = u32::from_be_bytes(data.get(16..20)?.try_into().ok()?);
    let height = u32::from_be_bytes(data.get(20..24)?.try_into().ok()?);
    let pixels = (width as usize).checked_mul(height as usize)?;
    let cost = pixels.checked_mul(8)?;
    if cost > (*budget).min(32 << 20) {
        return None;
    }
    *budget -= cost;
    let tip = decode_tip_png(&data).ok()?;
    super::tip::sample(tip.width, tip.height, 8, &tip.data)
}

fn brush(
    bytes: &[u8],
    fallback: &str,
    group: &str,
    shape: Option<BrushRecipe>,
) -> IoResult<BrushPreset> {
    if !bytes.starts_with(b"bplist00") {
        return Err(format_error("画笔归档不是受支持的二进制 plist"));
    }
    let plist = parse_plist_guarded(bytes, "Brush.archive").map_err(format_error)?;
    let root = plist
        .as_dictionary()
        .ok_or_else(|| format_error("无效的 Brush.archive"))?;
    let objects = root
        .get("$objects")
        .and_then(Value::as_array)
        .ok_or_else(|| format_error("缺少画笔对象表"))?;
    let resolve = |value: &Value| match value.as_uid() {
        Some(uid) => usize::try_from(uid.get())
            .ok()
            .and_then(|index| objects.get(index)),
        None => None,
    };
    let main = root
        .get("$top")
        .and_then(Value::as_dictionary)
        .and_then(|d| d.get("root"))
        .and_then(resolve)
        .and_then(Value::as_dictionary)
        .ok_or_else(|| format_error("缺少归档根画笔对象"))?;
    let class = main
        .get("$class")
        .and_then(resolve)
        .and_then(Value::as_dictionary)
        .and_then(|c| c.get("$classname"))
        .and_then(Value::as_string);
    if root.get("$archiver").and_then(Value::as_string) != Some("NSKeyedArchiver")
        || !matches!(class, Some("SilicaBrush" | "ValkyrieBrush"))
    {
        return Err(format_error("不支持的 Procreate 画笔对象类型"));
    }
    let field = |key: &str| main.get(key).and_then(|v| resolve(v).or(Some(v)));
    let scalar = |key: &str| {
        field(key)
            .and_then(|v| {
                v.as_real()
                    .or_else(|| v.as_signed_integer().map(|n| n as f64))
            })
            .filter(|v| v.is_finite())
    };
    if ![
        "paintSize",
        "maxSize",
        "plotSpacing",
        "shapeRoundness",
        "paintOpacity",
    ]
    .iter()
    .any(|key| scalar(key).is_some())
    {
        return Err(format_error("此画笔未包含可映射的参数"));
    }
    let get = |key, default, min, max| number(scalar(key), default, min, max);
    let text = |key| {
        field(key)
            .and_then(Value::as_string)
            .filter(|s| *s != "$null")
    };
    let mut recipe = shape.unwrap_or_else(|| {
        let mut r = base_recipe();
        match text("bundledShapePath") {
            Some("Brush-Preset-Soft.png") => r.profile.hardness = 0.0,
            Some("Brush-Preset-Oval.png") => r.profile.roundness = 0.5,
            _ => {}
        }
        r
    });
    let hi = get("maxSize", 1.0, 0.0, 16.0);
    let lo = get("minSize", 0.0, 0.0, hi);
    // Procreate stores canvas-relative slider values. Use InkStone's 512 px size range.
    recipe.size = ((lo + get("paintSize", 0.5, 0.0, 1.0) * (hi - lo)) * 512.0).clamp(1.0, 512.0);
    let hi = get("maxOpacity", 1.0, 0.0, 1.0);
    let lo = get("minOpacity", 0.0, 0.0, hi);
    recipe.opacity = lo + get("paintOpacity", 1.0, 0.0, 1.0) * (hi - lo);
    let p = &mut recipe.profile;
    p.spacing = get("plotSpacing", p.spacing, 0.02, 1.5);
    p.roundness = (p.roundness * get("shapeRoundness", 1.0, 0.05, 1.0)).max(0.05);
    p.angle += get(
        "shapeAngle",
        0.0,
        -std::f32::consts::TAU,
        std::f32::consts::TAU,
    )
    .to_degrees();
    p.follow_direction = get("shapeRotation", 0.0, -1.0, 1.0) >= 0.5;
    p.flow = get("dynamicsGlazedFlow", 1.0, 0.01, 1.0);
    p.size_pressure_min = 1.0 - get("dynamicsPressureSize", 0.0, 0.0, 1.0);
    p.pressure_size_enabled = p.size_pressure_min < 1.0;
    p.flow_pressure_min = 1.0 - get("dynamicsPressureOpacity", 0.0, 0.0, 1.0);
    p.pressure_flow_enabled = p.flow_pressure_min < 1.0;
    p.opacity_uses_pressure = Some(get("dynamicsPressureOpacityTransfer", 0.0, 0.0, 1.0) > 0.0);
    p.tilt_enabled = get("dynamicsTiltSize", 0.0, -1.0, 1.0) != 0.0;
    p.smoothing = get("plotSmoothing", 0.0, 0.0, 1.0).max(get(
        "plotMovingAverageStabilization",
        0.0,
        0.0,
        1.0,
    ));
    Ok(preset(text("name").unwrap_or(fallback), group, recipe))
}
