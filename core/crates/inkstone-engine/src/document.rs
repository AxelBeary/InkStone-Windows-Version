//! Sparse 256×256 tile document model (`Painting`, `Layer`, `LayerMask`) with copy-on-write
//! tile sharing (`Clone` over `Arc`-backed GPU textures).
//! Ported from `Types.swift` and `LayerMask.swift`.

use std::collections::{HashMap, HashSet};
use uuid::Uuid;

use crate::error::InkResult;
use crate::gpu_backend::GpuBackend;
use crate::selection::PixelMask;
use crate::types::{Blend, CanvasColorSpace, LayerInfo, LayerKind, RectF, TileKey, TILE_SIDE};

/// Untouched tiles share one opaque gray value. Tile writes use CoW just like layer pixels.
#[derive(Clone)]
pub struct LayerMask<T: Clone> {
    pub background: u8,
    pub base: T,
    pub enabled: bool,
    pub tiles: HashMap<TileKey, T>,
}

impl<T: Clone> LayerMask<T> {
    pub fn new<G: GpuBackend<Texture = T>>(background: u8, gpu: &G) -> InkResult<Self> {
        let base = match background {
            0 => gpu.black_tile(),
            255 => gpu.paper_tile(),
            other => {
                let tex = gpu.alloc_tile()?;
                let v = (other as f32) / 255.0;
                let mut batch = gpu.begin_batch()?;
                gpu.fill_tex(&mut batch, &tex, [v, v, v, 1.0]);
                gpu.submit_batch(batch)?;
                tex
            }
        };
        Ok(Self {
            background,
            base,
            enabled: true,
            tiles: HashMap::new(),
        })
    }

    #[inline]
    pub fn tile(&self, key: TileKey) -> &T {
        self.tiles.get(&key).unwrap_or(&self.base)
    }

    pub fn store<G: GpuBackend<Texture = T>>(
        &mut self,
        samples: &[u8],
        key: TileKey,
        gpu: &G,
    ) -> InkResult<()> {
        if !samples.iter().any(|&v| v != self.background) {
            return Ok(());
        }
        let tex = gpu.alloc_tile()?;
        let mut rgba = vec![0u8; (TILE_SIDE * TILE_SIDE * 4) as usize];
        for (i, &v) in samples.iter().enumerate() {
            let off = i * 4;
            rgba[off] = v;
            rgba[off + 1] = v;
            rgba[off + 2] = v;
            rgba[off + 3] = 255;
        }
        gpu.upload_rgba8(
            &tex,
            0,
            0,
            TILE_SIDE as u32,
            TILE_SIDE as u32,
            &rgba,
            (TILE_SIDE * 4) as usize,
        )?;
        self.tiles.insert(key, tex);
        Ok(())
    }

    pub fn selection<G: GpuBackend<Texture = T>>(
        &self,
        doc: &Painting<T>,
        gpu: &G,
    ) -> InkResult<PixelMask<T>> {
        let mut region = RectF::NULL;
        for key in self.tiles.keys() {
            region = region.union(key.rect());
        }
        region = region.intersection(doc.bounds());
        if region.is_empty() {
            return PixelMask::new(
                &[],
                doc.width,
                doc.height,
                gpu,
                Some(RectF::NULL),
                self.background,
            );
        }
        let width = region.width as usize;
        let height = region.height as usize;
        let mut coverage = vec![self.background; width * height];
        gpu.sync()?;
        for (&key, tile) in &self.tiles {
            let rect = key.rect().intersection(region);
            if rect.is_empty() {
                continue;
            }
            let bytes = gpu.readback_tile_rgba8(tile)?;
            let rw = rect.width as usize;
            let rh = rect.height as usize;
            let src_x0 = (rect.min_x() - key.rect().min_x()) as usize;
            let src_y0 = (rect.min_y() - key.rect().min_y()) as usize;
            let dst_x0 = (rect.min_x() - region.min_x()) as usize;
            let dst_y0 = (rect.min_y() - region.min_y()) as usize;
            let side = TILE_SIDE as usize;
            for y in 0..rh {
                let dst_row = (dst_y0 + y) * width + dst_x0;
                let src_row = (src_y0 + y) * side + src_x0;
                for x in 0..rw {
                    coverage[dst_row + x] = bytes[(src_row + x) * 4];
                }
            }
        }
        PixelMask::new(
            &coverage,
            doc.width,
            doc.height,
            gpu,
            Some(region),
            self.background,
        )
    }
}

#[derive(Clone)]
pub struct Layer<T: Clone> {
    pub content_id: Uuid,
    pub info: LayerInfo,
    pub tiles: HashMap<TileKey, T>,
    pub layer_mask: Option<LayerMask<T>>,
}

impl<T: Clone> Layer<T> {
    pub fn new(info: LayerInfo) -> Self {
        Self {
            content_id: Uuid::new_v4(),
            info,
            tiles: HashMap::new(),
            layer_mask: None,
        }
    }

    #[inline]
    pub fn plane_tile(&self, on_mask: bool, key: TileKey) -> Option<&T> {
        if on_mask {
            self.layer_mask.as_ref().map(|m| m.tile(key))
        } else {
            self.tiles.get(&key)
        }
    }

    #[inline]
    pub fn raw_plane_tile(&self, on_mask: bool, key: TileKey) -> Option<&T> {
        if on_mask {
            self.layer_mask.as_ref().and_then(|m| m.tiles.get(&key))
        } else {
            self.tiles.get(&key)
        }
    }

    #[inline]
    pub fn set_plane_tile(&mut self, on_mask: bool, key: TileKey, tile: Option<T>) {
        if on_mask {
            if let Some(mask) = &mut self.layer_mask {
                match tile {
                    Some(t) => {
                        mask.tiles.insert(key, t);
                    }
                    None => {
                        mask.tiles.remove(&key);
                    }
                }
            }
        } else {
            match tile {
                Some(t) => {
                    self.tiles.insert(key, t);
                }
                None => {
                    self.tiles.remove(&key);
                }
            }
        }
    }

    pub fn occupied_keys(&self) -> HashSet<TileKey> {
        let mut keys: HashSet<TileKey> = self.tiles.keys().copied().collect();
        if let Some(mask) = &self.layer_mask {
            if mask.enabled {
                keys.extend(mask.tiles.keys().copied());
            }
        }
        keys
    }
}

/// Flat descriptor matching `InkLayerDesc` for C ABI / UI binding.
#[derive(Debug, Clone, serde::Serialize)]
pub struct FlatLayerDesc {
    pub id: Uuid,
    pub parent_id: Option<Uuid>,
    pub content_version: Uuid,
    pub kind: LayerKind,
    pub blend: Blend,
    pub opacity: f32,
    pub child_count: u32,
    pub depth: u32,
    pub visible: bool,
    pub alpha_lock: bool,
    pub clipped: bool,
    pub has_mask: bool,
    pub mask_enabled: bool,
    pub mask_background: u8,
    pub name: String,
}

#[derive(Clone)]
pub struct Painting<T: Clone> {
    pub width: i32,
    pub height: i32,
    pub roots: Vec<Uuid>,
    pub layers: HashMap<Uuid, Layer<T>>,
    pub active: Uuid,
    pub color_space: CanvasColorSpace,
    pub dpi: u32,
    pub revision: u64,
    pub mask_target: Option<Uuid>,
}

impl<T: Clone> Painting<T> {
    pub fn blank(
        width: i32,
        height: i32,
        paper: bool,
        color_space: CanvasColorSpace,
        dpi: u32,
    ) -> Self {
        let base = Layer::new(LayerInfo::new("纸张", LayerKind::Paper));
        let ink = Layer::new(LayerInfo::new("图层 1", LayerKind::Paint));
        let active = ink.info.id;
        let mut layers = HashMap::new();
        let mut roots = vec![active];
        layers.insert(active, ink);
        if paper {
            let base_id = base.info.id;
            layers.insert(base_id, base);
            roots.insert(0, base_id);
        }
        Self {
            width: width.max(1),
            height: height.max(1),
            roots,
            layers,
            active,
            color_space,
            dpi: dpi.max(1),
            revision: 1,
            mask_target: None,
        }
    }

    #[inline]
    pub fn editing_mask(&self) -> bool {
        self.mask_target == Some(self.active)
            && self
                .layers
                .get(&self.active)
                .and_then(|l| l.layer_mask.as_ref())
                .is_some()
    }

    #[inline]
    pub fn bounds(&self) -> RectF {
        RectF::new(0.0, 0.0, self.width as f32, self.height as f32)
    }

    pub fn parent(&self, id: Uuid) -> Option<Uuid> {
        self.layers
            .iter()
            .find(|(_, layer)| layer.info.children.contains(&id))
            .map(|(&k, _)| k)
    }

    pub fn children(&self, parent: Option<Uuid>) -> Vec<Uuid> {
        match parent {
            Some(pid) => self
                .layers
                .get(&pid)
                .map(|l| l.info.children.clone())
                .unwrap_or_default(),
            None => self.roots.clone(),
        }
    }

    pub fn set_children(&mut self, order: Vec<Uuid>, parent: Option<Uuid>) {
        match parent {
            Some(pid) => {
                if let Some(layer) = self.layers.get_mut(&pid) {
                    layer.info.children = order;
                }
            }
            None => self.roots = order,
        }
    }

    pub fn descendants(&self, id: Uuid) -> Vec<Uuid> {
        let mut result = vec![id];
        if let Some(layer) = self.layers.get(&id) {
            for &child in &layer.info.children {
                result.extend(self.descendants(child));
            }
        }
        result
    }

    pub fn is_visible(&self, id: Uuid) -> bool {
        let Some(layer) = self.layers.get(&id) else {
            return false;
        };
        if !layer.info.visible {
            return false;
        }
        match self.parent(id) {
            Some(pid) => self.is_visible(pid),
            None => true,
        }
    }

    pub fn painted_keys(&self) -> HashSet<TileKey> {
        let mut out = HashSet::new();
        for layer in self.layers.values() {
            out.extend(layer.occupied_keys());
        }
        out
    }

    pub fn visible_painted_keys(&self) -> HashSet<TileKey> {
        fn collect<T: Clone>(doc: &Painting<T>, ids: &[Uuid], out: &mut HashSet<TileKey>) {
            for &id in ids {
                let Some(layer) = doc.layers.get(&id) else {
                    continue;
                };
                if !layer.info.visible {
                    continue;
                }
                if layer.info.kind == LayerKind::Group {
                    collect(doc, &layer.info.children, out);
                }
                out.extend(layer.occupied_keys());
            }
        }
        let mut out = HashSet::new();
        collect(self, &self.roots, &mut out);
        out
    }

    /// Flat bottom-to-top root order, depth-first children.
    pub fn flat_layer_descriptors(&self) -> Vec<FlatLayerDesc> {
        fn visit<T: Clone>(
            doc: &Painting<T>,
            ids: &[Uuid],
            parent_id: Option<Uuid>,
            depth: u32,
            out: &mut Vec<FlatLayerDesc>,
        ) {
            for &id in ids {
                let Some(layer) = doc.layers.get(&id) else {
                    continue;
                };
                let (has_mask, mask_enabled, mask_background) = match &layer.layer_mask {
                    Some(m) => (true, m.enabled, m.background),
                    None => (false, false, 255),
                };
                out.push(FlatLayerDesc {
                    id,
                    parent_id,
                    content_version: layer.content_id,
                    kind: layer.info.kind,
                    blend: layer.info.blend,
                    opacity: layer.info.opacity,
                    child_count: layer.info.children.len() as u32,
                    depth,
                    visible: layer.info.visible,
                    alpha_lock: layer.info.alpha_lock,
                    clipped: layer.info.clipped,
                    has_mask,
                    mask_enabled,
                    mask_background,
                    name: layer.info.name.clone(),
                });
                if !layer.info.children.is_empty() {
                    visit(doc, &layer.info.children, Some(id), depth + 1, out);
                }
            }
        }
        let mut out = Vec::with_capacity(self.layers.len());
        visit(self, &self.roots, None, 0, &mut out);
        out
    }
}
