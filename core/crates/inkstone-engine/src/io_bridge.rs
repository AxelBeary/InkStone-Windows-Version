//! Bridge between GPU-backed `Engine<G>` and pure-CPU `inkstone-io` persistence,
//! PSD import, and banded PNG/JPEG/TIFF/BMP/WebP export.

use std::collections::HashMap;
use std::path::Path;
use uuid::Uuid;

use inkstone_io::{
    export_banded, import_image, read_inkstone, write_inkstone, BlendMode as IoBlendMode,
    CanvasColorSpace as IoColorSpace, ExportImageFormat, IoError, LayerData, LayerInfo as IoLayerInfo,
    LayerKind as IoLayerKind, LayerMaskData, PaintingDocument, TileKey as IoTileKey, TilePayload,
};

use crate::document::{Layer, LayerMask, Painting};
use crate::engine::Engine;
use crate::error::{InkError, InkResult};
use crate::gpu_backend::GpuBackend;
use crate::types::{Blend, CanvasColorSpace, LayerInfo, LayerKind, TileKey, TILE_SIDE};

impl From<IoError> for InkError {
    fn from(err: IoError) -> Self {
        match err {
            IoError::Io(e) => Self::Io(e.to_string()),
            IoError::Format(s) | IoError::Unsupported(s) => Self::Format(s),
            IoError::Json(e) => Self::Format(e.to_string()),
            IoError::InvalidArg(s) => Self::InvalidArg(s),
            IoError::NotFound(s) => Self::NotFound(s),
        }
    }
}

pub fn to_io_color_space(cs: CanvasColorSpace) -> IoColorSpace {
    match cs {
        CanvasColorSpace::SRgb => IoColorSpace::SRgb,
        CanvasColorSpace::DisplayP3 => IoColorSpace::DisplayP3,
        CanvasColorSpace::AdobeRgb => IoColorSpace::AdobeRgb,
    }
}

pub fn from_io_color_space(cs: IoColorSpace) -> CanvasColorSpace {
    match cs {
        IoColorSpace::SRgb => CanvasColorSpace::SRgb,
        IoColorSpace::DisplayP3 => CanvasColorSpace::DisplayP3,
        IoColorSpace::AdobeRgb => CanvasColorSpace::AdobeRgb,
    }
}

pub fn to_io_blend(b: Blend) -> IoBlendMode {
    IoBlendMode::from_i32(b as i32).unwrap_or(IoBlendMode::Normal)
}

pub fn from_io_blend(b: IoBlendMode) -> Blend {
    Blend::from_i32(b as i32).unwrap_or(Blend::Normal)
}

pub fn to_io_layer_kind(k: LayerKind) -> IoLayerKind {
    match k {
        LayerKind::Paint => IoLayerKind::Paint,
        LayerKind::Group => IoLayerKind::Group,
        LayerKind::Paper => IoLayerKind::Paper,
    }
}

pub fn from_io_layer_kind(k: IoLayerKind) -> LayerKind {
    match k {
        IoLayerKind::Paint => LayerKind::Paint,
        IoLayerKind::Group => LayerKind::Group,
        IoLayerKind::Paper => LayerKind::Paper,
    }
}

impl<G: GpuBackend> Engine<G> {
    /// Captures the current GPU-backed document into a pure-CPU `PaintingDocument`
    /// with texture-identity deduplication for fast `.inkstone` saving.
    pub fn to_io_document(&self) -> InkResult<PaintingDocument> {
        self.gpu.sync()?;
        let mut tex_cache: HashMap<u64, Option<TilePayload>> = HashMap::new();
        let mut convert_tile = |tex: &G::Texture| -> InkResult<Option<TilePayload>> {
            let tid = self.gpu.texture_id(tex);
            if let Some(cached) = tex_cache.get(&tid) {
                return Ok(cached.clone());
            }
            let raw = self.gpu.readback_tile_rgba8(tex)?;
            let payload = TilePayload::from_tile_vec(raw)?;
            tex_cache.insert(tid, payload.clone());
            Ok(payload)
        };

        let mut layers: HashMap<Uuid, LayerData> = HashMap::with_capacity(self.doc.layers.len());
        for (&id, layer) in &self.doc.layers {
            let io_info = IoLayerInfo {
                id: layer.info.id,
                name: layer.info.name.clone(),
                kind: to_io_layer_kind(layer.info.kind),
                visible: layer.info.visible,
                alpha_lock: layer.info.alpha_lock,
                clipped: layer.info.clipped,
                opacity: layer.info.opacity,
                blend: to_io_blend(layer.info.blend),
                children: layer.info.children.clone(),
            };
            let mut tiles = HashMap::new();
            for (&key, tex) in &layer.tiles {
                if key.x < 0 || key.y < 0 {
                    continue;
                }
                if let Some(payload) = convert_tile(tex)? {
                    tiles.insert(IoTileKey::new(key.x as u32, key.y as u32), payload);
                }
            }
            let layer_mask = match &layer.layer_mask {
                Some(mask) => {
                    let mut mtiles = HashMap::new();
                    for (&key, tex) in &mask.tiles {
                        if key.x < 0 || key.y < 0 {
                            continue;
                        }
                        if let Some(payload) = convert_tile(tex)? {
                            mtiles.insert(IoTileKey::new(key.x as u32, key.y as u32), payload);
                        }
                    }
                    Some(LayerMaskData {
                        background: mask.background,
                        enabled: mask.enabled,
                        tiles: mtiles,
                    })
                }
                None => None,
            };
            layers.insert(
                id,
                LayerData {
                    info: io_info,
                    tiles,
                    layer_mask,
                },
            );
        }

        let doc = PaintingDocument {
            width: self.doc.width as u32,
            height: self.doc.height as u32,
            roots: self.doc.roots.clone(),
            layers,
            active: self.doc.active,
            color_space: to_io_color_space(self.doc.color_space),
            dpi: self.doc.dpi,
        };
        doc.validate()?;
        Ok(doc)
    }

    /// Uploads a pure-CPU `PaintingDocument` onto the GPU with solid-tile & Arc dedup.
    pub fn painting_from_io_document(
        gpu: &G,
        io_doc: &PaintingDocument,
    ) -> InkResult<Painting<G::Texture>> {
        io_doc.validate()?;
        let mut solid_cache: HashMap<u32, G::Texture> = HashMap::new();
        let mut arc_cache: HashMap<usize, G::Texture> = HashMap::new();

        let mut upload_payload = |payload: &TilePayload| -> InkResult<Option<G::Texture>> {
            match payload {
                TilePayload::Solid(0) => Ok(None),
                TilePayload::Solid(rgba) => {
                    if let Some(existing) = solid_cache.get(rgba) {
                        return Ok(Some(existing.clone()));
                    }
                    let tex = gpu.alloc_tile()?;
                    let raw = payload.to_vec();
                    gpu.upload_rgba8(
                        &tex,
                        0,
                        0,
                        TILE_SIDE as u32,
                        TILE_SIDE as u32,
                        &raw,
                        (TILE_SIDE * 4) as usize,
                    )?;
                    solid_cache.insert(*rgba, tex.clone());
                    Ok(Some(tex))
                }
                TilePayload::Pixels(arc) => {
                    let ptr_key = std::sync::Arc::as_ptr(arc) as usize;
                    if let Some(existing) = arc_cache.get(&ptr_key) {
                        return Ok(Some(existing.clone()));
                    }
                    let tex = gpu.alloc_tile()?;
                    gpu.upload_rgba8(
                        &tex,
                        0,
                        0,
                        TILE_SIDE as u32,
                        TILE_SIDE as u32,
                        arc.as_ref(),
                        (TILE_SIDE * 4) as usize,
                    )?;
                    arc_cache.insert(ptr_key, tex.clone());
                    Ok(Some(tex))
                }
            }
        };

        let mut layers: HashMap<Uuid, Layer<G::Texture>> = HashMap::with_capacity(io_doc.layers.len());
        for (&id, io_layer) in &io_doc.layers {
            let info = LayerInfo {
                id: io_layer.info.id,
                name: io_layer.info.name.clone(),
                kind: from_io_layer_kind(io_layer.info.kind),
                visible: io_layer.info.visible,
                alpha_lock: io_layer.info.alpha_lock,
                clipped: io_layer.info.clipped,
                opacity: io_layer.info.opacity,
                blend: from_io_blend(io_layer.info.blend),
                children: io_layer.info.children.clone(),
            };
            let mut layer = Layer::new(info);
            for (&key, payload) in &io_layer.tiles {
                if let Some(tex) = upload_payload(payload)? {
                    layer.tiles.insert(TileKey::new(key.x as i32, key.y as i32), tex);
                }
            }
            if let Some(io_mask) = &io_layer.layer_mask {
                let mut mask = LayerMask::new(io_mask.background, gpu)?;
                mask.enabled = io_mask.enabled;
                for (&key, payload) in &io_mask.tiles {
                    if let Some(tex) = upload_payload(payload)? {
                        mask.tiles.insert(TileKey::new(key.x as i32, key.y as i32), tex);
                    }
                }
                layer.layer_mask = Some(mask);
            }
            layers.insert(id, layer);
        }

        Ok(Painting {
            width: io_doc.width as i32,
            height: io_doc.height as i32,
            roots: io_doc.roots.clone(),
            layers,
            active: io_doc.active,
            color_space: from_io_color_space(io_doc.color_space),
            dpi: io_doc.dpi.max(1),
            revision: 0,
            mask_target: None,
        })
    }

    pub fn open_inkstone(&mut self, path: &Path) -> InkResult<()> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let io_doc = read_inkstone(path)?;
        let painting = Self::painting_from_io_document(self.gpu.as_ref(), &io_doc)?;
        self.replace(painting, true);
        Ok(())
    }

    pub fn import_file(&mut self, path: &Path) -> InkResult<()> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let is_native = path
            .extension()
            .and_then(|e| e.to_str())
            .is_some_and(|e| e.eq_ignore_ascii_case("inkstone"));
        let io_doc = if is_native {
            read_inkstone(path)?
        } else {
            import_image(path)?
        };
        let painting = Self::painting_from_io_document(self.gpu.as_ref(), &io_doc)?;
        self.replace(painting, is_native);
        Ok(())
    }

    pub fn save_inkstone(&mut self, path: &Path) -> InkResult<()> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        let io_doc = self.to_io_document()?;
        write_inkstone(&io_doc, path)?;
        self.mark_saved();
        Ok(())
    }

    pub fn export_file(
        &mut self,
        path: &Path,
        format: ExportImageFormat,
        jpeg_quality: f32,
    ) -> InkResult<()> {
        self.end_stroke()?;
        if self.floating.is_some() {
            self.apply_transform()?;
        }
        if format == ExportImageFormat::Inkstone {
            // An exported copy must not change the recovery baseline of the open project.
            write_inkstone(&self.to_io_document()?, path)?;
            return Ok(());
        }
        let w = self.doc.width as u32;
        let h = self.doc.height as u32;
        let dpi = self.doc.dpi;
        let cs = to_io_color_space(self.doc.color_space);

        // Render via banded GPU composite into export_banded (zero full-canvas GPU stall).
        let merged = self.read_merged_pixels()?;
        let row_bytes = (w as usize) * 4;
        export_banded(path, w, h, dpi, cs, format, jpeg_quality, |y_start, bh, dst| {
            let start = (y_start as usize) * row_bytes;
            let len = (bh as usize) * row_bytes;
            dst.copy_from_slice(&merged[start..start + len]);
            Ok(())
        })?;
        Ok(())
    }
}
