use super::*;

// Fit an ellipse to the alpha-weighted stamp. Sparse texture and soft edges
// produce fewer fully covered pixels than solid ink in the same footprint.
pub(super) fn sample(width: u32, height: u32, depth: u8, data: &[u8]) -> Option<BrushRecipe> {
    let (w, h) = (width as usize, height as usize);
    let stride = match depth {
        8 => 1,
        16 => 2,
        _ => return None,
    };
    if w == 0 || h == 0 || w.checked_mul(h)?.checked_mul(stride)? != data.len() {
        return None;
    }
    let step = ((w.max(h) + 511) / 512).max(1);
    let mut mass = 0.0;
    let (mut sx, mut sy, mut xx, mut yy, mut xy) = (0.0, 0.0, 0.0, 0.0, 0.0);
    let (mut core, mut visible) = (0, 0);
    for y in (0..h).step_by(step) {
        for x in (0..w).step_by(step) {
            let a = data[(y * w + x) * stride];
            if a == 0 {
                continue;
            }
            visible += u32::from(a >= 12);
            core += u32::from(a >= 220);
            let (x, y, a) = (x as f64, y as f64, a as f64);
            mass += a;
            sx += x * a;
            sy += y * a;
            xx += x * x * a;
            yy += y * y * a;
            xy += x * y * a;
        }
    }
    if mass == 0.0 {
        return None;
    }
    let (x, y) = (sx / mass, sy / mass);
    let (vx, vy, cov) = (xx / mass - x * x, yy / mass - y * y, xy / mass - x * y);
    let spread = (vx - vy).hypot(2.0 * cov);
    let major = vx + vy + spread;
    let mut recipe = base_recipe();
    recipe.size = w.max(h).clamp(1, 512) as f32;
    if major > 0.0 {
        recipe.profile.roundness =
            (((vx + vy - spread) / major).max(0.0).sqrt() as f32).clamp(0.05, 1.0);
        recipe.profile.angle = (0.5 * (2.0 * cov).atan2(vx - vy)).to_degrees() as f32;
    }
    recipe.profile.hardness = (core as f32 / visible.max(1) as f32).sqrt();
    Some(recipe)
}
