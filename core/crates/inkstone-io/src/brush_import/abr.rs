use super::*;
use brushkit_abr::{parse_abr_all_deferred_without_patterns, BrushDescriptor};

pub(super) fn read(bytes: &[u8], stem: &str, capacity: usize) -> IoResult<Pack> {
    let source = parse_abr_all_deferred_without_patterns(bytes).map_err(format_error)?;
    let pack = &source.pack;
    let declared = pack
        .preset_count
        .max(pack.brushes.len() + pack.computed_presets.len());
    if declared > capacity {
        return Err(format_error("ABR 笔刷数量超过本批次上限。"));
    }
    let mut recipes = Vec::new();
    let mut pixel_budget = 256_usize << 20;
    for (index, brush) in pack.brushes.iter().enumerate() {
        let needed = source.tip_decoded_len(index);
        if needed == 0 || needed > (32 << 20) || needed > pixel_budget {
            continue;
        }
        pixel_budget -= needed;
        let Ok(tip) = source.decode_tip(index) else {
            continue;
        };
        let Some(mut recipe) = super::tip::sample(tip.width, tip.height, tip.depth, &tip.data)
        else {
            continue;
        };
        apply_descriptor(&mut recipe, &brush.descriptor);
        recipes.push((brush.preset_index, &brush.name, recipe));
    }
    for brush in &pack.computed_presets {
        let Some(geometry) = &brush.descriptor.computed else {
            continue;
        };
        if !geometry
            .diameter_px
            .is_some_and(|d| d.is_finite() && d > 0.0)
        {
            continue;
        }
        let mut recipe = base_recipe();
        recipe.size = number(geometry.diameter_px, recipe.size, 1.0, 512.0);
        recipe.profile.hardness = percent(geometry.hardness_pct, 1.0);
        recipe.profile.roundness = percent(geometry.roundness_pct, 1.0).max(0.05);
        recipe.profile.angle = number(geometry.angle_deg, 0.0, -360.0, 360.0);
        apply_descriptor(&mut recipe, &brush.descriptor);
        recipes.push((brush.preset_index, &brush.name, recipe));
    }
    recipes.sort_by_key(|r| r.0.unwrap_or(usize::MAX));
    let group = folder(stem);
    let skipped = declared.saturating_sub(recipes.len());
    let presets = recipes
        .into_iter()
        .enumerate()
        .map(|(i, (_, name, recipe))| {
            preset(&label(name, &format!("{stem} {}", i + 1)), &group, recipe)
        })
        .collect();
    let note = (skipped != 0).then(|| {
        format!(
            "ABR {}：跳过 {skipped} 支无可用笔尖、超出解码限制或不支持的笔刷。",
            pack.version
        )
    });
    Ok(Pack {
        presets,
        skipped,
        note,
    })
}

fn percent(value: Option<f64>, default: f32) -> f32 {
    number(value.map(|p| p * 0.01), default, 0.0, 1.0)
}

fn apply_descriptor(recipe: &mut BrushRecipe, desc: &BrushDescriptor) {
    recipe.size = number(desc.diameter_px, recipe.size, 1.0, 512.0);
    let profile = &mut recipe.profile;
    profile.roundness = percent(desc.shape_roundness_pct, profile.roundness).max(0.05);
    profile.angle = number(desc.shape_angle_deg, profile.angle, -360.0, 360.0);
    profile.spacing = number(
        desc.spacing_pct.map(|s| s * 0.01),
        profile.spacing,
        0.02,
        1.5,
    );
    profile.pressure_size_enabled = desc.pressure_size_control == Some(2);
    profile.size_pressure_min = percent(desc.minimum_diameter_pct, 0.0);
    profile.pressure_flow_enabled = desc.flow_control == Some(2);
    profile.opacity_uses_pressure = Some(desc.pressure_opacity_control == Some(2));
    profile.follow_direction = desc.angle_control == Some(6);
    profile.tilt_enabled = desc.angle_control == Some(3);
    if let Some(options) = &desc.tool_options {
        recipe.opacity = percent(options.opacity_pct.map(f64::from), recipe.opacity);
        profile.flow = percent(options.flow_pct.map(f64::from), profile.flow).max(0.01);
        if options.smoothing != Some(false) {
            profile.smoothing = percent(options.smoothing_pct, 0.0);
        }
    }
}
