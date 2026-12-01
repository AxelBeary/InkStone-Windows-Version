//! Display-only brush prediction. The painter uses disposable copies of the active tile
//! and its accumulated coverage. Document reads, exports, and undo see only real input.
use super::*;

pub(super) struct PredictionScratch<T> {
    layer: T,
    coverage: T,
    display: Vec<T>,
}

impl<G: GpuBackend> Engine<G> {
    pub(super) fn render_prediction(
        &mut self,
        batch: &mut G::Batch,
    ) -> InkResult<Vec<(TileKey, G::Texture)>> {
        if self
            .prediction_deadline
            .is_none_or(|end| Instant::now() >= end)
        {
            self.prediction_deadline = None;
            return Ok(Vec::new());
        }
        let mut dabs = self
            .sampler
            .as_ref()
            .map(StrokeSampler::predicted_dabs)
            .unwrap_or_default();
        if dabs.is_empty() {
            self.prediction_deadline = None;
            return Ok(Vec::new());
        }

        let Some(mut stroke) = self.stroke.take() else {
            return Ok(Vec::new());
        };
        // Match the next grain/bristle phase without consuming it in the real stroke.
        let mut phase = stroke.phase;
        phase.apply(
            &mut dabs,
            stroke.tool,
            stroke.profile.tip_shape,
            stroke.grain_seed,
        );
        let mut tiles = Vec::new();
        let result = self.encode_dab_batch(
            &dabs,
            &mut stroke,
            batch,
            &mut HashMap::new(),
            Some(&mut tiles),
        );
        self.stroke = Some(stroke);
        result?;
        if !tiles.is_empty() {
            // The presenter unregisters when clean. Schedule the frame that removes this tail.
            self.mark_canvas_dirty();
        }
        Ok(tiles)
    }

    pub(super) fn prediction_tile(
        &mut self,
        stroke: &StrokeState<G::Texture>,
        key: TileKey,
        batch: &mut G::Batch,
    ) -> InkResult<(G::Texture, G::Texture)> {
        if self.prediction_scratch.is_none() {
            self.prediction_scratch = Some(PredictionScratch {
                layer: self.gpu.alloc_tile()?,
                coverage: self.gpu.alloc_texture(
                    TILE_SIDE as u32,
                    TILE_SIDE as u32,
                    self.gpu.coverage_format(),
                    false,
                )?,
                display: Vec::new(),
            });
        }
        let scratch = self.prediction_scratch.as_ref().unwrap();
        let empty = self.gpu.empty_tile();
        let base = self.doc.layers[&stroke.id]
            .plane_tile(stroke.on_mask, key)
            .unwrap_or(&empty);
        self.gpu.copy_full_tile(batch, base, &scratch.layer);
        if let Some(coverage) = stroke.coverage.get(&key) {
            self.gpu.copy_full_tile(batch, coverage, &scratch.coverage);
        } else {
            self.gpu.fill_tex(batch, &scratch.coverage, [0.0; 4]);
        }
        Ok((scratch.layer.clone(), scratch.coverage.clone()))
    }

    pub(super) fn compose_prediction(
        &mut self,
        stroke: &StrokeState<G::Texture>,
        key: TileKey,
        layer: &G::Texture,
        batch: &mut G::Batch,
        index: usize,
    ) -> InkResult<G::Texture> {
        let scratch = self.prediction_scratch.as_mut().unwrap();
        if index == scratch.display.len() {
            scratch.display.push(self.gpu.alloc_tile()?);
        }
        let dst = scratch.display[index].clone();
        if stroke.on_mask && self.solo_mask {
            self.gpu.copy_full_tile(batch, layer, &dst);
        } else {
            self.gpu.fill_tex(batch, &dst, [0.0; 4]);
            self.scratch_index = 0;
            let roots = self.doc.roots.clone();
            self.compose(&roots, key, batch, &dst, Some((stroke.id, layer)))?;
        }
        Ok(dst)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{BrushCatalog, D3D12Engine};

    fn brush(lead: u8, smoothing: f32) -> BrushSettings {
        let mut settings = BrushSettings::default();
        BrushCatalog::find_factory("hard-round")
            .unwrap()
            .recipe
            .apply_to(&mut settings);
        settings.color = InkColor::BLACK;
        settings.size = 3.0;
        settings.profile_mut().prediction_ms = lead;
        settings.profile_mut().smoothing = smoothing;
        settings
    }

    #[test]
    fn adaptive_filter_stabilizes_slow_jitter_and_finishes_at_measured_tip() {
        let mut sampler = StrokeSampler::new(brush(0, 0.85), Tool::Brush);
        for i in 0..60 {
            let x = if i % 2 == 0 { 60.0 } else { 62.0 };
            let dabs = sampler.input(Sample::new(x, 17.0, 1.0, 0.0, 0.0, i as f64 / 120.0));
            if i == 0 {
                assert_eq!(dabs[0].shape[0], x);
            }
            if i > 20 {
                assert!(dabs.iter().all(|d| (d.shape[0] - 61.0).abs() < 0.6));
            }
        }
        let mut last = Sample::new(98.0, 17.0, 0.5, 0.0, 0.0, 0.5);
        let moving = sampler.input(last);
        assert!(moving.last().unwrap().shape[0] < 97.0);
        // A duplicate terminal packet must not stamp or change the measured endpoint.
        last.pressure = 0.001;
        assert!(sampler.input(last).is_empty());
        let end = sampler.finish();
        assert!((end.last().unwrap().shape[0] - 98.0).abs() <= 0.25);
    }

    #[test]
    fn prediction_changes_only_the_presented_frame_and_expires_on_pause() {
        let mut engine =
            D3D12Engine::create_hardware(300, 64, 300, CanvasColorSpace::SRgb, true).unwrap();
        engine
            .begin_stroke(brush(20, 0.0), Tool::Brush, Some(1))
            .unwrap();
        let sample = |x, t| Sample::new(x, 32.0, 1.0, 0.0, 0.0, t);
        engine
            .push_samples(&[
                sample(238.0, 0.0),
                sample(246.0, 0.008),
                sample(254.0, 0.016),
            ])
            .unwrap();
        let committed = engine.read_merged_pixels().unwrap();
        let measured_frame = engine.render_to_rgba(300, 64).unwrap();
        let present = |e: &mut D3D12Engine| {
            e.with_present_frame(300, 64, true, |gpu, batch, frame| {
                gpu.render_offscreen_rgba(batch, 300, 64, frame)
            })
            .unwrap()
        };

        engine.prediction_deadline = Some(Instant::now() + Duration::from_secs(5));
        let preview = present(&mut engine);
        let ahead = (32 * 300 + 263) * 4;
        assert!(preview[ahead] < measured_frame[ahead]);
        assert_eq!(engine.read_merged_pixels().unwrap(), committed);
        assert_eq!(engine.render_to_rgba(300, 64).unwrap(), measured_frame);
        engine.prediction_deadline = Some(Instant::now());
        assert_eq!(present(&mut engine), measured_frame);

        // A reversal invalidates the forecast without advancing the real sampler or coverage.
        engine.push_samples(&[sample(249.0, 0.024)]).unwrap();
        assert_eq!(
            present(&mut engine),
            engine.render_to_rgba(300, 64).unwrap()
        );
        engine.end_stroke().unwrap();
        let final_pixels = engine.read_merged_pixels().unwrap();
        assert_eq!(
            &final_pixels[ahead..ahead + 4],
            &committed[ahead..ahead + 4]
        );
        engine.undo().unwrap();
        engine.redo().unwrap();
        assert_eq!(engine.read_merged_pixels().unwrap(), final_pixels);
    }

    #[test]
    fn eraser_prediction_anti_flash_trap_1_method_a_and_b_and_empty_tile() {
        for (tool, erasing) in [(Tool::Brush, true), (Tool::Eraser, true)] {
            let mut engine =
                D3D12Engine::create_hardware(512, 256, 144, CanvasColorSpace::SRgb, false).unwrap();
            // Fill ONLY tile (0, 0) with solid red; leave tile (1, 0) sparse/unallocated
            let tile = engine.gpu.alloc_tile().unwrap();
            let mut batch = engine.gpu.begin_batch().unwrap();
            engine.gpu.fill_tex(&mut batch, &tile, [1.0, 0.0, 0.0, 1.0]);
            engine.gpu.submit_and_wait(batch).unwrap();
            let active = engine.doc.active;
            engine
                .doc
                .layers
                .get_mut(&active)
                .unwrap()
                .tiles
                .insert(TileKey::new(0, 0), tile);
            engine.invalidate();

            let mut s = brush(24, 0.0);
            s.size = 12.0; // Radius 6 -> committed stroke at x=240 stops at x=246; x=250 is purely predicted
            s.opacity = 1.0;
            s.pigment = true; // Trap #1: pigment ON + vivid green foreground
            s.color = InkColor::new(0.0, 1.0, 0.0);
            s.profile_mut().pressure_size_enabled = false;
            engine.viewport.zoom = 1.0;

            assert!(engine
                .begin_stroke_ex(s, tool, Some(erasing), Some(7))
                .unwrap());
            engine
                .push_samples(&[
                    Sample::new(180.0, 128.0, 1.0, 0.0, 0.0, 0.000),
                    Sample::new(210.0, 128.0, 1.0, 0.0, 0.0, 0.008),
                    Sample::new(240.0, 128.0, 1.0, 0.0, 0.0, 0.016),
                ])
                .unwrap();

            // Committed tile at x=250 must still be untouched solid red
            let committed_tile = engine.doc.layers[&active].tiles[&TileKey::new(0, 0)].clone();
            assert_eq!(
                engine.gpu.readback_pixel_rgba8(&committed_tile, 250, 128).unwrap(),
                [255, 0, 0, 255]
            );

            // Present with live StrokePrediction active!
            engine.prediction_deadline = Some(Instant::now() + Duration::from_secs(5));
            let preview = engine
                .with_present_frame(512, 256, true, |gpu, batch, frame| {
                    gpu.render_offscreen_rgba(batch, 512, 256, frame)
                })
                .unwrap();

            // Across committed + predicted + empty tile (1,0): ZERO green pigment flash!
            for x in 180..300 {
                let idx = (128 * 512 + x) * 4;
                let px = &preview[idx..idx + 4];
                assert!(
                    px[1] <= px[0].saturating_add(2) && px[1] <= px[2].saturating_add(2),
                    "Trap #1 green pigment flash during prediction at x={x} ({tool:?}): {px:?}"
                );
            }
            // Predicted tail at x=250 MUST actually erase red toward neutral checkerboard (G == B > 140, R < 230)
            let pred_px = &preview[(128 * 512 + 250) * 4..(128 * 512 + 250) * 4 + 4];
            assert!(
                pred_px[1] > 140
                    && (pred_px[1] as i32 - pred_px[2] as i32).abs() <= 2
                    && pred_px[0] < 230,
                "Predicted erase tail at x=250 should erase red without green flash ({tool:?}), got {pred_px:?}"
            );
            // Empty tile (1, 0) must stay unallocated AND pure neutral checkerboard (0 pigment flash)
            assert!(!engine.doc.layers[&active].tiles.contains_key(&TileKey::new(1, 0)));
            for x in 260..290 {
                let idx = (128 * 512 + x) * 4;
                let px = &preview[idx..idx + 4];
                assert!(
                    px[0] == px[1] && px[1] == px[2],
                    "Empty tile (1, 0) flashed colored pixels at x={x} ({tool:?}): {px:?}"
                );
            }
            // Committed tile at x=250 STILL untouched solid red after prediction render
            assert_eq!(
                engine.gpu.readback_pixel_rgba8(&committed_tile, 250, 128).unwrap(),
                [255, 0, 0, 255]
            );
            engine.end_stroke().unwrap();
        }
    }
}
