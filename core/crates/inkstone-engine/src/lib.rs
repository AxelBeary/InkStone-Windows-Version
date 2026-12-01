//! Core InkStone painting engine: sparse CoW tile document, StrokeSampler,
//! factory brush catalog, FP16 smudge, Willow, bucket, gradient, layers,
//! layer masks, sparse selections, free transform, 72-step UndoArchive, and ColorMath.

pub mod brush;
pub mod canvas_spec;
pub mod color;
pub mod d3d12_bridge;
pub mod document;
pub mod engine;
pub mod error;
pub mod gpu_backend;
pub mod gradient;
pub mod io_bridge;
pub mod selection;
pub mod software_gpu;
pub mod types;
pub mod undo;
pub mod willow;

pub use brush::{BrushCatalog, BrushPreset, BrushPresetGroup, BrushPreviewKey, BrushRecipe, StrokeSampler};
pub use canvas_spec::{CanvasPreset, CanvasSpec, CanvasTemplateGroup};
pub use color::{ColorPalettePreset, HslColor, HsvColor, InkColor, LabColor};
pub use d3d12_bridge::{D3D12Engine, D3D12GpuBackend};
pub use document::{FlatLayerDesc, Layer, LayerMask, Painting};
pub use engine::{DocumentSummary, Engine, StrokeState};
pub use error::{InkError, InkResult};
pub use gpu_backend::{GpuBackend, GpuFormat, PresentFrameDesc, SelectionOverlayDesc};
pub use gradient::{ColorGradient, GradientOperation, GradientPreset, GradientShape, GradientStop};
pub use io_bridge::painting_to_io_document;
pub use selection::{expand_mask, feather_mask, lasso_rasterize, wand_select, MaskArchiveInfo, PixelMask};
pub use software_gpu::SoftwareGpu;
pub use types::{
    Affine2D, Blend, BrushFamily, BrushProfile, BrushSettings, BrushTipShape, CanvasColorSpace,
    CharcoalGrain, Dab, EraserSettings, EyedropperSampleSource, LayerInfo, LayerKind,
    LayerMaskSource, MaskOp, PaintGpu, PointF, RectF, RegionGpu, Sample, TileKey, Tool,
    TransparentSlot, ViewGpu, Viewport, WandOptions, WarpGpu, WillowMode, MAX_CANVAS_SIDE,
    TILE_BYTES, TILE_SIDE, TILE_SIDE_U32,
};
pub use undo::{
    HistoryContents, HistoryEntry, Snapshot, UndoArchive, UndoArchiveBudget, UndoArchiveStore,
    DEFAULT_DISK_BUDGET_BYTES, HOT_UNDO_BUDGET_BYTES, MAX_UNDO_STEPS,
};
pub use willow::{WillowRasterizer, WillowStroke};
