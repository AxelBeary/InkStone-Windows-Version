//! Sparse Move & Free Transform (`Floating`), Selection commands, Bucket fill,
//! Gradient apply, Fill/Clear pixels, and Clipboard RGBA copy/paste.
//! Ported from `LayerActions.swift`, `Selection.swift`, `Gradient.swift`, and `Pasteboard.swift`.

use std::collections::{HashMap, HashSet};
use std::sync::Arc;
use uuid::Uuid;

use crate::color::InkColor;
use crate::document::{Layer, Painting};
use crate::error::{InkError, InkResult};
use crate::gpu_backend::{GpuBackend, GpuFormat};
use crate::gradient::{ColorGradient, GradientOperation};
use crate::selection::{expand_mask, feather_mask, lasso_rasterize, wand_select, PixelMask};
use crate::types::{
    clamp_f32, clamp_i32, tile_keys_in_rect, Affine2D, Blend, LayerInfo, LayerKind, MaskOp, PointF,
    RectF, RegionGpu, TileKey, WandOptions, WarpGpu, TILE_BYTES, TILE_SIDE,
};

use super::Engine;

/// One gesture samples a copy-on-write document and combines every tolerance with the same selection.
pub struct WandDrag<G: GpuBackend> {
    gpu: Arc<G>,
    document: Option<Painting<G::Texture>>,
    blend_preview: Option<(Uuid, Blend)>,
    source: Vec<u8>,
    base: Option<PixelMask<G::Texture>>,
    result: Option<PixelMask<G::Texture>>,
    generation: u64,
    active_layer: Uuid,
    editing_mask: bool,
    width: i32,
    height: i32,
    seed: (i32, i32),
    options: WandOptions,
    op: MaskOp,
}

impl<G: GpuBackend> WandDrag<G> {
    /// Runs on a worker without holding the editor or session lock, including the GPU readback.
    pub fn compute(&mut self, tolerance: i32) -> InkResult<()> {
        if let Some(doc) = self.document.take() {
            let mut reader = Engine::new(self.gpu.clone(), 1, 1)?;
            reader.doc = doc;
            reader.dirty = reader.doc.visible_painted_keys();
            reader.blend_preview = self.blend_preview;
            self.source = reader.wand_source_pixels(self.options.sample_all_layers)?;
        }
        let options = WandOptions { tolerance, ..self.options };
        let mut bytes = wand_select(&self.source, self.width, self.height, self.seed.0, self.seed.1, options);
        if self.op != MaskOp::Replace && self.base.is_some() {
            bytes = PixelMask::combine(self.base.as_ref(), &bytes, self.op, None);
        }
        self.result = Some(PixelMask::new(&bytes, self.width, self.height, self.gpu.as_ref(), None, 0)?);
        Ok(())
    }
}

#[derive(Clone)]
pub struct LiftedPatch<T: Clone> {
    pub core: RectF,
    pub sample_bounds: RectF,
    pub texture: T,
}

#[derive(Clone)]
pub struct Floating<T: Clone> {
    pub id: Uuid,
    pub bounds: RectF,
    pub source: Vec<LiftedPatch<T>>,
    pub original_keys: HashSet<TileKey>,
    canvas: RectF,
    pub transform: Affine2D,
    pub affected_keys: HashSet<TileKey>,
    pub projected: HashMap<TileKey, Vec<usize>>,
}

impl<T: Clone> Floating<T> {
    pub fn new(
        id: Uuid,
        bounds: RectF,
        source: Vec<LiftedPatch<T>>,
        original_keys: HashSet<TileKey>,
        canvas: RectF,
    ) -> Self {
        Self {
            id,
            bounds,
            source,
            affected_keys: original_keys.clone(),
            original_keys,
            canvas,
            transform: Affine2D::IDENTITY,
            projected: HashMap::new(),
        }
    }

    pub fn move_to(&mut self, matrix: Affine2D) {
        self.transform = matrix;
        self.projected.clear();
        self.affected_keys = self.original_keys.clone();
        for (i, patch) in self.source.iter().enumerate() {
            let footprint = patch.core.inset(-0.5, -0.5).applying(&matrix).integral();
            for key in tile_keys_in_rect(footprint, self.canvas) {
                self.projected.entry(key).or_default().push(i);
                self.affected_keys.insert(key);
            }
        }
    }

    pub fn corners(&self) -> [PointF; 4] {
        [
            PointF::new(self.bounds.min_x(), self.bounds.min_y()).applying(&self.transform),
            PointF::new(self.bounds.max_x(), self.bounds.min_y()).applying(&self.transform),
            PointF::new(self.bounds.max_x(), self.bounds.max_y()).applying(&self.transform),
            PointF::new(self.bounds.min_x(), self.bounds.max_y()).applying(&self.transform),
        ]
    }
}

impl<G: GpuBackend> Engine<G> {
    // -------------------------------------------------------------------------
    // Move & Free Transform (exact port of LayerActions.swift)
    // -------------------------------------------------------------------------

    pub(crate) fn transform_regions(
        &self,
        id: Uuid,
        mask: Option<&PixelMask<G::Texture>>,
    ) -> InkResult<(RectF, HashMap<TileKey, RectF>)> {
        let Some(layer) = self.doc.layers.get(&id) else {
            return Ok((RectF::NULL, HashMap::new()));
        };
        let plane = if self.doc.editing_mask() && id == self.doc.active {
            layer.layer_mask.as_ref()
        } else {
            None
        };
        let source_tiles = plane.map(|p| &p.tiles).unwrap_or(&layer.tiles);
        let entries: Vec<(TileKey, G::Texture)> = source_tiles
            .iter()
            .filter(|(&key, _)| {
                mask.map(|m| m.bounds.intersects(key.rect())).unwrap_or(true)
            })
            .map(|(&k, t)| (k, t.clone()))
            .collect();
        if entries.is_empty() {
            return Ok((RectF::NULL, HashMap::new()));
        }

        let (sel_tex, sel_map) = match mask {
            Some(m) => (m.texture.clone(), m.texture_mapping()),
            None => (self.gpu.full_mask_tex(), [0, 0, 255, 0]),
        };
        let mask_bg = plane.map(|p| (p.background as f32) / 255.0).unwrap_or(-1.0);
        let boxes = self.gpu.compute_bounds(
            &entries,
            self.doc.width,
            self.doc.height,
            &sel_tex,
            sel_map,
            mask_bg,
        )?;

        let to_rect = |v: [u32; 4]| -> RectF {
            if v[2] > v[0] && v[3] > v[1] {
                RectF::new(
                    v[0] as f32,
                    v[1] as f32,
                    (v[2] - v[0]) as f32,
                    (v[3] - v[1]) as f32,
                )
            } else {
                RectF::NULL
            }
        };

        let mut bounds = RectF::NULL;
        let mut tiles = HashMap::new();
        for ((key, _), (alpha_box, rgb_box)) in entries.iter().zip(boxes.into_iter()) {
            bounds = bounds.union(to_rect(alpha_box));
            let area = to_rect(rgb_box);
            if !area.is_empty() {
                tiles.insert(*key, area);
            }
        }
        let clipped_tiles: HashMap<TileKey, RectF> = tiles
            .into_iter()
            .filter_map(|(k, area)| {
                let c = area.intersection(bounds);
                if c.is_empty() {
                    None
                } else {
                    Some((k, c))
                }
            })
            .collect();
        Ok((bounds, clipped_tiles))
    }

    pub fn layer_bounds(
        &self,
        id: Uuid,
        mask: Option<&PixelMask<G::Texture>>,
    ) -> InkResult<RectF> {
        Ok(self.transform_regions(id, mask)?.0)
    }

    pub fn start_transform(&mut self) -> InkResult<bool> {
        if self.floating.is_some() {
            return Ok(true);
        }
        self.end_stroke()?;
        let id = self.doc.active;
        let editable = self.doc.editing_mask()
            || self.doc.layers.get(&id).map(|l| l.info.kind) == Some(LayerKind::Paint);
        if !editable || !self.doc.is_visible(id) {
            self.push_message("请选择可见的绘画图层");
            return Ok(false);
        }
        let (box_rect, tile_areas) = self.transform_regions(id, self.mask.as_ref())?;
        if box_rect.is_empty() {
            self.push_message("当前图层或选区没有可变换的像素");
            return Ok(false);
        }
        let core_rects: Vec<RectF> = tile_areas.values().copied().collect();
        let padded: Vec<RectF> = core_rects
            .iter()
            .map(|r| r.inset(-1.0, -1.0).intersection(box_rect))
            .collect();
        let sparse_cost: f32 = padded
            .iter()
            .map(|r| r.width * r.height + 4096.0)
            .sum();

        let mut batch = self.gpu.begin_batch()?;
        let mut patches = Vec::new();
        if box_rect.width * box_rect.height > sparse_cost * 2.0 {
            for (core, sampling) in core_rects.into_iter().zip(padded.into_iter()) {
                let tex = self.lift_into_batch(id, sampling, &mut batch)?;
                patches.push(LiftedPatch {
                    core,
                    sample_bounds: sampling,
                    texture: tex,
                });
            }
        } else {
            let tex = self.lift_into_batch(id, box_rect, &mut batch)?;
            patches.push(LiftedPatch {
                core: box_rect,
                sample_bounds: box_rect,
                texture: tex,
            });
        }
        self.gpu.submit_batch(batch)?;
        let original_keys: HashSet<TileKey> = tile_areas.keys().copied().collect();
        self.floating = Some(Floating::new(
            id,
            box_rect,
            patches,
            original_keys,
            self.doc.bounds(),
        ));
        self.mark_canvas_dirty();
        Ok(true)
    }

    pub fn lifted_texture(&self, id: Uuid, box_rect: RectF) -> InkResult<G::Texture> {
        let mut batch = self.gpu.begin_batch()?;
        let tex = self.lift_into_batch(id, box_rect, &mut batch)?;
        self.gpu.submit_batch(batch)?;
        Ok(tex)
    }

    fn lift_into_batch(
        &self,
        id: Uuid,
        box_rect: RectF,
        batch: &mut G::Batch,
    ) -> InkResult<G::Texture> {
        let w = box_rect.width.max(1.0) as u32;
        let h = box_rect.height.max(1.0) as u32;
        let src = self.gpu.alloc_texture(w, h, GpuFormat::Rgba8Unorm, false)?;
        self.gpu.fill_tex(batch, &src, [0.0; 4]);
        let (sel_tex, sel_map) = self.selection_binding();
        let on_mask = self.doc.editing_mask() && id == self.doc.active;
        for key in tile_keys_in_rect(box_rect, self.doc.bounds()) {
            let Some(tile) = self
                .doc
                .layers
                .get(&id)
                .and_then(|l| l.plane_tile(on_mask, key))
            else {
                continue;
            };
            let r = box_rect.intersection(key.rect());
            let reg = RegionGpu::new(r, key, PointF::new(box_rect.min_x(), box_rect.min_y()));
            self.gpu
                .dispatch_lift(batch, &src, tile, &sel_tex, sel_map, &reg);
        }
        Ok(src)
    }

    pub fn set_transform(&mut self, transform: Affine2D) -> InkResult<()> {
        if !transform.is_finite() || transform.determinant().abs() <= 0.00001 {
            return Ok(());
        }
        let Some(f) = &mut self.floating else {
            return Ok(());
        };
        let previous = f.affected_keys.clone();
        f.move_to(transform);
        let current = f.affected_keys.clone();
        self.dirty.extend(previous.iter().copied());
        self.dirty.extend(current.iter().copied());
        for key in previous.difference(&current) {
            let any_layer_has = self.doc.layers.values().any(|l| {
                l.tiles.contains_key(key)
                    || l.layer_mask
                        .as_ref()
                        .map(|m| m.tiles.contains_key(key))
                        .unwrap_or(false)
            });
            if !any_layer_has {
                self.cache.remove(key);
                self.dirty.remove(key);
            }
        }
        self.stale_preview = current.clone();
        self.transform_preview.retain(|k, _| current.contains(k));
        self.mark_canvas_dirty();
        Ok(())
    }

    pub(crate) fn warp_tile(
        &self,
        key: TileKey,
        f: &Floating<G::Texture>,
        batch: &mut G::Batch,
        dst: &G::Texture,
    ) {
        let Some(v) = f.transform.inverted() else {
            return;
        };
        let edges = |r: RectF| -> [i32; 4] {
            [
                r.min_x() as i32,
                r.min_y() as i32,
                r.max_x() as i32,
                r.max_y() as i32,
            ]
        };
        let origin = [
            key.x * TILE_SIDE,
            key.y * TILE_SIDE,
            self.doc.width,
            self.doc.height,
        ];
        let on_mask = self.doc.editing_mask();
        let gray_flag = if on_mask {
            self.doc
                .layers
                .get(&f.id)
                .and_then(|l| l.layer_mask.as_ref())
                .map(|m| (m.background as i32) + 1)
                .unwrap_or(0)
        } else {
            0
        };
        let empty = self.gpu.empty_tile();
        let src_tile = self
            .doc
            .layers
            .get(&f.id)
            .and_then(|l| l.plane_tile(on_mask, key))
            .unwrap_or(&empty);
        let (sel_tex, sel_map) = self.selection_binding();

        let encode = |batch: &mut G::Batch, patch: Option<&LiftedPatch<G::Texture>>, pass: i32| {
            let mut w = WarpGpu {
                inv_x: [v.a, v.c, v.tx, 0.0],
                inv_y: [v.b, v.d, v.ty, 0.0],
                source: edges(f.bounds),
                core: [0; 4],
                sample_origin_and_pass: [0, 0, pass, gray_flag],
            };
            let floating_tex = match patch {
                Some(p) => {
                    w.core = edges(p.core);
                    w.sample_origin_and_pass = [
                        p.sample_bounds.min_x() as i32,
                        p.sample_bounds.min_y() as i32,
                        pass,
                        gray_flag,
                    ];
                    &p.texture
                }
                None => &empty,
            };
            self.gpu.dispatch_warp(
                batch,
                dst,
                src_tile,
                floating_tex,
                &sel_tex,
                sel_map,
                origin,
                &w,
            );
        };

        if f.source.len() == 1 {
            encode(batch, Some(&f.source[0]), 1);
        } else {
            encode(batch, None, 0);
            if let Some(indices) = f.projected.get(&key) {
                for &idx in indices {
                    encode(batch, Some(&f.source[idx]), 2);
                }
            }
        }
    }

    pub fn cancel_transform(&mut self) {
        if self.floating.is_none() {
            return;
        }
        self.floating = None;
        self.invalidate();
    }

    pub fn apply_transform(&mut self) -> InkResult<()> {
        let Some(f) = self.floating.clone() else {
            return Ok(());
        };
        if f.transform.is_identity() {
            self.cancel_transform();
            return Ok(());
        }
        let before = self.snapshot();
        let mut batch = self.gpu.begin_batch()?;
        let touched: Vec<TileKey> = f.affected_keys.iter().copied().collect();
        let mut replaced: Vec<(TileKey, G::Texture)> = Vec::with_capacity(touched.len());
        for &key in &touched {
            let needs_warp =
                !self.transform_preview.contains_key(&key) || self.stale_preview.contains(&key);
            let tile = match self.transform_preview.get(&key) {
                Some(t) => t.clone(),
                None => self.gpu.alloc_tile()?,
            };
            if needs_warp {
                self.warp_tile(key, &f, &mut batch, &tile);
            }
            replaced.push((key, tile));
        }
        self.gpu.submit_batch(batch)?;

        let on_mask = self.doc.editing_mask();
        if let Some(layer) = self.doc.layers.get_mut(&f.id) {
            for (key, tile) in replaced {
                layer.set_plane_tile(on_mask, key, Some(tile));
            }
            layer.content_id = Uuid::new_v4();
        }

        if let Some(old) = &self.mask {
            if let Some(inv) = f.transform.inverted() {
                let r = old
                    .bounds
                    .applying(&f.transform)
                    .integral()
                    .intersection(self.doc.bounds());
                let rw = r.width.max(0.0) as usize;
                let rh = r.height.max(0.0) as usize;
                let mut bytes = vec![0u8; rw * rh];
                if !r.is_empty() {
                    let min_x = r.min_x() as i32;
                    let max_x = r.max_x() as i32;
                    let min_y = r.min_y() as i32;
                    let max_y = r.max_y() as i32;
                    for y in min_y..max_y {
                        for x in min_x..max_x {
                            let p = PointF::new(x as f32 + 0.5, y as f32 + 0.5).applying(&inv);
                            if self.doc.bounds().contains_point(p) {
                                bytes[((y - min_y) as usize) * rw + ((x - min_x) as usize)] =
                                    old.coverage(p.x as i32, p.y as i32);
                            }
                        }
                    }
                }
                let new_mask = PixelMask::new(
                    &bytes,
                    self.doc.width,
                    self.doc.height,
                    self.gpu.as_ref(),
                    Some(if r.is_empty() { RectF::NULL } else { r }),
                    0,
                )?;
                self.mask = Some(new_mask);
                self.bump_mask_id();
            }
        }

        let cost = touched.len() * TILE_BYTES
            + before.mask.as_ref().map(|m| m.resident_bytes()).unwrap_or(0);
        self.floating = None;
        self.record(before, "自由变换", cost, true)?;
        self.invalidate();
        Ok(())
    }

    pub fn relative_transform(
        &mut self,
        scale_x: f32,
        scale_y: f32,
        angle: f32,
    ) -> InkResult<()> {
        if !self.start_transform()? {
            return Ok(());
        }
        let Some(f) = &self.floating else {
            return Ok(());
        };
        let c = f.bounds.center().applying(&f.transform);
        let t = Affine2D::translation(-c.x, -c.y)
            .concatenating(&Affine2D::scale(scale_x, scale_y))
            .concatenating(&Affine2D::rotation(angle))
            .concatenating(&Affine2D::translation(c.x, c.y));
        let next = f.transform.concatenating(&t);
        self.set_transform(next)
    }

    // -------------------------------------------------------------------------
    // Pixel Clear / Fill / Bucket / Gradient
    // -------------------------------------------------------------------------

    pub fn clear_pixels(&mut self) -> InkResult<()> {
        self.edit_pixels(None)
    }

    pub fn fill_pixels(&mut self, color: InkColor) -> InkResult<()> {
        self.edit_pixels(Some(color))
    }

    pub fn edit_pixels(&mut self, fill: Option<InkColor>) -> InkResult<()> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let label = if fill.is_none() {
            "清除像素"
        } else {
            "填充"
        };
        let cov = self.mask.clone();
        self.edit_pixels_with_coverage(fill, cov.as_ref(), label)
    }

    pub fn bucket_fill(
        &mut self,
        doc_x: f32,
        doc_y: f32,
        color: InkColor,
        options: WandOptions,
    ) -> InkResult<()> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let ix = doc_x.floor() as i32;
        let iy = doc_y.floor() as i32;
        if ix < 0 || iy < 0 || ix >= self.doc.width || iy >= self.doc.height {
            return Ok(());
        }
        let source = self.wand_source_pixels(options.sample_all_layers)?;
        let mut bytes = wand_select(&source, self.doc.width, self.doc.height, ix, iy, options);
        if let Some(sel) = &self.mask {
            let sel_bytes = sel.bytes();
            for (b, s) in bytes.iter_mut().zip(sel_bytes.iter()) {
                *b = ((*b as u32 * *s as u32 + 127) / 255) as u8;
            }
        }
        let coverage = PixelMask::new(
            &bytes,
            self.doc.width,
            self.doc.height,
            self.gpu.as_ref(),
            None,
            0,
        )?;
        self.edit_pixels_with_coverage(Some(color), Some(&coverage), "油漆桶填充")
    }

    /// Transparent-foreground bucket erase (Method A):
    /// - Early Alpha Lock guard BEFORE any GPU readback (queues `"图层已锁定透明像素"`).
    /// - When editing a layer mask, fills the bucket coverage with `#000000` (undo: `"油漆桶擦除蒙版"`).
    /// - On normal paint layers, clears pixels via `editSelection(mode=0)` skipping empty tiles
    ///   (undo: `"油漆桶擦除"`).
    pub fn bucket_clear(
        &mut self,
        doc_x: f32,
        doc_y: f32,
        options: WandOptions,
    ) -> InkResult<bool> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let id = self.doc.active;
        let Some(layer) = self.doc.layers.get(&id) else {
            return Ok(false);
        };
        if !self.doc.is_visible(id) {
            return Ok(false);
        }
        if !self.doc.editing_mask() {
            if layer.info.kind != LayerKind::Paint {
                return Ok(false);
            }
            if layer.info.alpha_lock {
                self.push_message("图层已锁定透明像素");
                return Ok(false);
            }
        }
        let ix = doc_x.floor() as i32;
        let iy = doc_y.floor() as i32;
        if ix < 0 || iy < 0 || ix >= self.doc.width || iy >= self.doc.height {
            return Ok(false);
        }
        let source = self.wand_source_pixels(options.sample_all_layers)?;
        let mut bytes = wand_select(&source, self.doc.width, self.doc.height, ix, iy, options);
        if let Some(sel) = &self.mask {
            let sel_bytes = sel.bytes();
            for (b, s) in bytes.iter_mut().zip(sel_bytes.iter()) {
                *b = ((*b as u32 * *s as u32 + 127) / 255) as u8;
            }
        }
        let coverage = PixelMask::new(
            &bytes,
            self.doc.width,
            self.doc.height,
            self.gpu.as_ref(),
            None,
            0,
        )?;
        let rev_before = self.doc.revision;
        self.edit_pixels_with_coverage(None, Some(&coverage), "油漆桶擦除")?;
        Ok(self.doc.revision != rev_before)
    }

    fn edit_pixels_with_coverage(
        &mut self,
        color: Option<InkColor>,
        coverage: Option<&PixelMask<G::Texture>>,
        label: &str,
    ) -> InkResult<()> {
        let id = self.doc.active;
        let Some(layer) = self.doc.layers.get(&id).cloned() else {
            return Ok(());
        };
        if !self.doc.is_visible(id) {
            return Ok(());
        }
        if self.doc.editing_mask() {
            return self.fill_layer_mask(color.unwrap_or(InkColor::BLACK), coverage, label);
        }
        if layer.info.kind != LayerKind::Paint {
            return Ok(());
        }
        if layer.info.alpha_lock && color.is_none() {
            self.push_message("图层已锁定透明像素");
            return Ok(());
        }
        let before = self.snapshot();
        if let Some(c) = color {
            if !layer.info.alpha_lock && coverage.map(|m| m.covers_entire_canvas()).unwrap_or(true) {
                return self.fill_solid_layer(&layer, c, before, label);
            }
        }
        if coverage.is_none() && color.is_none() {
            let old_count = layer.tiles.len();
            let l = self.doc.layers.get_mut(&id).unwrap();
            l.tiles.clear();
            l.content_id = Uuid::new_v4();
            self.record(before, label, old_count * TILE_BYTES, true)?;
            self.invalidate();
            return Ok(());
        }
        let box_rect = coverage.map(|m| m.bounds).unwrap_or_else(|| self.doc.bounds());
        if box_rect.is_empty() {
            return Ok(());
        }

        let mut batch = self.gpu.begin_batch()?;
        let empty = self.gpu.empty_tile();
        let (cov_tex, cov_map) = match coverage {
            Some(m) => (m.texture.clone(), m.texture_mapping()),
            None => (self.gpu.full_mask_tex(), [0, 0, 255, 0]),
        };
        let ink = color.map(|c| c.to_vec4()).unwrap_or([0.0; 4]);
        let mode: u32 = match color {
            None => 0,
            Some(_) if layer.info.alpha_lock => 2,
            Some(_) => 1,
        };
        let mut count = 0usize;
        for key in tile_keys_in_rect(box_rect, self.doc.bounds()) {
            let old = layer.tiles.get(&key);
            if old.is_none() && (color.is_none() || layer.info.alpha_lock) {
                continue;
            }
            let out = self.gpu.alloc_tile()?;
            let src = old.unwrap_or(&empty);
            self.gpu.copy_full_tile(&mut batch, src, &out);
            let rect = key
                .rect()
                .intersection(box_rect)
                .offset(-key.rect().min_x(), -key.rect().min_y());
            let reg = RegionGpu::new(rect, key, PointF::ZERO);
            self.gpu.dispatch_edit_selection(
                &mut batch,
                &out,
                src,
                &cov_tex,
                cov_map,
                &reg,
                ink,
                mode,
            );
            count += 1;
            self.doc.layers.get_mut(&id).unwrap().tiles.insert(key, out);
            self.dirty.insert(key);
        }
        self.gpu.submit_batch(batch)?;
        if count == 0 {
            return Ok(());
        }
        self.doc.layers.get_mut(&id).unwrap().content_id = Uuid::new_v4();
        self.record(before, label, count * TILE_BYTES, true)?;
        self.mark_canvas_dirty();
        Ok(())
    }

    fn fill_solid_layer(
        &mut self,
        layer: &Layer<G::Texture>,
        color: InkColor,
        before: crate::undo::Snapshot<G::Texture>,
        label: &str,
    ) -> InkResult<()> {
        let id = layer.info.id;
        let mut fills: HashMap<(i32, i32, Option<u64>), G::Texture> = HashMap::new();
        let mut batch = self.gpu.begin_batch()?;
        let empty = self.gpu.empty_tile();
        let full_mask = self.gpu.full_mask_tex();
        for key in tile_keys_in_rect(self.doc.bounds(), self.doc.bounds()) {
            let area = key.rect().intersection(self.doc.bounds());
            let aw = area.width as i32;
            let ah = area.height as i32;
            let full = aw == TILE_SIDE && ah == TILE_SIDE;
            let source = layer.tiles.get(&key);
            let footprint = (
                aw,
                ah,
                if full {
                    None
                } else {
                    source.map(|t| self.gpu.texture_id(t))
                },
            );
            let tile = if let Some(existing) = fills.get(&footprint) {
                existing.clone()
            } else {
                let tile = self.gpu.alloc_tile()?;
                if full {
                    self.gpu.fill_tex(&mut batch, &tile, color.to_vec4());
                } else {
                    let src = source.unwrap_or(&empty);
                    self.gpu.copy_full_tile(&mut batch, src, &tile);
                    let reg = RegionGpu::new(
                        RectF::new(0.0, 0.0, area.width, area.height),
                        key,
                        PointF::ZERO,
                    );
                    self.gpu.dispatch_edit_selection(
                        &mut batch,
                        &tile,
                        src,
                        &full_mask,
                        [0, 0, 255, 0],
                        &reg,
                        color.to_vec4(),
                        1,
                    );
                }
                fills.insert(footprint, tile.clone());
                tile
            };
            self.doc
                .layers
                .get_mut(&id)
                .unwrap()
                .tiles
                .insert(key, tile);
            self.dirty.insert(key);
        }
        self.gpu.submit_batch(batch)?;
        self.doc.layers.get_mut(&id).unwrap().content_id = Uuid::new_v4();
        let unique_orig: HashSet<u64> = layer
            .tiles
            .values()
            .map(|t| self.gpu.texture_id(t))
            .collect();
        let cost = unique_orig.len().max(fills.len()) * TILE_BYTES;
        self.record(before, label, cost, true)?;
        self.mark_canvas_dirty();
        Ok(())
    }

    pub fn apply_gradient(
        &mut self,
        gradient: &ColorGradient,
        operation: GradientOperation,
        opacity: f32,
    ) -> InkResult<bool> {
        if opacity <= 0.0
            || gradient.stops.len() < 2
            || !gradient.stops.iter().any(|s| s.opacity > 0.0)
        {
            return Ok(false);
        }
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let id = self.doc.active;
        let Some(layer) = self.doc.layers.get(&id).cloned() else {
            return Ok(false);
        };
        let on_mask = self.doc.editing_mask();
        if (layer.info.kind != LayerKind::Paint && !on_mask) || !self.doc.is_visible(id) {
            return Ok(false);
        }
        let box_rect = self
            .mask
            .as_ref()
            .map(|m| m.bounds)
            .unwrap_or_else(|| self.doc.bounds());
        if box_rect.is_empty() {
            return Ok(false);
        }

        let (geometry, mode, label) = match operation {
            GradientOperation::Fill { from, to, shape } => {
                let dx = to.x - from.x;
                let dy = to.y - from.y;
                if dx.hypot(dy) < 0.5 {
                    return Ok(false);
                }
                ([from.x, from.y, dx, dy], shape as i32 as f32, "渐变填充")
            }
            GradientOperation::Map => ([0.0; 4], 2.0, "渐变映射"),
        };
        let preserves_alpha = mode == 2.0 || layer.info.alpha_lock;
        let affected_tiles: Vec<TileKey> = if preserves_alpha && !on_mask {
            layer
                .tiles
                .keys()
                .copied()
                .filter(|k| k.rect().intersects(box_rect))
                .collect()
        } else {
            tile_keys_in_rect(box_rect, self.doc.bounds())
        };
        if affected_tiles.is_empty() {
            return Ok(false);
        }

        let samples = gradient.build_table(on_mask);
        let table = self.gpu.alloc_texture(
            ColorGradient::TABLE_SIZE as u32,
            1,
            GpuFormat::Rgba32Float,
            false,
        )?;
        self.gpu
            .upload_rgba32f(&table, ColorGradient::TABLE_SIZE as u32, 1, &samples)?;

        let before = self.snapshot();
        let mut batch = self.gpu.begin_batch()?;
        let empty = self.gpu.empty_tile();
        let (sel_tex, sel_map) = self.selection_binding();
        let settings = [
            mode,
            clamp_f32(opacity, 0.0, 1.0),
            if preserves_alpha { 1.0 } else { 0.0 },
            self.doc.color_space.shader_code(),
        ];
        for &key in &affected_tiles {
            let original = layer.plane_tile(on_mask, key).unwrap_or(&empty);
            let result = self.gpu.alloc_tile()?;
            let tile_rect = key.rect().intersection(self.doc.bounds());
            let rect = tile_rect.offset(-key.rect().min_x(), -key.rect().min_y());
            if rect.width as i32 != TILE_SIDE || rect.height as i32 != TILE_SIDE {
                self.gpu.copy_full_tile(&mut batch, original, &result);
            }
            let region = RegionGpu::new(rect, key, PointF::ZERO);
            self.gpu.dispatch_apply_gradient(
                &mut batch, &result, original, &sel_tex, &table, sel_map, &region, geometry,
                settings,
            );
            self.doc
                .layers
                .get_mut(&id)
                .unwrap()
                .set_plane_tile(on_mask, key, Some(result));
            self.dirty.insert(key);
        }
        self.gpu.submit_batch(batch)?;
        self.doc.layers.get_mut(&id).unwrap().content_id = Uuid::new_v4();
        self.record(before, label, affected_tiles.len() * TILE_BYTES, true)?;
        self.mark_canvas_dirty();
        Ok(true)
    }

    // -------------------------------------------------------------------------
    // Selection commands (Lasso, Wand, Select All, Clear, Invert, From Alpha)
    // -------------------------------------------------------------------------

    pub fn set_selection(
        &mut self,
        new: Option<&[u8]>,
        op: MaskOp,
        region: Option<RectF>,
    ) -> InkResult<()> {
        let selection = match new {
            None => None,
            Some(bytes) => {
                if op == MaskOp::Replace || self.mask.is_none() {
                    Some(PixelMask::new(
                        bytes,
                        self.doc.width,
                        self.doc.height,
                        self.gpu.as_ref(),
                        region,
                        0,
                    )?)
                } else {
                    let combined = PixelMask::combine(self.mask.as_ref(), bytes, op, region);
                    Some(PixelMask::new(
                        &combined,
                        self.doc.width,
                        self.doc.height,
                        self.gpu.as_ref(),
                        None,
                        0,
                    )?)
                }
            }
        };
        self.apply_selection(selection)
    }

    pub fn apply_selection(&mut self, selection: Option<PixelMask<G::Texture>>) -> InkResult<()> {
        self.end_liquify()?;
        let before = self.snapshot();
        let cost = before.mask.as_ref().map(|m| m.resident_bytes()).unwrap_or(0);
        self.mask = selection;
        self.bump_mask_id();
        self.record(before, "选区", cost, false)?;
        self.mark_canvas_dirty();
        Ok(())
    }

    pub fn select_lasso(&mut self, points: &[PointF], op: MaskOp) -> InkResult<()> {
        let bytes = lasso_rasterize(points, self.doc.width, self.doc.height);
        self.set_selection(Some(&bytes), op, None)
    }

    pub fn begin_wand_drag(&mut self, seed: PointF, options: WandOptions, op: MaskOp) -> InkResult<WandDrag<G>> {
        let (x, y) = (seed.x.floor() as i32, seed.y.floor() as i32);
        if x < 0 || y < 0 || x >= self.doc.width || y >= self.doc.height {
            return Err(InkError::InvalidArg("魔棒取样点超出画布".into()));
        }
        self.cancel_wand_preview();
        Ok(WandDrag {
            gpu: self.gpu.clone(),
            document: Some(self.doc.clone()),
            blend_preview: self.blend_preview,
            source: Vec::new(),
            base: self.mask.clone(),
            result: None,
            generation: self.wand_generation,
            active_layer: self.doc.active,
            editing_mask: self.doc.editing_mask(),
            width: self.doc.width,
            height: self.doc.height,
            seed: (x, y),
            options,
            op,
        })
    }

    pub fn show_wand_result(&mut self, drag: &WandDrag<G>, commit: bool) -> InkResult<()> {
        if drag.generation != self.wand_generation || !Arc::ptr_eq(&self.gpu, &drag.gpu)
            || drag.active_layer != self.doc.active || drag.editing_mask != self.doc.editing_mask()
        {
            return Err(InkError::InvalidState("魔棒取样已失效".into()));
        }
        let selection = drag.result.clone().ok_or_else(|| InkError::InvalidState("魔棒选区尚未就绪".into()))?;
        if commit {
            return self.apply_selection(Some(selection));
        }
        self.wand_preview = Some(selection);
        self.mark_canvas_dirty();
        Ok(())
    }

    pub fn cancel_wand_preview(&mut self) {
        self.wand_generation = self.wand_generation.wrapping_add(1);
        if self.wand_preview.take().is_some() {
            self.mark_canvas_dirty();
        }
    }

    pub fn select_wand(
        &mut self,
        doc_x: f32,
        doc_y: f32,
        options: WandOptions,
        op: MaskOp,
    ) -> InkResult<()> {
        let ix = doc_x.floor() as i32;
        let iy = doc_y.floor() as i32;
        if ix < 0 || iy < 0 || ix >= self.doc.width || iy >= self.doc.height {
            return Ok(());
        }
        let source = self.wand_source_pixels(options.sample_all_layers)?;
        let bytes = wand_select(&source, self.doc.width, self.doc.height, ix, iy, options);
        self.set_selection(Some(&bytes), op, None)
    }

    pub fn select_all(&mut self) -> InkResult<()> {
        let sel = PixelMask::select_all(self.doc.width, self.doc.height, self.gpu.as_ref());
        self.apply_selection(Some(sel))
    }

    pub fn clear_selection(&mut self) -> InkResult<()> {
        if self.mask.is_none() {
            return Ok(());
        }
        self.apply_selection(None)
    }

    pub fn invert_selection(&mut self) -> InkResult<()> {
        let next = match &self.mask {
            Some(current) => Some(current.inverted(self.gpu.as_ref())?),
            None => Some(PixelMask::select_all(
                self.doc.width,
                self.doc.height,
                self.gpu.as_ref(),
            )),
        };
        self.apply_selection(next)
    }

    pub fn refine_selection(&mut self, expand: i32, feather: f32) -> InkResult<()> {
        let Some(current) = self.mask.clone() else {
            return Ok(());
        };
        if (expand == 0 && feather <= 0.01) || current.bounds.is_empty() {
            return Ok(());
        }
        let halo = (expand.abs() + 1 + (feather.max(0.0) * 2.0).ceil() as i32 + 2) as f32;
        let region = current
            .bounds
            .inset(-halo, -halo)
            .intersection(self.doc.bounds());
        let w = region.width as i32;
        let h = region.height as i32;
        let mut bytes = current.bytes_in(region);
        if expand != 0 {
            bytes = expand_mask(&bytes, w, h, expand);
        }
        if feather > 0.01 {
            bytes = feather_mask(&bytes, w, h, feather);
        }
        self.set_selection(Some(&bytes), MaskOp::Replace, Some(region))
    }

    pub fn select_layer_alpha(&mut self, id: Uuid, op: MaskOp) -> InkResult<()> {
        let Some(layer) = self.doc.layers.get(&id).cloned() else {
            return Ok(());
        };
        let w = self.doc.width as usize;
        let h = self.doc.height as usize;
        let fill_byte = if layer.info.kind == LayerKind::Paper {
            255u8
        } else {
            0u8
        };
        let mut bytes = vec![fill_byte; w * h];

        let mut list: HashMap<TileKey, G::Texture> = HashMap::new();
        let mut default_group: Option<G::Texture> = None;
        let mut batch = self.gpu.begin_batch()?;
        if layer.info.kind == LayerKind::Group {
            let default_tile = self.gpu.alloc_tile()?;
            self.gpu.fill_tex(&mut batch, &default_tile, [0.0; 4]);
            self.scratch_index = 0;
            self.compose(
                &layer.info.children,
                TileKey::new(-1, -1),
                &mut batch,
                &default_tile,
                None,
            )?;
            default_group = Some(default_tile);
            for key in self.doc.painted_keys() {
                let dst = self.gpu.alloc_tile()?;
                self.gpu.fill_tex(&mut batch, &dst, [0.0; 4]);
                self.scratch_index = 0;
                self.compose(&layer.info.children, key, &mut batch, &dst, None)?;
                list.insert(key, dst);
            }
        } else {
            list = layer.tiles;
        }
        self.gpu.submit_and_wait(batch)?;

        if let Some(dg) = default_group {
            let px = self.gpu.readback_pixel_rgba8(&dg, 0, 0)?;
            bytes.fill(px[3]);
        }
        let side = TILE_SIDE as usize;
        for (key, tile) in list {
            let data = self.gpu.readback_tile_rgba8(&tile)?;
            let rect = key.rect().intersection(self.doc.bounds());
            if rect.is_empty() {
                continue;
            }
            let rw = rect.width as usize;
            let rh = rect.height as usize;
            let x0 = rect.min_x() as usize;
            let y0 = rect.min_y() as usize;
            for y in 0..rh {
                for x in 0..rw {
                    bytes[(y + y0) * w + (x + x0)] = data[(y * side + x) * 4 + 3];
                }
            }
        }
        self.set_selection(Some(&bytes), op, None)
    }

    pub fn wand_source_pixels(&mut self, sample_all_layers: bool) -> InkResult<Vec<u8>> {
        if sample_all_layers {
            return self.read_merged_pixels();
        }
        let active = self.doc.active;
        if self.doc.editing_mask() {
            if let Some(plane) = self
                .doc
                .layers
                .get(&active)
                .and_then(|l| l.layer_mask.as_ref())
            {
                let bg = [plane.background, plane.background, plane.background, 255];
                return self.read_tile_pixels(&plane.tiles, bg);
            }
        }
        let Some(layer) = self.doc.layers.get(&active).cloned() else {
            return Ok(vec![0u8; (self.doc.width * self.doc.height * 4) as usize]);
        };
        match layer.info.kind {
            LayerKind::Paper => Ok(vec![255u8; (self.doc.width * self.doc.height * 4) as usize]),
            LayerKind::Paint => self.read_tile_pixels(&layer.tiles, [0, 0, 0, 0]),
            LayerKind::Group => {
                // Composite just this group's children into RGBA8.
                let mut reader = Engine::new(self.gpu.clone(), 1, 1)?;
                reader.doc = self.doc.clone();
                reader.doc.roots = layer.info.children;
                reader.blend_preview = self.blend_preview;
                reader.dirty = reader.doc.visible_painted_keys();
                reader.read_merged_pixels()
            }
        }
    }

    pub fn read_tile_pixels(
        &self,
        tiles: &HashMap<TileKey, G::Texture>,
        background: [u8; 4],
    ) -> InkResult<Vec<u8>> {
        self.gpu.sync()?;
        let w = self.doc.width as usize;
        let h = self.doc.height as usize;
        let mut bytes = vec![0u8; w * h * 4];
        if background != [0, 0, 0, 0] {
            for px in bytes.chunks_exact_mut(4) {
                px.copy_from_slice(&background);
            }
        }
        for (&key, tile) in tiles {
            let r = key.rect().intersection(self.doc.bounds());
            if r.is_empty() {
                continue;
            }
            let rw = r.width as u32;
            let rh = r.height as u32;
            let dst_off = ((r.min_y() as usize) * w + (r.min_x() as usize)) * 4;
            self.gpu
                .readback_rgba8(tile, 0, 0, rw, rh, &mut bytes[dst_off..], w * 4)?;
        }
        Ok(bytes)
    }

    // -------------------------------------------------------------------------
    // Clipboard Copy & Paste RGBA (port of Pasteboard.swift)
    // -------------------------------------------------------------------------

    pub fn copy_pixels_rgba(&mut self) -> InkResult<Option<(Vec<u8>, u32, u32, i32, i32)>> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let id = self.doc.active;
        let box_rect = if self.doc.editing_mask() {
            self.mask
                .as_ref()
                .map(|m| m.bounds)
                .unwrap_or_else(|| self.doc.bounds())
        } else {
            self.layer_bounds(id, self.mask.as_ref())?
        };
        if box_rect.is_empty() {
            self.push_message("当前图层或选区没有可以复制的像素");
            return Ok(None);
        }
        let tex = self.lifted_texture(id, box_rect)?;
        self.gpu.sync()?;
        let (w, h) = self.gpu.texture_dims(&tex);
        let mut bytes = vec![0u8; (w as usize) * (h as usize) * 4];
        self.gpu
            .readback_rgba8(&tex, 0, 0, w, h, &mut bytes, (w as usize) * 4)?;
        Ok(Some((
            bytes,
            w,
            h,
            box_rect.min_x() as i32,
            box_rect.min_y() as i32,
        )))
    }

    #[allow(clippy::too_many_arguments)]
    pub fn paste_pixels_rgba(
        &mut self,
        rgba_pixels: &[u8],
        w: u32,
        h: u32,
        origin: Option<(i32, i32, u32, u32)>,
    ) -> InkResult<()> {
        self.insert_image_pixels(rgba_pixels, w, h, origin, None)
    }

    pub fn place_image_file(&mut self, path: &std::path::Path) -> InkResult<()> {
        let pixels = inkstone_io::image_io::read_layer_image(
            path, self.doc.width as u32, self.doc.height as u32,
            crate::io_bridge::to_io_color_space(self.doc.color_space),
        )?;
        let name = path.file_stem().and_then(|s| s.to_str()).unwrap_or("图片");
        self.insert_image_pixels(&pixels, pixels.width(), pixels.height(), None, Some(name))
    }

    fn insert_image_pixels(
        &mut self,
        rgba_pixels: &[u8],
        w: u32,
        h: u32,
        origin: Option<(i32, i32, u32, u32)>,
        image_layer_name: Option<&str>,
    ) -> InkResult<()> {
        if w == 0 || h == 0 || rgba_pixels.len() != (w as usize) * (h as usize) * 4 {
            return Err(InkError::InvalidArg("粘贴图像像素尺寸无效".into()));
        }
        let dw = self.doc.width;
        let dh = self.doc.height;
        let (x, y) = match origin {
            Some((ox, oy, sw, sh)) if sw as i32 == dw && sh as i32 == dh => (
                clamp_i32(ox, 0, dw - 1),
                clamp_i32(oy, 0, dh - 1),
            ),
            _ => ((dw - w as i32) / 2, (dh - h as i32) / 2),
        };
        let rect = RectF::new(x as f32, y as f32, w as f32, h as f32);
        let mut batch = self.gpu.begin_batch()?;
        let mut layer = Layer::new(LayerInfo::new(image_layer_name.unwrap_or("粘贴图层"), LayerKind::Paint));
        let keys = tile_keys_in_rect(rect, self.doc.bounds());
        for key in keys {
            let out = self.gpu.alloc_tile()?;
            self.gpu.fill_tex(&mut batch, &out, [0.0; 4]);
            layer.tiles.insert(key, out);
        }
        self.gpu.submit_and_wait(batch)?;

        for (&key, tile) in &layer.tiles {
            let r = key.rect().intersection(rect).intersection(self.doc.bounds());
            if r.is_empty() {
                continue;
            }
            let src_x = (r.min_x() as i32 - x) as usize;
            let src_y = (r.min_y() as i32 - y) as usize;
            let dst_x = (r.min_x() - key.rect().min_x()) as u32;
            let dst_y = (r.min_y() - key.rect().min_y()) as u32;
            let off = (src_y * (w as usize) + src_x) * 4;
            self.gpu.upload_rgba8(
                tile,
                dst_x,
                dst_y,
                r.width as u32,
                r.height as u32,
                &rgba_pixels[off..],
                (w as usize) * 4,
            )?;
        }

        if image_layer_name.is_none() && self.doc.editing_mask() {
            return self.paste_into_layer_mask(&layer.tiles);
        }
        let layer_id = layer.info.id;
        let label = if image_layer_name.is_some() { "添加图片" } else { "粘贴" };
        self.change(label, layer.tiles.len() * TILE_BYTES, |doc| {
            let parent = if doc.layers[&doc.active].info.kind == LayerKind::Group {
                Some(doc.active)
            } else {
                doc.parent(doc.active)
            };
            let mut siblings = doc.children(parent);
            let pos = siblings
                .iter()
                .position(|&id| id == doc.active)
                .map(|i| i + 1)
                .unwrap_or(siblings.len());
            siblings.insert(pos, layer_id);
            doc.set_children(siblings, parent);
            doc.layers.insert(layer_id, layer);
            doc.active = layer_id;
        })?;
        self.solo_mask = false;
        self.mask = None;
        self.bump_mask_id();
        self.mark_canvas_dirty();
        Ok(())
    }
}
