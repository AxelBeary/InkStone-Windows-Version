//! Willow (柳叶笔) live even-odd polygon fill/erase stroke & antialiased tile rasterizer.
//! Ported from `Willow.swift`.

use std::collections::{HashMap, HashSet};
use uuid::Uuid;

use crate::color::InkColor;
use crate::error::InkResult;
use crate::gpu_backend::{GpuBackend, GpuFormat};
use crate::selection::PixelMask;
use crate::types::{
    clamp_f32, tile_keys_in_rect, PaintGpu, PointF, RectF, TileKey, WillowMode, TILE_SIDE,
};

#[derive(Debug, Clone, Copy)]
pub enum PathOp {
    MoveTo(PointF),
    LineTo(PointF),
    QuadTo { control: PointF, end: PointF },
}

/// Pure-Rust antialiased even-odd path rasterizer for 256×256 Willow tiles.
/// Uses adaptive quadratic flattening and 4-subscanline analytical coverage.
pub struct WillowRasterizer {
    scratch: Vec<u8>,
}

impl WillowRasterizer {
    pub fn new() -> Self {
        Self {
            scratch: vec![0u8; (TILE_SIDE * TILE_SIDE) as usize],
        }
    }

    /// Rasterizes closed `ops` (appending line to `tip` and closing to `anchor`) in
    /// document space into a 256×256 tile at `key`, clipped to `limits`.
    /// Returns `Some(&[u8])` if at least one pixel has non-zero coverage.
    pub fn rasterize_tile<T: Clone>(
        &mut self,
        ops: &[PathOp],
        anchor: PointF,
        tip: PointF,
        key: TileKey,
        limits: RectF,
        selection: Option<&PixelMask<T>>,
    ) -> Option<&[u8]> {
        let tile_rect = key.rect();
        let clipped = tile_rect.intersection(limits);
        if clipped.is_empty() {
            return None;
        }

        // Flatten polygon edges in document space.
        let mut poly = Vec::<PointF>::with_capacity(ops.len() + 8);
        let mut cur = anchor;
        for &op in ops {
            match op {
                PathOp::MoveTo(p) => {
                    cur = p;
                    poly.push(p);
                }
                PathOp::LineTo(p) => {
                    if p != cur {
                        poly.push(p);
                        cur = p;
                    }
                }
                PathOp::QuadTo { control, end } => {
                    // Quadratic corner bends have radius <= 0.7px; 4 chords give < 0.01px error.
                    const STEPS: usize = 4;
                    for step in 1..=STEPS {
                        let t = (step as f32) / (STEPS as f32);
                        let inv = 1.0 - t;
                        let pt = PointF::new(
                            inv * inv * cur.x + 2.0 * inv * t * control.x + t * t * end.x,
                            inv * inv * cur.y + 2.0 * inv * t * control.y + t * t * end.y,
                        );
                        poly.push(pt);
                    }
                    cur = end;
                }
            }
        }
        if tip != cur {
            poly.push(tip);
        }
        if poly.len() < 3 {
            return None;
        }

        self.scratch.fill(0);

        let tx0 = tile_rect.x;
        let ty0 = tile_rect.y;
        let clip_x0 = (clipped.min_x() - tx0).clamp(0.0, TILE_SIDE as f32);
        let clip_x1 = (clipped.max_x() - tx0).clamp(0.0, TILE_SIDE as f32);
        let clip_y0 = ((clipped.min_y() - ty0).floor() as i32).clamp(0, TILE_SIDE);
        let clip_y1 = ((clipped.max_y() - ty0).ceil() as i32).clamp(0, TILE_SIDE);
        if clip_y1 <= clip_y0 || clip_x1 <= clip_x0 {
            return None;
        }

        // Precompute polygon y-bounds to skip untouched rows rapidly.
        let mut py_min = f32::INFINITY;
        let mut py_max = f32::NEG_INFINITY;
        for p in &poly {
            py_min = py_min.min(p.y);
            py_max = py_max.max(p.y);
        }
        let row_start = clip_y0.max(((py_min - ty0).floor() as i32).clamp(0, TILE_SIDE));
        let row_end = clip_y1.min(((py_max - ty0).ceil() as i32).clamp(0, TILE_SIDE));
        if row_end <= row_start {
            return None;
        }

        // 4 subscanlines per pixel row with analytical horizontal coverage -> 256-level crisp AA.
        const SUBS: [f32; 4] = [0.125, 0.375, 0.625, 0.875];
        let mut xs = Vec::<f32>::with_capacity(16);
        let side = TILE_SIDE as usize;
        let mut any_nonzero = false;

        for ly in row_start..row_end {
            let mut row_cov = [0.0f32; TILE_SIDE as usize];
            let mut row_touched = false;
            for &sub in &SUBS {
                let scan_y = ty0 + (ly as f32) + sub;
                xs.clear();
                let mut a = *poly.last().unwrap();
                for &b in &poly {
                    if (a.y > scan_y) != (b.y > scan_y) {
                        let ix = a.x + (scan_y - a.y) * (b.x - a.x) / (b.y - a.y);
                        xs.push(ix - tx0);
                    }
                    a = b;
                }
                if xs.len() < 2 {
                    continue;
                }
                xs.sort_by(|u, v| u.total_cmp(v));
                let mut k = 0;
                while k + 1 < xs.len() {
                    let lo = xs[k].clamp(clip_x0, clip_x1);
                    let hi = xs[k + 1].clamp(clip_x0, clip_x1);
                    if hi > lo {
                        row_touched = true;
                        let ix0 = (lo.floor() as i32).clamp(0, TILE_SIDE - 1);
                        let ix1 = (hi.ceil() as i32).clamp(0, TILE_SIDE);
                        for lx in ix0..ix1 {
                            let cov = (hi.min((lx + 1) as f32) - lo.max(lx as f32)).max(0.0);
                            row_cov[lx as usize] += cov * 0.25;
                        }
                    }
                    k += 2;
                }
            }
            if row_touched {
                let base = (ly as usize) * side;
                for lx in 0..side {
                    let v = (row_cov[lx] * 255.0).round().clamp(0.0, 255.0) as u8;
                    if v != 0 {
                        self.scratch[base + lx] = v;
                        any_nonzero = true;
                    }
                }
            }
        }

        if !any_nonzero {
            return None;
        }

        if let Some(sel) = selection {
            let sel_bytes = sel.bytes_in(tile_rect);
            let mut still_nonzero = false;
            for i in 0..self.scratch.len() {
                let v = ((self.scratch[i] as u32 * sel_bytes[i] as u32 + 127) / 255) as u8;
                self.scratch[i] = v;
                if v != 0 {
                    still_nonzero = true;
                }
            }
            if !still_nonzero {
                return None;
            }
        }

        Some(&self.scratch)
    }
}

impl Default for WillowRasterizer {
    fn default() -> Self {
        Self::new()
    }
}

/// Active Willow polygon fill/erase stroke.
pub struct WillowStroke<T: Clone> {
    pub layer: Uuid,
    pub revision: u64,
    pub selection_id: Option<u64>,
    pub mode: WillowMode,
    pub on_mask: bool,
    color: InkColor,
    opacity: f32,
    alpha_locked: bool,
    paint_flags: u32,
    limits: RectF,
    anchor: PointF,
    corner_radius: f32,
    outline: Vec<PathOp>,
    previous: Option<PointF>,
    tip: PointF,
    pending: HashSet<TileKey>,
    pub tiles: HashMap<TileKey, T>,
    pub display_tiles: HashMap<TileKey, T>,
    rasterizer: WillowRasterizer,
}

impl<T: Clone> WillowStroke<T> {
    #[allow(clippy::too_many_arguments)]
    pub fn new(
        layer: Uuid,
        revision: u64,
        selection_id: Option<u64>,
        on_mask: bool,
        layer_alpha_lock: bool,
        doc_bounds: RectF,
        selection_bounds: Option<RectF>,
        start: PointF,
        zoom: f32,
        color: InkColor,
        opacity: f32,
        mode: WillowMode,
        pigment: bool,
    ) -> Self {
        let alpha_locked = on_mask || layer_alpha_lock;
        let paint_flags = PaintGpu::flags(
            alpha_locked,
            mode == WillowMode::Erase && !on_mask,
            pigment && !on_mask && mode != WillowMode::Erase,
        );
        let limits = match selection_bounds {
            Some(sb) => doc_bounds.intersection(sb),
            None => doc_bounds,
        };
        let resolved_color = if on_mask {
            if mode == WillowMode::Erase {
                InkColor::BLACK
            } else {
                color.grayscale()
            }
        } else {
            color
        };
        Self {
            layer,
            revision,
            selection_id,
            mode,
            on_mask,
            color: resolved_color,
            opacity: clamp_f32(opacity, 0.0, 1.0),
            alpha_locked,
            paint_flags,
            limits,
            anchor: start,
            corner_radius: (0.45 / zoom.max(0.01)).min(0.7),
            outline: vec![PathOp::MoveTo(start)],
            previous: None,
            tip: start,
            pending: HashSet::new(),
            tiles: HashMap::new(),
            display_tiles: HashMap::new(),
            rasterizer: WillowRasterizer::new(),
        }
    }

    pub fn is_current(
        &self,
        editing_mask: bool,
        active: Uuid,
        revision: u64,
        selection_id: Option<u64>,
    ) -> bool {
        editing_mask == self.on_mask
            && active == self.layer
            && revision == self.revision
            && selection_id == self.selection_id
    }

    pub fn append(&mut self, point: PointF) {
        let length = self.tip.distance(point);
        if length <= 0.00001 {
            return;
        }
        if let Some(previous) = self.previous {
            let incoming = previous.distance(self.tip);
            if incoming > 0.00001 {
                let dx = (point.x - self.tip.x) / length;
                let dy = (point.y - self.tip.y) / length;
                let ix = (self.tip.x - previous.x) / incoming;
                let iy = (self.tip.y - previous.y) / incoming;
                if ix * dx + iy * dy > 0.65 {
                    let r = self.corner_radius.min(length.min(incoming) * 0.3);
                    self.outline.push(PathOp::LineTo(PointF::new(
                        self.tip.x - ix * r,
                        self.tip.y - iy * r,
                    )));
                    self.outline.push(PathOp::QuadTo {
                        control: self.tip,
                        end: PointF::new(self.tip.x + dx * r, self.tip.y + dy * r),
                    });
                } else {
                    self.outline.push(PathOp::LineTo(self.tip));
                }
            } else {
                self.outline.push(PathOp::LineTo(self.tip));
            }
            self.mark_changed_triangle(self.tip, point);
        }
        self.previous = Some(self.tip);
        self.tip = point;
    }

    fn mark_changed_triangle(&mut self, a: PointF, b: PointF) {
        let halo = 2.0f32;
        let vertices = [self.anchor, a, b];
        let min_x = self.anchor.x.min(a.x).min(b.x);
        let max_x = self.anchor.x.max(a.x).max(b.x);
        let min_y = self.anchor.y.min(a.y).min(b.y);
        let max_y = self.anchor.y.max(a.y).max(b.y);
        let span = RectF::from_edges(min_x, min_y, max_x, max_y)
            .inset(-halo, -halo)
            .integral()
            .intersection(self.limits);
        if span.is_empty() {
            return;
        }
        let r0 = (span.min_y() as i32).div_euclid(TILE_SIDE);
        let r1 = ((span.max_y().ceil() as i32) - 1).div_euclid(TILE_SIDE);
        for row in r0..=r1 {
            let y = (row * TILE_SIDE) as f32;
            let low = y - halo;
            let high = y + (TILE_SIDE as f32) + halo;
            let mut left = f32::INFINITY;
            let mut right = f32::NEG_INFINITY;
            for i in 0..3 {
                let p = vertices[i];
                let q = vertices[(i + 1) % 3];
                if p.y >= low && p.y <= high {
                    left = left.min(p.x);
                    right = right.max(p.x);
                }
                for edge in [low, high] {
                    if p.y.min(q.y) < edge && edge < p.y.max(q.y) {
                        let x = p.x + (q.x - p.x) * ((edge - p.y) / (q.y - p.y));
                        left = left.min(x);
                        right = right.max(x);
                    }
                }
            }
            if left > right {
                continue;
            }
            let strip = RectF::new(
                left - halo,
                y,
                right - left + 2.0 * halo,
                TILE_SIDE as f32,
            );
            for k in tile_keys_in_rect(strip, self.limits) {
                self.pending.insert(k);
            }
        }
    }

    pub fn take_pending(&mut self, viewport: Option<RectF>) -> Vec<TileKey> {
        let updating: Vec<TileKey> = match viewport {
            Some(view) => self
                .pending
                .iter()
                .copied()
                .filter(|k| view.intersects(k.rect()))
                .collect(),
            None => self.pending.iter().copied().collect(),
        };
        for k in &updating {
            self.pending.remove(k);
        }
        updating
    }

    pub fn render_tile<G: GpuBackend<Texture = T>>(
        &mut self,
        key: TileKey,
        original: Option<&T>,
        selection: Option<&PixelMask<T>>,
        gpu: &G,
        batch: &mut G::Batch,
    ) -> InkResult<Option<T>> {
        if original.is_none() && (self.mode != WillowMode::Fill || self.alpha_locked) {
            self.tiles.remove(&key);
            self.display_tiles.remove(&key);
            return Ok(None);
        }
        let Some(mask_bytes) = self.rasterizer.rasterize_tile(
            &self.outline,
            self.anchor,
            self.tip,
            key,
            self.limits,
            selection,
        ) else {
            self.tiles.remove(&key);
            self.display_tiles.remove(&key);
            return Ok(None);
        };
        let mask_tex = gpu.alloc_texture(
            TILE_SIDE as u32,
            TILE_SIDE as u32,
            GpuFormat::R8Unorm,
            false,
        )?;
        gpu.upload_r8(
            &mask_tex,
            0,
            0,
            TILE_SIDE as u32,
            TILE_SIDE as u32,
            mask_bytes,
            TILE_SIDE as usize,
        )?;
        let result = match self.tiles.get(&key) {
            Some(existing) => existing.clone(),
            None => gpu.alloc_tile()?,
        };
        let empty = gpu.empty_tile();
        let orig = original.unwrap_or(&empty);
        let ink = [self.color.r, self.color.g, self.color.b, self.opacity];
        gpu.dispatch_paint_willow(batch, &result, orig, &mask_tex, ink, self.paint_flags);
        self.tiles.insert(key, result.clone());
        Ok(Some(result))
    }

    pub fn outline_points(&self) -> Vec<PointF> {
        let mut pts = Vec::with_capacity(self.outline.len() + 2);
        for &op in &self.outline {
            match op {
                PathOp::MoveTo(p) | PathOp::LineTo(p) => pts.push(p),
                PathOp::QuadTo { end, .. } => pts.push(end),
            }
        }
        pts.push(self.tip);
        pts
    }
}
