use std::ffi::c_void;
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::thread::{self, ThreadId};
use std::sync::Arc;

use windows::core::{AgileReference, Interface, IUnknown, HRESULT};
use windows::Win32::Foundation::{HANDLE, WAIT_OBJECT_0, WAIT_TIMEOUT};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::System::Threading::WaitForSingleObjectEx;

use crate::context::GpuBatch;
use crate::descriptors::CpuSlot;
use crate::{GpuContext, GpuError, RenderScene};

const SWAP_CHAIN_BUFFER_COUNT: u32 = 3;

// Verified from WindowsAppSDK `microsoft.ui.xaml.media.dxinterop.h`
windows_core::imp::define_interface!(
    IWinUi3SwapChainPanelNative,
    IWinUi3SwapChainPanelNative_Vtbl,
    0x63aad0b8_7c24_40ff_85a8_640d944cc325
);
windows_core::imp::interface_hierarchy!(IWinUi3SwapChainPanelNative, IUnknown);

#[allow(non_snake_case)]
impl IWinUi3SwapChainPanelNative {
    pub unsafe fn SetSwapChain(&self, swap_chain: Option<&IDXGISwapChain>) -> windows::core::Result<()> {
        let raw_sc = swap_chain.map_or(std::ptr::null_mut(), |sc| sc.as_raw());
        (Interface::vtable(self).SetSwapChain)(Interface::as_raw(self), raw_sc).ok()
    }
}

#[repr(C)]
#[doc(hidden)]
#[allow(non_snake_case)]
pub struct IWinUi3SwapChainPanelNative_Vtbl {
    pub base__: windows::core::IUnknown_Vtbl,
    pub SetSwapChain:
        unsafe extern "system" fn(*mut c_void, *mut c_void) -> HRESULT,
}

struct FrameLatency {
    event: OwnedHandle,
    ready: bool,
}

impl FrameLatency {
    fn wait(&mut self, timeout_ms: u32) -> Result<bool, GpuError> {
        if !self.ready {
            match unsafe { WaitForSingleObjectEx(HANDLE(self.event.as_raw_handle()), timeout_ms, false) } {
                WAIT_OBJECT_0 => self.ready = true,
                WAIT_TIMEOUT => return Ok(false),
                _ => return Err(GpuError::from_hresult("WaitForSingleObjectEx", windows::core::Error::from_win32())),
            }
        }
        Ok(true)
    }
}

/// G-Sync / VRR-safe `CreateSwapChainForComposition` presenter bound to WinUI 3 `SwapChainPanel`.
pub struct SwapChainPresenter {
    gpu: Arc<GpuContext>,
    panel: AgileReference<IUnknown>,
    panel_thread: ThreadId,
    swap_chain2: IDXGISwapChain2,
    swap_chain3: IDXGISwapChain3,
    latency: FrameLatency,
    backbuffers: Vec<ID3D12Resource>,
    rtvs: Vec<CpuSlot>,
    frame_fence_values: [u64; SWAP_CHAIN_BUFFER_COUNT as usize],
    width_px: u32,
    height_px: u32,
    dpi_scale_x: f32,
    dpi_scale_y: f32,
}


impl SwapChainPresenter {
    /// Attaches a WinUI 3 `SwapChainPanel` (`IUnknown*`) using G-Sync-safe composition flags.
    /// # Safety
    /// A non-null pointer must be a live SwapChainPanel IUnknown for the duration
    /// of the call. Attach on the panel's owning UI thread.
    pub unsafe fn attach_panel(
        gpu: Arc<GpuContext>,
        swap_chain_panel_unknown: *mut c_void,
        width_px: u32,
        height_px: u32,
        dpi_scale_x: f32,
        dpi_scale_y: f32,
    ) -> Result<Self, GpuError> {
        if swap_chain_panel_unknown.is_null() {
            return Err(GpuError::InvalidArg("swap_chain_panel_unknown is null".into()));
        }
        let panel_unk = IUnknown::from_raw_borrowed(&swap_chain_panel_unknown)
            .ok_or_else(|| GpuError::InvalidArg("Invalid IUnknown pointer".into()))?;
        let panel: IWinUi3SwapChainPanelNative = panel_unk
            .cast()
            .map_err(|e| GpuError::from_hresult("QueryInterface ISwapChainPanelNative", e))?;

        let w = width_px.max(1);
        let h = height_px.max(1);
        let desc = DXGI_SWAP_CHAIN_DESC1 {
            Width: w,
            Height: h,
            Format: DXGI_FORMAT_B8G8R8A8_UNORM,
            Stereo: false.into(),
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount: SWAP_CHAIN_BUFFER_COUNT,
            Scaling: DXGI_SCALING_STRETCH,
            SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
            AlphaMode: DXGI_ALPHA_MODE_PREMULTIPLIED,
            Flags: DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT.0 as u32,
        };

        let swap_chain1 = {
            let inner = gpu.inner.lock();
            gpu.factory
                .CreateSwapChainForComposition(&inner.queue, &desc, None)
                .map_err(|e| GpuError::from_hresult("CreateSwapChainForComposition", e))?
        };

        let swap_chain2: IDXGISwapChain2 = swap_chain1
            .cast()
            .map_err(|e| GpuError::from_hresult("cast IDXGISwapChain2", e))?;
        let swap_chain3: IDXGISwapChain3 = swap_chain1
            .cast()
            .map_err(|e| GpuError::from_hresult("cast IDXGISwapChain3", e))?;

        swap_chain2
            .SetMaximumFrameLatency(1)
            .map_err(|e| GpuError::from_hresult("SetMaximumFrameLatency(1)", e))?;

        let waitable_object = swap_chain2.GetFrameLatencyWaitableObject();
        if waitable_object.is_invalid() {
            return Err(GpuError::SwapChain("GetFrameLatencyWaitableObject returned null".into(), -1));
        }

        // DXGI transfers ownership of this kernel event to the caller.
        let latency = FrameLatency { event: OwnedHandle::from_raw_handle(waitable_object.0), ready: false };
        swap_chain3.SetColorSpace1(DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709)
            .map_err(|e| GpuError::from_hresult("SetColorSpace1 (sRGB)", e))?;

        let dxgi_base: IDXGISwapChain = swap_chain1
            .cast()
            .map_err(|e| GpuError::from_hresult("cast IDXGISwapChain", e))?;
        let panel_reference = AgileReference::new(panel_unk)
            .map_err(|e| GpuError::from_hresult("Create agile SwapChainPanel reference", e))?;
        panel.SetSwapChain(Some(&dxgi_base))
            .map_err(|e| GpuError::from_hresult("ISwapChainPanelNative::SetSwapChain", e))?;

        let mut presenter = Self {
            gpu,
            panel: panel_reference,
            panel_thread: thread::current().id(),
            swap_chain2,
            swap_chain3,
            latency,
            backbuffers: Vec::new(),
            rtvs: Vec::new(),
            frame_fence_values: [0; SWAP_CHAIN_BUFFER_COUNT as usize],
            width_px: w,
            height_px: h,
            dpi_scale_x: dpi_scale_x.max(0.5),
            dpi_scale_y: dpi_scale_y.max(0.5),
        };
        presenter.apply_dpi_transform(dpi_scale_x, dpi_scale_y)?;
        presenter.acquire_backbuffers()?;
        Ok(presenter)
    }

    pub fn width_px(&self) -> u32 {
        self.width_px
    }

    pub fn height_px(&self) -> u32 {
        self.height_px
    }

    pub fn dpi_scale(&self) -> (f32, f32) {
        (self.dpi_scale_x, self.dpi_scale_y)
    }

    fn apply_dpi_transform(&mut self, dpi_scale_x: f32, dpi_scale_y: f32) -> Result<(), GpuError> {
        let sx = dpi_scale_x.max(0.5);
        let sy = dpi_scale_y.max(0.5);
        let matrix = DXGI_MATRIX_3X2_F {
            _11: 1.0 / sx,
            _12: 0.0,
            _21: 0.0,
            _22: 1.0 / sy,
            _31: 0.0,
            _32: 0.0,
        };
        unsafe { self.swap_chain2.SetMatrixTransform(&matrix) }
            .map_err(|e| GpuError::from_hresult("SetMatrixTransform", e))?;
        self.dpi_scale_x = sx;
        self.dpi_scale_y = sy;
        Ok(())
    }

    fn release_backbuffers(&mut self) {
        self.backbuffers.clear();
        for slot in self.rtvs.drain(..) {
            self.gpu.free_rtv_slot(slot);
        }
    }

    fn acquire_backbuffers(&mut self) -> Result<(), GpuError> {
        self.release_backbuffers();
        let device = self.gpu.inner.lock().device.clone();
        for i in 0..SWAP_CHAIN_BUFFER_COUNT {
            let buffer: ID3D12Resource = unsafe { self.swap_chain3.GetBuffer(i) }
                .map_err(|e| GpuError::from_hresult("SwapChain::GetBuffer", e))?;
            let slot = self.gpu.alloc_rtv_slot()?;
            unsafe {
                device.CreateRenderTargetView(&buffer, None, slot.cpu);
            }
            self.backbuffers.push(buffer);
            self.rtvs.push(slot);
        }
        Ok(())
    }

    /// Synchronizes GPU fences, releases backbuffers, resizes swapchain, and updates inverse DPI scale.
    pub fn resize(
        &mut self,
        width_px: u32,
        height_px: u32,
        dpi_scale_x: f32,
        dpi_scale_y: f32,
    ) -> Result<(), GpuError> {
        let w = width_px.max(1);
        let h = height_px.max(1);
        if w == self.width_px && h == self.height_px {
            if (dpi_scale_x - self.dpi_scale_x).abs() > 1e-4
                || (dpi_scale_y - self.dpi_scale_y).abs() > 1e-4
            {
                self.apply_dpi_transform(dpi_scale_x, dpi_scale_y)?;
            }
            return Ok(());
        }

        self.gpu.sync()?;
        self.release_backbuffers();

        unsafe {
            self.swap_chain3.ResizeBuffers(
                SWAP_CHAIN_BUFFER_COUNT,
                w,
                h,
                DXGI_FORMAT_B8G8R8A8_UNORM,
                DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT,
            )
        }
        .map_err(|e| GpuError::from_hresult("SwapChain::ResizeBuffers", e))?;

        self.width_px = w;
        self.height_px = h;
        self.frame_fence_values = [0; SWAP_CHAIN_BUFFER_COUNT as usize];
        self.acquire_backbuffers()?;
        self.apply_dpi_transform(dpi_scale_x, dpi_scale_y)?;
        Ok(())
    }

    /// Poll on a composition tick before preparing the scene or consuming its dirty tiles.
    pub fn frame_ready(&mut self) -> Result<bool, GpuError> {
        if self.backbuffers.len() != SWAP_CHAIN_BUFFER_COUNT as usize {
            self.acquire_backbuffers()?;
        }
        if !self.latency.wait(0)? {
            return Ok(false);
        }
        let index = unsafe { self.swap_chain3.GetCurrentBackBufferIndex() } as usize;
        self.gpu.is_fence_complete(self.frame_fence_values[index])
    }

    /// Presents one frame on VBlank (`Present1(1, 0, ...)`) after waiting on the waitable latency object.
    pub fn present_frame(
        &mut self,
        pre_batch: Option<GpuBatch>,
        scene: &RenderScene<'_>,
    ) -> Result<(), GpuError> {
        if !self.latency.wait(100)? {
            return Err(GpuError::SwapChain("Frame latency wait timed out".into(), 0x887A000A_u32 as i32));
        }
        let idx = unsafe { self.swap_chain3.GetCurrentBackBufferIndex() } as usize;
        self.gpu
            .wait_for_fence_unlocked_check(self.frame_fence_values[idx])?;

        let new_fence = self.gpu.present_to_backbuffer(
            pre_batch,
            &self.backbuffers[idx],
            self.rtvs[idx].cpu,
            self.width_px,
            self.height_px,
            scene,
        )?;
        self.frame_fence_values[idx] = new_fence;

        let params = DXGI_PRESENT_PARAMETERS::default();
        let hr = unsafe { self.swap_chain3.Present1(1, DXGI_PRESENT(0), &params) };
        self.latency.ready = false;
        if hr.is_err() {
            return Err(GpuError::SwapChain("Present1(1, 0, ...) failed".into(), hr.0));
        }
        Ok(())
    }

    pub fn detach(self) {
        drop(self);
    }

    fn detach_in_place(&mut self) {
        let _ = self.gpu.sync();
        self.release_backbuffers();
        // WinUI requires SetSwapChain on the panel's UI thread. Other threads may
        // release the agile reference without touching an apartment-bound interface.
        if thread::current().id() == self.panel_thread {
            if let Ok(panel) = self.panel.resolve().and_then(|p| p.cast::<IWinUi3SwapChainPanelNative>()) {
                unsafe { let _ = panel.SetSwapChain(None); }
            }
        }
    }
}

impl Drop for SwapChainPresenter {
    fn drop(&mut self) {
        self.detach_in_place();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::System::Threading::{CreateEventW, SetEvent};

    #[test]
    fn busy_frame_can_retry_and_keep_its_latency_signal_until_present() {
        let event = unsafe { OwnedHandle::from_raw_handle(CreateEventW(None, false, false, None).unwrap().0) };
        let mut latency = FrameLatency { event, ready: false };
        assert!(!latency.wait(0).unwrap());
        unsafe { SetEvent(HANDLE(latency.event.as_raw_handle())).unwrap() };
        assert!(latency.wait(0).unwrap());
        // A pending backbuffer fence can defer this frame across several composition ticks.
        assert!(latency.wait(0).unwrap());
        latency.ready = false;
        assert!(!latency.wait(0).unwrap());
    }
}
