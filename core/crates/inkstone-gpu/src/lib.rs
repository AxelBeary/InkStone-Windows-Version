//! Direct3D 12 compute/render backend, tile VRAM pool, DXIL shaders,
//! and G-Sync-safe `SwapChainForComposition` presenter for InkStone Windows.

pub mod context;
pub mod descriptors;
pub mod dxil;
pub mod memory;
pub mod pipelines;
pub mod presenter;
pub mod texture;

use std::fmt;
use std::sync::Arc;

pub use context::{BoundsQueryEntry, GpuBatch, GpuContext, ThumbDrawQuad};
pub use presenter::SwapChainPresenter;
pub use texture::{GpuTexture, TextureFormat, TILE_BYTES, TILE_SIDE};

#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct LiquifyParams {
    pub region: RegionGpu,
    pub canvas: [u32; 2],
    pub mode: u32,
    pub flags: u32,
    pub dab: [f32; 4],
    pub mask_mapping: [i32; 4],
    pub inverse_radius_sq: f32,
    pub padding: [f32; 3],
}

impl LiquifyParams {
    pub const CHECKPOINT: u32 = 1;
    pub const REPLACING_PREVIEW: u32 = 2;
    pub const HAS_FIELD: u32 = 4;
    pub const WRITE_COLOR: u32 = 8;
    pub const ALPHA_LOCK: u32 = 16;
}

#[derive(Debug, Clone)]
pub enum GpuError {
    AdapterNotFound(String),
    D3D12(String, i32),
    SwapChain(String, i32),
    OutOfMemory(String),
    InvalidArg(String),
}

impl GpuError {
    pub(crate) fn from_hresult(op: &str, err: windows::core::Error) -> Self {
        Self::D3D12(format!("{op}: {}", err.message()), err.code().0)
    }
}

impl fmt::Display for GpuError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::AdapterNotFound(m) => write!(f, "GPU adapter not found: {m}"),
            Self::D3D12(m, hr) => write!(f, "D3D12 error (0x{:08x}): {m}", *hr as u32),
            Self::SwapChain(m, hr) => write!(f, "DXGI SwapChain error (0x{:08x}): {m}", *hr as u32),
            Self::OutOfMemory(m) => write!(f, "GPU out of memory: {m}"),
            Self::InvalidArg(m) => write!(f, "Invalid GPU argument: {m}"),
        }
    }
}

impl std::error::Error for GpuError {}

#[derive(Debug, Clone, Default)]
pub struct GpuOptions {
    pub prefer_warp: bool,
    pub force_pingpong: bool,
    pub enable_debug_layer: bool,
}

#[derive(Debug, Clone)]
pub struct GpuInfo {
    pub adapter_name: String,
    pub vendor_id: u32,
    pub device_id: u32,
    pub dedicated_video_memory: u64,
    pub shared_system_memory: u64,
    pub typed_uav_load_additional_formats: bool,
    pub rgba8_typed_uav_load: bool,
    pub rgba16f_typed_uav_load: bool,
    pub r16f_typed_uav_load: bool,
    pub rgba32f_typed_uav_load: bool,
    pub coverage_format: String,
    pub using_pingpong_fallback: bool,
    pub recommended_budget_bytes: u64,
}

impl GpuInfo {
    pub fn to_json(&self) -> String {
        let escaped_name = self
            .adapter_name
            .replace('\\', "\\\\")
            .replace('"', "\\\"");
        format!(
            concat!(
                "{{",
                "\"adapterName\":\"{}\",",
                "\"vendorId\":{},",
                "\"deviceId\":{},",
                "\"dedicatedVideoMemory\":{},",
                "\"sharedSystemMemory\":{},",
                "\"typedUavLoadAdditionalFormats\":{},",
                "\"rgba8TypedUavLoad\":{},",
                "\"rgba16fTypedUavLoad\":{},",
                "\"r16fTypedUavLoad\":{},",
                "\"rgba32fTypedUavLoad\":{},",
                "\"coverageFormat\":\"{}\",",
                "\"usingPingPongFallback\":{},",
                "\"recommendedBudgetBytes\":{}",
                "}}"
            ),
            escaped_name,
            self.vendor_id,
            self.device_id,
            self.dedicated_video_memory,
            self.shared_system_memory,
            self.typed_uav_load_additional_formats,
            self.rgba8_typed_uav_load,
            self.rgba16f_typed_uav_load,
            self.r16f_typed_uav_load,
            self.rgba32f_typed_uav_load,
            self.coverage_format,
            self.using_pingpong_fallback,
            self.recommended_budget_bytes,
        )
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct DabGpu {
    pub shape: [f32; 4],
    pub dynamics: [f32; 4],
    pub grain_phase: u32,
    pub bristle_travel: f32,
    pub bristle_direction: f32,
    pub _pad: u32,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct RegionGpu {
    pub area: [u32; 4],
    pub origin: [i32; 4],
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct PaintParamsGpu {
    pub color: [f32; 4],
    pub controls: [f32; 4],
    pub flags: [u32; 4],
    pub grain: [f32; 4],
}

impl PaintParamsGpu {
    pub const fn flags_bits(alpha_locked: bool, erasing: bool, pigment: bool, pressure_opacity: bool) -> u32 {
        (if alpha_locked { 1 } else { 0 })
            | (if erasing { 2 } else { 0 })
            | (if pigment { 4 } else { 0 })
            | (if pressure_opacity { 8 } else { 0 })
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct WarpParamsGpu {
    pub inv_x: [f32; 4],
    pub inv_y: [f32; 4],
    pub source: [i32; 4],
    pub core: [i32; 4],
    pub sample_origin_and_pass: [i32; 4],
}

#[derive(Debug, Clone, Copy)]
pub struct ViewportParams {
    pub offset_x: f32,
    pub offset_y: f32,
    pub zoom: f32,
    pub rotation: f32,
    pub dpi_scale_x: f32,
    pub dpi_scale_y: f32,
    pub matte_color: [f32; 4],
    pub ants_phase: f32,
    pub flipped_h: bool,
    pub flipped_v: bool,
    pub dark_mode: bool,
}

pub struct RenderTile<'a> {
    pub doc_rect: [f32; 4],
    pub uv_rect: [f32; 4],
    pub texture: &'a Arc<GpuTexture>,
}

pub struct RenderSelection<'a> {
    pub bounds: [f32; 4],
    pub mapping: [i32; 4],
    pub canvas_size: [i32; 2],
    pub texture: &'a Arc<GpuTexture>,
}

/// Encoding of the composited document pixels before display on an SDR sRGB surface.
#[derive(Clone, Copy)]
#[repr(u32)]
pub enum SceneColorSpace {
    Srgb = 0,
    DisplayP3 = 1,
    AdobeRgb = 2,
}

pub struct RenderScene<'a> {
    pub color_space: SceneColorSpace,
    pub doc_width: u32,
    pub doc_height: u32,
    pub viewport: ViewportParams,
    pub ground: &'a Arc<GpuTexture>,
    pub tiles: Vec<RenderTile<'a>>,
    pub selection: Option<RenderSelection<'a>>,
}
