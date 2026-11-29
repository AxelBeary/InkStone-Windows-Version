//! A single inverse displacement field and immutable pixel source per contact.

use std::collections::HashMap;

use inkstone_gpu::{LiquifyParams, RegionGpu as GpuRegion};

use crate::error::{InkError, InkResult};
use crate::gpu_backend::{GpuBackend, GpuFormat};
use crate::types::{
    tile_keys_in_rect, BrushSettings, PointF, RectF, RegionGpu, Sample, TileKey, Tool, TILE_SIDE,
};

use super::{Engine, StrokeState};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum LiquifyMode {
    Push = 0,
    Expand = 1,
    Pinch = 2,
    Clockwise = 3,
    Counterclockwise = 4,
}

impl LiquifyMode {
    pub fn from_u32(value: u32) -> Option<Self> {
        Some(match value {
            0 => Self::Push,
            1 => Self::Expand,
            2 => Self::Pinch,
            3 => Self::Clockwise,
            4 => Self::Counterclockwise,
            _ => return None,
        })
    }
}

struct Source<T> {
    atlas: T,
    pages: T,
    columns: u32,
    rows: u32,
    bounds: RectF,
    mapping: Vec<[f32; 4]>,
    slots: HashMap<u64, u32>,
}

pub(super) struct LiquifyStroke<T> {
    mode: LiquifyMode,
    radius: f64,
    previous: Sample,
    anchor: Sample,
    travel: f64,
    preview: RectF,
    source: Option<Source<T>>,
    field: HashMap<TileKey, T>,
    scratch: Option<T>,
    field_sink: Option<T>,
    color_sink: Option<T>,
}

impl<G: GpuBackend> Engine<G> {
    pub fn is_liquifying(&self) -> bool {
        self.stroke
            .as_ref()
            .is_some_and(|stroke| stroke.liquify.is_some())
    }

    pub fn begin_liquify(
        &mut self,
        sample: Sample,
        mode: LiquifyMode,
        diameter: f32,
    ) -> InkResult<bool> {
        if !valid_sample(sample) || !diameter.is_finite() {
            return Err(InkError::InvalidArg("液化采样或直径无效".into()));
        }
        if self.stroke.is_some() || !self.doc.bounds().contains_point(sample.point) {
            return Ok(false);
        }
        if self.opacity_drag_before.is_some() {
            self.push_message("请先结束不透明度调整");
            return Ok(false);
        }
        if !self.begin_stroke(BrushSettings::default(), Tool::Liquify, None)? {
            return Ok(false);
        }
        self.sampler = None;
        let mut stroke = self.stroke.take().unwrap();
        let layer = &stroke.before.doc.layers[&stroke.id];
        let tiles = if stroke.on_mask {
            &layer.layer_mask.as_ref().unwrap().tiles
        } else {
            &layer.tiles
        };
        if tiles.is_empty() {
            self.push_message(if stroke.on_mask {
                "当前蒙版为均匀填色"
            } else {
                "当前图层没有可液化的像素"
            });
            return Ok(false);
        }
        self.cancel_wand_preview();
        stroke.liquify = Some(LiquifyStroke {
            mode,
            radius: f64::from(diameter.clamp(8.0, 1024.0)) * 0.5,
            previous: sample,
            anchor: sample,
            travel: 0.0,
            preview: RectF::NULL,
            source: None,
            field: HashMap::new(),
            scratch: None,
            field_sink: None,
            color_sink: None,
        });
        self.stroke = Some(stroke);
        if mode != LiquifyMode::Push {
            let dab = [
                sample.point.x,
                sample.point.y,
                0.16 * sample.pressure.clamp(0.0, 1.0),
                0.0,
            ];
            self.with_liquify(|engine, stroke, state| {
                engine.render_liquify(stroke, state, dab, true)
            })?;
        }
        Ok(true)
    }

    pub fn move_liquify(&mut self, samples: &[Sample]) -> InkResult<()> {
        self.with_liquify(|engine, stroke, state| {
            for &sample in samples {
                if valid_sample(sample) && sample.time >= state.previous.time {
                    engine.advance_liquify(stroke, state, sample)?;
                }
            }
            Ok(())
        })
    }

    pub fn end_liquify(&mut self) -> InkResult<()> {
        if self.is_liquifying() {
            self.end_stroke()?;
        }
        Ok(())
    }

    pub fn cancel_liquify(&mut self) {
        if self.is_liquifying() {
            self.cancel_stroke();
        }
    }

    fn with_liquify(
        &mut self,
        run: impl FnOnce(
            &mut Self,
            &mut StrokeState<G::Texture>,
            &mut LiquifyStroke<G::Texture>,
        ) -> InkResult<()>,
    ) -> InkResult<()> {
        if !self.is_liquifying() {
            return Ok(());
        }
        let mut stroke = self.stroke.take().unwrap();
        let mut state = stroke.liquify.take().unwrap();
        let result = run(self, &mut stroke, &mut state);
        stroke.liquify = Some(state);
        self.stroke = Some(stroke);
        if result.is_err() {
            self.cancel_stroke();
        }
        result
    }

    fn advance_liquify(
        &mut self,
        stroke: &mut StrokeState<G::Texture>,
        state: &mut LiquifyStroke<G::Texture>,
        next: Sample,
    ) -> InkResult<()> {
        let last = state.previous;
        state.previous = next;
        let dx = f64::from(next.point.x) - f64::from(last.point.x);
        let dy = f64::from(next.point.y) - f64::from(last.point.y);
        let dt = (next.time - last.time).clamp(0.0, 0.1);
        let radial = state.mode != LiquifyMode::Push;
        let r = state.radius;
        let length = dx.hypot(dy) + if radial { dt * (0.95 / 0.72) * r } else { 0.0 };
        if length == 0.0 {
            return Ok(());
        }
        let spacing = (0.18 * r).max(1.0);
        let interpolate = |at: f64| {
            let f = (at / length).min(1.0);
            let point = PointF::new(
                (f64::from(last.point.x) + dx * f) as f32,
                (f64::from(last.point.y) + dy * f) as f32,
            );
            Sample {
                point,
                pressure: last.pressure * (1.0 - f as f32) + next.pressure * f as f32,
                ..next
            }
        };
        let dab = |sample: Sample, anchor: Sample, travel: f64| {
            let gain = 0.18 + 0.82 * sample.pressure.clamp(0.0, 1.0);
            let step = if radial {
                [(0.72 * travel / r) as f32 * gain, 0.0]
            } else {
                [
                    (sample.point.x - anchor.point.x) * gain,
                    (sample.point.y - anchor.point.y) * gain,
                ]
            };
            [sample.point.x, sample.point.y, step[0], step[1]]
        };

        let visible = self
            .doc
            .bounds()
            .inset(-(r as f32) - 2.0, -(r as f32) - 2.0);
        let (enter, leave) = visible_interval(visible, last.point, [dx, dy])
            .map(|(a, b)| (a * length, b * length))
            .unwrap_or((length, 0.0));
        let mut checkpoint = spacing - state.travel;
        while checkpoint <= length {
            // Invisible checkpoints affect the interpolation anchor, but never the field.
            if state.preview.is_empty() && (checkpoint < enter || checkpoint > leave) {
                let until = if checkpoint < enter && enter <= leave {
                    enter
                } else {
                    length
                };
                let skipped = ((until - checkpoint) / spacing).floor();
                let last_skipped = checkpoint + skipped * spacing;
                if last_skipped < enter || last_skipped > leave {
                    state.anchor = interpolate(last_skipped);
                    checkpoint = last_skipped + spacing;
                    continue;
                }
                if skipped >= 1.0 {
                    state.anchor = interpolate(last_skipped - spacing);
                    checkpoint = last_skipped;
                }
            }
            let point = interpolate(checkpoint);
            self.render_liquify(stroke, state, dab(point, state.anchor, spacing), true)?;
            state.anchor = point;
            checkpoint += spacing;
        }
        state.travel = (length - (checkpoint - spacing)).clamp(0.0, spacing);
        if state.travel > 0.0 {
            self.render_liquify(stroke, state, dab(next, state.anchor, state.travel), false)?;
        }
        Ok(())
    }

    fn render_liquify(
        &mut self,
        stroke: &mut StrokeState<G::Texture>,
        state: &mut LiquifyStroke<G::Texture>,
        dab: [f32; 4],
        checkpoint: bool,
    ) -> InkResult<()> {
        let radius = state.radius as f32;
        let disk = RectF::new(dab[0] - radius, dab[1] - radius, radius * 2.0, radius * 2.0);
        let canvas = stroke.before.doc.bounds();
        let disk = disk.intersection(canvas);
        let replacing = !state.preview.is_empty();
        let region = disk.union(state.preview).integral().intersection(canvas);
        let selected = stroke.before.mask.as_ref().map_or(canvas, |m| m.bounds);
        if region.is_empty() || selected.is_empty() {
            return Ok(());
        }
        let layer = &stroke.before.doc.layers[&stroke.id];
        let on_mask = stroke.on_mask;
        let tiles = if on_mask {
            &layer.layer_mask.as_ref().unwrap().tiles
        } else {
            &layer.tiles
        };
        let alpha_lock = !on_mask && layer.info.alpha_lock;
        let read = region.inset(-2.0, -2.0).intersection(canvas);
        let neighbors = tile_keys_in_rect(read, canvas);
        let has_field = neighbors.iter().any(|key| state.field.contains_key(key));
        if !replacing && !has_field && !neighbors.iter().any(|key| tiles.contains_key(key)) {
            return Ok(());
        }

        let gpu = self.gpu.clone();
        let mut batch = gpu.begin_batch()?;
        if state.source.is_none() {
            let base = layer
                .layer_mask
                .as_ref()
                .filter(|_| on_mask)
                .map_or_else(|| gpu.empty_tile(), |mask| mask.base.clone());
            state.source = Some(Source::new(gpu.as_ref(), &mut batch, &base, canvas)?);
        }
        let source = state.source.as_mut().unwrap();
        // The sampled source is a bilinear combination of previous inverse coordinates.
        // Their envelope must remain available as subsequent dabs lead away from it.
        let margin = (radius * 0.2).max(1.0) + 3.0;
        source.include(
            gpu.as_ref(),
            &mut batch,
            tiles,
            region.inset(-margin, -margin),
            canvas,
        )?;
        let previous = if has_field {
            let width = (read.width as u32).next_multiple_of(64);
            let height = (read.height as u32).next_multiple_of(64);
            let (old_width, old_height) = state
                .scratch
                .as_ref()
                .map_or((0, 0), |tex| gpu.texture_dims(tex));
            if old_width < width || old_height < height {
                state.scratch = Some(gpu.alloc_texture(
                    width.max(old_width),
                    height.max(old_height),
                    GpuFormat::Rg32Float,
                    false,
                )?);
            }
            let scratch = state.scratch.as_ref().unwrap();
            gpu.fill_tex(&mut batch, scratch, [0.0; 4]);
            for key in &neighbors {
                if let Some(tile) = state.field.get(key) {
                    let tile_rect = key.rect();
                    let part = tile_rect.intersection(read);
                    gpu.copy_texture(
                        &mut batch,
                        tile,
                        scratch,
                        ((part.x - tile_rect.x) as u32, (part.y - tile_rect.y) as u32),
                        ((part.x - read.x) as u32, (part.y - read.y) as u32),
                        (part.width as u32, part.height as u32),
                    );
                }
            }
            scratch.clone()
        } else {
            gpu.empty_tile()
        };
        if !checkpoint && state.field_sink.is_none() {
            state.field_sink = Some(gpu.alloc_texture(1, 1, GpuFormat::Rg32Float, false)?);
        }
        let (selection, mapping) = stroke.before.mask.as_ref().map_or_else(
            || (gpu.full_mask_tex(), [0, 0, 255, 0]),
            |mask| (mask.texture.clone(), mask.texture_mapping()),
        );

        for key in tile_keys_in_rect(region, canvas) {
            let tile_rect = key.rect();
            let part = tile_rect.intersection(region);
            let writes_color = selected.intersects(part);
            if !checkpoint && !writes_color {
                continue;
            }
            let dst = if writes_color {
                self.dirty.insert(key);
                self.prepare_stroke_tile(stroke, key, &mut batch)?
            } else {
                if state.color_sink.is_none() {
                    state.color_sink =
                        Some(gpu.alloc_texture(1, 1, GpuFormat::Rgba8Unorm, false)?);
                }
                state.color_sink.as_ref().unwrap().clone()
            };
            let field = if checkpoint {
                match state.field.entry(key) {
                    std::collections::hash_map::Entry::Occupied(entry) => entry.into_mut(),
                    std::collections::hash_map::Entry::Vacant(entry) => {
                        let size = TILE_SIDE as u32;
                        let tex = gpu.alloc_texture(size, size, GpuFormat::Rg32Float, false)?;
                        gpu.fill_tex(&mut batch, &tex, [0.0; 4]);
                        entry.insert(tex)
                    }
                }
            } else {
                state.field_sink.as_ref().unwrap()
            };
            let local = RectF::new(
                part.x - tile_rect.x,
                part.y - tile_rect.y,
                part.width,
                part.height,
            );
            let region = RegionGpu::new(local, key, PointF::new(read.x, read.y));
            let flags = u32::from(checkpoint)
                | (u32::from(replacing) << 1)
                | (u32::from(has_field) << 2)
                | (u32::from(writes_color) << 3)
                | (u32::from(alpha_lock) << 4);
            gpu.dispatch_liquify(
                &mut batch,
                &dst,
                field,
                &previous,
                &selection,
                &source.atlas,
                &source.pages,
                LiquifyParams {
                    region: GpuRegion {
                        area: region.area,
                        origin: region.origin,
                    },
                    canvas: [canvas.width as u32, canvas.height as u32],
                    mode: state.mode as u32,
                    flags,
                    dab,
                    mask_mapping: mapping,
                    inverse_radius_sq: (1.0 / (state.radius * state.radius)) as f32,
                    padding: [0.0; 3],
                },
            );
        }
        gpu.submit_batch(batch)?;
        state.preview = if checkpoint { RectF::NULL } else { disk };
        self.mark_canvas_dirty();
        Ok(())
    }

    pub(super) fn finish_liquify_tiles(
        &mut self,
        stroke: &mut StrokeState<G::Texture>,
    ) -> InkResult<()> {
        if stroke.touched.is_empty() {
            if stroke.liquify.as_ref().is_some_and(|state| state.source.is_some()) {
                self.gpu.sync()?;
            }
            return Ok(());
        }
        let original = &stroke.before.doc.layers[&stroke.id];
        let layer = self.doc.layers.get_mut(&stroke.id).unwrap();
        let empty = self.gpu.empty_tile();
        let keys: Vec<_> = stroke.touched.iter().copied().collect();
        let pairs: Vec<_> = keys
            .iter()
            .map(|&key| {
                (
                    original
                        .plane_tile(stroke.on_mask, key)
                        .unwrap_or(&empty)
                        .clone(),
                    layer.raw_plane_tile(stroke.on_mask, key).unwrap().clone(),
                )
            })
            .collect();
        for (key, changed) in keys
            .into_iter()
            .zip(self.gpu.compare_liquify_tiles(&pairs)?)
        {
            if !changed {
                layer.set_plane_tile(
                    stroke.on_mask,
                    key,
                    original.raw_plane_tile(stroke.on_mask, key).cloned(),
                );
                stroke.touched.remove(&key);
            }
        }
        Ok(())
    }
}

fn valid_sample(sample: Sample) -> bool {
    // Keep checkpoint arithmetic within the precision of its distance accumulator.
    sample.point.x.abs() <= 1.0e9
        && sample.point.y.abs() <= 1.0e9
        && sample.time.is_finite()
        && sample.pressure.is_finite()
}

fn visible_interval(bounds: RectF, start: PointF, delta: [f64; 2]) -> Option<(f64, f64)> {
    let mut enter = 0.0_f64;
    let mut leave = 1.0_f64;
    for (position, step, min, max) in [
        (start.x, delta[0], bounds.min_x(), bounds.max_x()),
        (start.y, delta[1], bounds.min_y(), bounds.max_y()),
    ] {
        if step == 0.0 {
            if position < min || position > max {
                return None;
            }
        } else {
            let a = (f64::from(min) - f64::from(position)) / step;
            let b = (f64::from(max) - f64::from(position)) / step;
            enter = enter.max(a.min(b));
            leave = leave.min(a.max(b));
        }
    }
    (enter <= leave).then_some((enter, leave))
}

impl<T: Clone> Source<T> {
    fn new<G: GpuBackend<Texture = T>>(
        gpu: &G,
        batch: &mut G::Batch,
        base: &T,
        canvas: RectF,
    ) -> InkResult<Self> {
        let side = TILE_SIDE as u32;
        let columns = (canvas.width as u32).div_ceil(side);
        let rows = (canvas.height as u32).div_ceil(side);
        let atlas = gpu.alloc_tile()?;
        let pages = gpu.alloc_texture(columns, rows, GpuFormat::Rgba32Float, false)?;
        gpu.copy_full_tile(batch, base, &atlas);
        Ok(Self {
            atlas,
            pages,
            columns,
            rows,
            bounds: RectF::NULL,
            mapping: vec![[0.0; 4]; (columns * rows) as usize],
            slots: HashMap::from([(gpu.texture_id(base), 0)]),
        })
    }

    fn include<G: GpuBackend<Texture = T>>(
        &mut self,
        gpu: &G,
        batch: &mut G::Batch,
        tiles: &HashMap<TileKey, T>,
        region: RectF,
        canvas: RectF,
    ) -> InkResult<()> {
        let region = region.intersection(canvas);
        if self.bounds.contains_rect(region) {
            return Ok(());
        }
        let side = TILE_SIDE as u32;
        let tile = side as f32;
        let envelope = RectF::from_edges(
            (region.min_x() / tile).floor() * tile,
            (region.min_y() / tile).floor() * tile,
            (region.max_x() / tile).ceil() * tile,
            (region.max_y() / tile).ceil() * tile,
        )
        .intersection(canvas)
        .union(self.bounds);
        // Slot positions remain stable as the atlas grows. Shared CoW tiles occupy one slot.
        let atlas_columns = self.columns.max(self.rows);
        let mut copies = Vec::new();
        let mut changed = self.bounds.is_empty();
        for key in tile_keys_in_rect(envelope, canvas) {
            if self.bounds.intersects(key.rect()) {
                continue;
            }
            let Some(texture) = tiles.get(&key) else {
                continue;
            };
            let next = self.slots.len() as u32;
            let slot = self
                .slots
                .entry(gpu.texture_id(texture))
                .or_insert_with(|| {
                    copies.push((next, texture));
                    next
                });
            let x = (*slot % atlas_columns) * side;
            let y = (*slot / atlas_columns) * side;
            self.mapping[(key.y as u32 * self.columns + key.x as u32) as usize] =
                [x as f32, y as f32, 0.0, 0.0];
            changed |= *slot != 0;
        }
        let count = self.slots.len() as u32;
        let atlas_rows = (self.columns * self.rows + 1).div_ceil(atlas_columns);
        let needed_width = count.next_power_of_two().min(atlas_columns) * side;
        let needed_height = count
            .div_ceil(atlas_columns)
            .next_power_of_two()
            .min(atlas_rows)
            * side;
        let (width, height) = gpu.texture_dims(&self.atlas);
        if needed_width > width || needed_height > height {
            let next =
                gpu.alloc_texture(needed_width, needed_height, GpuFormat::Rgba8Unorm, false)?;
            gpu.copy_texture(batch, &self.atlas, &next, (0, 0), (0, 0), (width, height));
            self.atlas = next;
        }
        for (slot, texture) in copies {
            let position = ((slot % atlas_columns) * side, (slot / atlas_columns) * side);
            gpu.copy_texture(batch, texture, &self.atlas, (0, 0), position, (side, side));
        }
        if changed {
            gpu.upload_liquify_pages(batch, &self.pages, self.columns, self.rows, &self.mapping)?;
        }
        self.bounds = envelope;
        Ok(())
    }
}
