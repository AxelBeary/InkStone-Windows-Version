use std::collections::VecDeque;

use windows::Win32::Graphics::Direct3D12::*;

use crate::GpuError;

#[derive(Debug, Clone, Copy)]
pub struct CpuSlot {
    pub index: u32,
    pub cpu: D3D12_CPU_DESCRIPTOR_HANDLE,
}

/// Growing paged CPU-only descriptor heap with free-list recycling.
pub struct CpuDescriptorArena {
    device: ID3D12Device,
    heap_type: D3D12_DESCRIPTOR_HEAP_TYPE,
    descriptor_size: u32,
    page_capacity: u32,
    pages: Vec<ID3D12DescriptorHeap>,
    next_index: u32,
    free_list: Vec<u32>,
}

unsafe impl Send for CpuDescriptorArena {}
unsafe impl Sync for CpuDescriptorArena {}

impl CpuDescriptorArena {
    pub fn new(
        device: ID3D12Device,
        heap_type: D3D12_DESCRIPTOR_HEAP_TYPE,
        page_capacity: u32,
    ) -> Result<Self, GpuError> {
        let descriptor_size = unsafe { device.GetDescriptorHandleIncrementSize(heap_type) };
        let mut arena = Self {
            device,
            heap_type,
            descriptor_size,
            page_capacity,
            pages: Vec::new(),
            next_index: 0,
            free_list: Vec::new(),
        };
        arena.grow()?;
        Ok(arena)
    }

    fn grow(&mut self) -> Result<(), GpuError> {
        let desc = D3D12_DESCRIPTOR_HEAP_DESC {
            Type: self.heap_type,
            NumDescriptors: self.page_capacity,
            Flags: D3D12_DESCRIPTOR_HEAP_FLAG_NONE,
            NodeMask: 0,
        };
        let heap: ID3D12DescriptorHeap = unsafe { self.device.CreateDescriptorHeap(&desc) }
            .map_err(|e| GpuError::from_hresult("CreateDescriptorHeap (CPU)", e))?;
        self.pages.push(heap);
        Ok(())
    }

    fn handle_for(&self, global_index: u32) -> D3D12_CPU_DESCRIPTOR_HANDLE {
        let page_idx = (global_index / self.page_capacity) as usize;
        let local_idx = global_index % self.page_capacity;
        let base = unsafe { self.pages[page_idx].GetCPUDescriptorHandleForHeapStart() };
        D3D12_CPU_DESCRIPTOR_HANDLE {
            ptr: base.ptr + (local_idx as usize) * (self.descriptor_size as usize),
        }
    }

    pub fn alloc(&mut self) -> Result<CpuSlot, GpuError> {
        if let Some(index) = self.free_list.pop() {
            return Ok(CpuSlot {
                index,
                cpu: self.handle_for(index),
            });
        }
        let total_capacity = (self.pages.len() as u32) * self.page_capacity;
        if self.next_index >= total_capacity {
            self.grow()?;
        }
        let index = self.next_index;
        self.next_index += 1;
        Ok(CpuSlot {
            index,
            cpu: self.handle_for(index),
        })
    }

    pub fn free(&mut self, slot: CpuSlot) {
        self.free_list.push(slot.index);
    }
}

/// Shader-visible CBV/SRV/UAV ring descriptor heap for GPU command execution.
pub struct ShaderVisibleRingHeap {
    pub heap: ID3D12DescriptorHeap,
    descriptor_size: u32,
    capacity: u32,
    cpu_start: D3D12_CPU_DESCRIPTOR_HANDLE,
    gpu_start: D3D12_GPU_DESCRIPTOR_HANDLE,
    head: u32,
    tail: u32,
    full: bool,
    in_flight: VecDeque<(u64, u32)>,
}

unsafe impl Send for ShaderVisibleRingHeap {}
unsafe impl Sync for ShaderVisibleRingHeap {}

impl ShaderVisibleRingHeap {
    pub fn new(device: &ID3D12Device, capacity: u32) -> Result<Self, GpuError> {
        let desc = D3D12_DESCRIPTOR_HEAP_DESC {
            Type: D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
            NumDescriptors: capacity,
            Flags: D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
            NodeMask: 0,
        };
        let heap: ID3D12DescriptorHeap = unsafe { device.CreateDescriptorHeap(&desc) }
            .map_err(|e| GpuError::from_hresult("CreateDescriptorHeap (GPU ring)", e))?;
        let descriptor_size =
            unsafe { device.GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV) };
        let cpu_start = unsafe { heap.GetCPUDescriptorHandleForHeapStart() };
        let gpu_start = unsafe { heap.GetGPUDescriptorHandleForHeapStart() };
        Ok(Self {
            heap,
            descriptor_size,
            capacity,
            cpu_start,
            gpu_start,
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

    pub(crate) fn allocation_start(&self, count: u32) -> Option<u32> {
        if count == 0 || count > self.capacity || self.full {
            return None;
        }
        let start = if self.head >= self.tail {
            if self.head + count <= self.capacity {
                self.head
            } else if count <= self.tail {
                0
            } else {
                return None;
            }
        } else if self.head + count <= self.tail {
            self.head
        } else {
            return None;
        };

        Some(start)
    }

    pub fn alloc_contiguous(
        &mut self,
        count: u32,
    ) -> Option<(D3D12_CPU_DESCRIPTOR_HANDLE, D3D12_GPU_DESCRIPTOR_HANDLE)> {
        let start = self.allocation_start(count)?;
        self.head = (start + count) % self.capacity;
        if self.head == self.tail {
            self.full = true;
        }
        let byte_offset = (start as usize) * (self.descriptor_size as usize);
        Some((
            D3D12_CPU_DESCRIPTOR_HANDLE {
                ptr: self.cpu_start.ptr + byte_offset,
            },
            D3D12_GPU_DESCRIPTOR_HANDLE {
                ptr: self.gpu_start.ptr + (byte_offset as u64),
            },
        ))
    }

    pub fn cpu_at(&self, base: D3D12_CPU_DESCRIPTOR_HANDLE, slot: u32) -> D3D12_CPU_DESCRIPTOR_HANDLE {
        D3D12_CPU_DESCRIPTOR_HANDLE {
            ptr: base.ptr + (slot as usize) * (self.descriptor_size as usize),
        }
    }
}
