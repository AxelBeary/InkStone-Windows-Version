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
        if !self
            .prediction_deadline
            .is_some_and(|end| Instant::now() < end)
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
                    GpuFormat::R16Float,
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
}
