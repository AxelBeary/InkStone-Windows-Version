use std::collections::VecDeque;
use std::ptr::NonNull;

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT, DXGI_FORMAT_UNKNOWN};

use crate::GpuError;

#[inline]
pub const fn align_up(value: usize, align: usize) -> usize {
    (value + align - 1) & !(align - 1)
}

#[inline]
pub const fn align_up_u64(value: u64, align: u64) -> u64 {
    (value + align - 1) & !(align - 1)
}

pub struct UploadSlice {
    pub cpu_ptr: NonNull<u8>,
    pub gpu_va: u64,
    pub offset: usize,
    pub size: usize,
}

/// Persistent upload heap ring buffer for constant buffers, structured buffers, and texture staging.
pub struct UploadRingBuffer {
    pub resource: ID3D12Resource,
    mapped: NonNull<u8>,
    gpu_base: u64,
    capacity: usize,
    head: usize,
    tail: usize,
    full: bool,
    in_flight: VecDeque<(u64, usize)>,
}


// SAFETY: Map returns a stable address in the owned upload resource. Only exclusive
// methods write to it, and the submission mutex and fences protect each ring allocation.
unsafe impl Send for UploadRingBuffer {}

impl UploadRingBuffer {
    pub fn new(device: &ID3D12Device, capacity: usize) -> Result<Self, GpuError> {
        let resource = create_buffer_resource(
            device,
            capacity as u64,
            D3D12_HEAP_TYPE_UPLOAD,
            D3D12_RESOURCE_FLAG_NONE,
            D3D12_RESOURCE_STATE_GENERIC_READ,
        )?;
        let mut ptr = std::ptr::null_mut();
        unsafe { resource.Map(0, None, Some(&mut ptr)) }
            .map_err(|e| GpuError::from_hresult("Map upload ring buffer", e))?;
        let mapped = NonNull::new(ptr.cast::<u8>())
            .ok_or_else(|| GpuError::D3D12("Upload ring Map returned null".into(), -1))?;
        let gpu_base = unsafe { resource.GetGPUVirtualAddress() };
        Ok(Self {
            resource,
            mapped,
            gpu_base,
            capacity,
            head: 0,
            tail: 0,
            full: false,
            in_flight: VecDeque::new(),
        })
    }

    pub fn retire(&mut self, completed_fence: u64) {
        while let Some(&(fence, new_tail)) = self.in_flight.front() {
            if fence <= completed_fence {
                self.in_flight.pop_front();
                self.tail = new_tail;
                self.full = false;
            } else {
                break;
            }
        }
        if self.in_flight.is_empty() && self.head == self.tail && !self.full {
            self.head = 0;
            self.tail = 0;
        }
    }

    pub fn mark_submitted(&mut self, fence: u64) {
        if self.in_flight.back().is_some_and(|&(_, h)| h == self.head) {
            if let Some(last) = self.in_flight.back_mut() {
                last.0 = fence;
            }
        } else if self.head != self.tail || self.full {
            self.in_flight.push_back((fence, self.head));
        }
    }

    pub(crate) fn allocation_offset(&self, size: usize, align: usize) -> Option<usize> {
        let alloc_size = size.max(1);
        if alloc_size > self.capacity || self.full {
            return None;
        }
        let aligned_head = align_up(self.head, align);
        let offset = if self.head >= self.tail {
            if aligned_head + alloc_size <= self.capacity {
                aligned_head
            } else if alloc_size <= self.tail {
                0
            } else {
                return None;
            }
        } else if aligned_head + alloc_size <= self.tail {
            aligned_head
        } else {
            return None;
        };

        Some(offset)
    }

    pub fn alloc(&mut self, size: usize, align: usize) -> Option<UploadSlice> {
        let alloc_size = size.max(1);
        let offset = self.allocation_offset(alloc_size, align)?;
        self.head = (offset + alloc_size) % self.capacity;
        if self.head == self.tail {
            self.full = true;
        }

        let cpu_ptr = unsafe { NonNull::new_unchecked(self.mapped.as_ptr().add(offset)) };
        Some(UploadSlice {
            cpu_ptr,
            gpu_va: self.gpu_base + (offset as u64),
            offset,
            size: alloc_size,
        })
    }

    pub fn write_bytes(&mut self, bytes: &[u8], align: usize) -> Option<UploadSlice> {
        let slice = self.alloc(bytes.len(), align)?;
        if !bytes.is_empty() {
            unsafe {
                std::ptr::copy_nonoverlapping(bytes.as_ptr(), slice.cpu_ptr.as_ptr(), bytes.len());
            }
        }
        Some(slice)
    }

    pub fn write_pod<T: Copy>(&mut self, value: &T) -> Option<UploadSlice> {
        let bytes = unsafe {
            std::slice::from_raw_parts((value as *const T).cast::<u8>(), std::mem::size_of::<T>())
        };
        // D3D12 CBVs require 256-byte size & address alignment.
        let padded_len = align_up(bytes.len(), D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT as usize);
        let slice = self.alloc(padded_len, D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT as usize)?;
        unsafe {
            std::ptr::copy_nonoverlapping(bytes.as_ptr(), slice.cpu_ptr.as_ptr(), bytes.len());
            if padded_len > bytes.len() {
                std::ptr::write_bytes(slice.cpu_ptr.as_ptr().add(bytes.len()), 0, padded_len - bytes.len());
            }
        }
        Some(slice)
    }

    pub fn write_slice<T: Copy>(&mut self, values: &[T], align: usize) -> Option<UploadSlice> {
        let byte_len = std::mem::size_of_val(values);
        let slice = self.alloc(byte_len.max(16), align)?;
        if byte_len > 0 {
            unsafe {
                std::ptr::copy_nonoverlapping(
                    values.as_ptr().cast::<u8>(),
                    slice.cpu_ptr.as_ptr(),
                    byte_len,
                );
            }
        }
        Some(slice)
    }
}

impl Drop for UploadRingBuffer {
    fn drop(&mut self) {
        unsafe { self.resource.Unmap(0, None) };
    }
}

/// Reusable readback staging buffer for synchronous pixel/tile/image downloads.
pub struct ReadbackStaging {
    resource: Option<ID3D12Resource>,
    capacity: usize,
}


impl ReadbackStaging {
    pub fn new() -> Self {
        Self {
            resource: None,
            capacity: 0,
        }
    }

    pub fn ensure(&mut self, device: &ID3D12Device, required: usize) -> Result<ID3D12Resource, GpuError> {
        if let Some(ref res) = self.resource {
            if self.capacity >= required {
                return Ok(res.clone());
            }
        }
        let alloc_size = align_up(required.max(4 * 1024 * 1024), 65536);
        let res = create_buffer_resource(
            device,
            alloc_size as u64,
            D3D12_HEAP_TYPE_READBACK,
            D3D12_RESOURCE_FLAG_NONE,
            D3D12_RESOURCE_STATE_COPY_DEST,
        )?;
        self.capacity = alloc_size;
        self.resource = Some(res.clone());
        Ok(res)
    }
}

/// Persistent two-slot `1x1` RGBA8 readback staging buffer for low-latency eyedropper sampling.
/// Each slot is aligned to `D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT` (512 bytes) with a 256-byte row pitch,
/// avoiding per-sample heap allocation, `GetCopyableFootprints`, and kernel `Map`/`Unmap` overhead.
pub struct PixelReadbackStaging {
    pub resource: ID3D12Resource,
    mapped: NonNull<u8>,
}

// SAFETY: `mapped` points to the persistently mapped readback resource owned exclusively by `GpuInner`
// behind its submission mutex; slots are only read after their targeted copy fence completes.
unsafe impl Send for PixelReadbackStaging {}

impl PixelReadbackStaging {
    pub const SLOT_COUNT: usize = 2;
    pub const SLOT_STRIDE: u64 = D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT as u64; // 512 bytes
    pub const ROW_PITCH: u32 = D3D12_TEXTURE_DATA_PITCH_ALIGNMENT; // 256 bytes

    pub fn new(device: &ID3D12Device) -> Result<Self, GpuError> {
        let total_bytes = (Self::SLOT_COUNT as u64) * Self::SLOT_STRIDE;
        let resource = create_buffer_resource(
            device,
            total_bytes,
            D3D12_HEAP_TYPE_READBACK,
            D3D12_RESOURCE_FLAG_NONE,
            D3D12_RESOURCE_STATE_COPY_DEST,
        )?;
        let mut ptr = std::ptr::null_mut();
        unsafe { resource.Map(0, None, Some(&mut ptr)) }
            .map_err(|e| GpuError::from_hresult("Map persistent 1x1 readback staging", e))?;
        let mapped = NonNull::new(ptr.cast::<u8>())
            .ok_or_else(|| GpuError::D3D12("1x1 readback Map returned null".into(), -1))?;
        Ok(Self { resource, mapped })
    }

    #[inline]
    pub const fn placed_footprint(&self, slot: usize, format: DXGI_FORMAT) -> D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
            Offset: (slot as u64) * Self::SLOT_STRIDE,
            Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                Format: format,
                Width: 1,
                Height: 1,
                Depth: 1,
                RowPitch: Self::ROW_PITCH,
            },
        }
    }

    #[inline]
    pub fn read_rgba8(&self, slot: usize) -> [u8; 4] {
        debug_assert!(slot < Self::SLOT_COUNT);
        let offset = slot * (Self::SLOT_STRIDE as usize);
        let mut px = [0u8; 4];
        unsafe {
            std::ptr::copy_nonoverlapping(self.mapped.as_ptr().add(offset), px.as_mut_ptr(), 4);
        }
        px
    }
}

impl Drop for PixelReadbackStaging {
    fn drop(&mut self) {
        let empty_written = D3D12_RANGE { Begin: 0, End: 0 };
        unsafe { self.resource.Unmap(0, Some(&empty_written)) };
    }
}

pub fn create_buffer_resource(
    device: &ID3D12Device,
    byte_size: u64,
    heap_type: D3D12_HEAP_TYPE,
    flags: D3D12_RESOURCE_FLAGS,
    initial_state: D3D12_RESOURCE_STATES,
) -> Result<ID3D12Resource, GpuError> {
    let heap_props = D3D12_HEAP_PROPERTIES {
        Type: heap_type,
        CPUPageProperty: D3D12_CPU_PAGE_PROPERTY_UNKNOWN,
        MemoryPoolPreference: D3D12_MEMORY_POOL_UNKNOWN,
        CreationNodeMask: 1,
        VisibleNodeMask: 1,
    };
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
        Alignment: 0,
        Width: byte_size.max(256),
        Height: 1,
        DepthOrArraySize: 1,
        MipLevels: 1,
        Format: DXGI_FORMAT_UNKNOWN,
        SampleDesc: windows::Win32::Graphics::Dxgi::Common::DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
        Flags: flags,
    };
    let mut resource: Option<ID3D12Resource> = None;
    unsafe {
        device.CreateCommittedResource(
            &heap_props,
            D3D12_HEAP_FLAG_NONE,
            &desc,
            initial_state,
            None,
            &mut resource,
        )
    }
    .map_err(|e| GpuError::from_hresult("CreateCommittedResource (buffer)", e))?;
    resource.ok_or_else(|| GpuError::D3D12("CreateCommittedResource returned None".into(), -1))
}
