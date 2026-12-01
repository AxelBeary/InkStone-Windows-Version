# InkStone for Windows — Architecture Specification

This document freezes the workspace structure, Direct3D 12 G-Sync-safe presentation contract, threading model, Rust crate boundaries, and C ABI rules for **InkStone Windows**.

---

## 1. Workspace Layout

```text
InkStone-Windows-Version/
├── installer/                        # Inno Setup installer wizard
├── docs/
│   └── ARCHITECTURE.md               # This architecture specification
├── scripts/
│   └── build.ps1                     # Unified UTF-8 pwsh build script (DXC + Cargo + dotnet)
├── core/
│   ├── Cargo.toml                    # Rust workspace manifest (resolver = "2", edition = "2021")
│   ├── shaders/                      # HLSL SM 6.0+ compute & render shaders + Spectral.hlsli
│   └── crates/
│       ├── inkstone-gpu/             # D3D12 device, tile pool, DXIL pipelines, SwapChainPresenter
│       ├── inkstone-io/              # .inkstone v1/v2/v3 (LZFSE), PSD import, image I/O, Library
│       ├── inkstone-engine/          # Painting engine, brushes, layers, masks, selections, undo
│       ├── inkstone-ffi/             # cdylib (inkstone_core.dll) + include/inkstone_core.h
│       └── inkstone-bench/           # Headless D3D12 performance benchmarks (P50/P95/P99)
└── app/
    ├── InkStone.sln                  # WinUI 3 solution (x64)
    └── InkStone.App/                 # net10.0-windows10.0.26100.0, WindowsAppSDK 2.2.0
        ├── Native/                   # P/Invoke bindings to inkstone_core.dll + COM interop
        ├── Models/                   # Observable ViewModels & state models
        ├── Controls/                 # CanvasControl, OverlayRenderer, ColorWheel, BrushPreview, GradientRamp
        ├── Views/                    # StudioView, BottomBar, FloatingPanelWindow, Gallery, Panels
        └── Assets/                   # App icons & theme resources
```

### Crate Dependency Graph (DAG)

```text
  inkstone-gpu          inkstone-io
  (D3D12 + HLSL)        (CPU I/O, LZFSE, PSD, Gallery)
        \                    /
         \                  /
          v                v
            inkstone-engine
            (Document, Brushes, Layers, Masks, Selections, Transform, Undo)
                /        \
               v          v
       inkstone-ffi    inkstone-bench
    (inkstone_core.dll) (RTX 5070 Ti bench)
```

`inkstone-gpu` and `inkstone-io` are independent leaf crates:
- `inkstone-io` operates purely on CPU tile payloads (`Solid(u32)` / `Arc<[u8]>` 256×256 RGBA8) so file I/O, PSD streaming, LZFSE compression, and unit tests run completely off the GPU/UI threads with zero D3D12 coupling.
- `inkstone-engine` bridges GPU tile handles (`inkstone-gpu`) and CPU serialization snapshots (`inkstone-io`).
- `inkstone-ffi` exports the flat C ABI defined in `core/crates/inkstone-ffi/include/inkstone_core.h` as `inkstone_core.dll`.

---

## 2. Direct3D 12 G-Sync / VRR-Safe Presentation Specification

InkStone uses synchronized, dirty-only presentation on Windows. The static audit below checks the swap-chain configuration. Physical flicker and variable-refresh behavior require display-side measurements.

### 2.1 SwapChain Creation (`IDXGIFactory4::CreateSwapChainForComposition`)

When `inkstone_present_attach_panel` receives WinUI 3's `SwapChainPanel` (`IUnknown*`):

1. Query `ISwapChainPanelNative` (`IID_ISwapChainPanelNative`) from the `SwapChainPanel` pointer.
2. Create the swap chain on the **Direct D3D12 command queue** (`D3D12_COMMAND_LIST_TYPE_DIRECT`) using `IDXGIFactory4::CreateSwapChainForComposition` with `DXGI_SWAP_CHAIN_DESC1`:
   - `Width = max(1, width_px)`, `Height = max(1, height_px)` (physical pixels)
   - `Format = DXGI_FORMAT_B8G8R8A8_UNORM`
   - `Stereo = FALSE`
   - `SampleDesc = { Count = 1, Quality = 0 }`
   - `BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT`
   - `BufferCount = 3` (triple buffered to absorb DWM latency spikes without stalling)
   - `Scaling = DXGI_SCALING_STRETCH`
   - `SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL`
   - `AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED`
   - `Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT`
3. Bind via `ISwapChainPanelNative::SetSwapChain(swap_chain)`.
4. Query `IDXGISwapChain2` / `IDXGISwapChain3`:
   - Call `SetMaximumFrameLatency(1)` to cap queued GPU frames at one.
   - Acquire `HANDLE waitable = GetFrameLatencyWaitableObject()`.
5. Apply inverse DPI scaling immediately via `IDXGISwapChain2::SetMatrixTransform`:
   ```c
   DXGI_MATRIX_3X2_F transform = {
       ._11 = 1.0f / dpi_scale_x, ._12 = 0.0f,
       ._21 = 0.0f,               ._22 = 1.0f / dpi_scale_y,
       ._31 = 0.0f,               ._32 = 0.0f
   };
   ```
   This guarantees 1:1 physical pixel presentation on 125% / 150% / 200% Windows HiDPI displays without DWM bilinear blur.

### 2.2 Strictly Forbidden Flags & Patterns

The following are **STRICTLY FORBIDDEN** anywhere in `inkstone-gpu` or `InkStone.App`:
- `DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING`
- `DXGI_PRESENT_ALLOW_TEARING`
- `Present(0, ...)` or `Present1(0, ...)`
- Uncapped background render threads or `while (running) { present(); }` spin loops
- Rendering when no canvas state, viewport, stroke, or marching-ants phase has changed

### 2.3 Dirty-Only Presentation Loop (`CompositionTarget.Rendering`)

1. The studio requests a `CompositionTarget.Rendering` callback when the canvas becomes dirty.
2. The callback checks the atomic `inkstone_present_is_dirty` flag, calls `inkstone_present_render_if_dirty` for pending work, and unsubscribes when the frame is clean.
3. Inside `inkstone_present_render_if_dirty`:
   - Atomically claim the current dirty flag. Poll the DXGI frame-latency event with a zero timeout and check the current backbuffer fence. If either is busy, mark the frame dirty for the next composition tick before preparing any tile commands.
   - Record visible dirty-tile compositing, transition the backbuffer to `RENDER_TARGET`, clear it with the opaque matte and draw the paper or checkerboard, visible tiles and selection edge. Transition to `PRESENT`.
   - Submit the command list and signal the per-frame fence.
   - Call `IDXGISwapChain1::Present1(1, 0, &DXGI_PRESENT_PARAMETERS{ DirtyRectsCount = 0, ... })`.
   - A concurrent dirty notification remains pending for the next tick.

### 2.4 Synchronized `ResizeBuffers` & DPI Updates

On `SwapChainPanel.SizeChanged` or `CompositionScaleChanged`:
1. Wait on the Direct queue GPU fence until all in-flight frames referencing backbuffers complete.
2. Release all `ID3D12Resource` backbuffer handles and descriptor references.
3. Call `ResizeBuffers(3, max(1, width_px), max(1, height_px), DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT)`.
4. Recreate RTV descriptors for all 3 backbuffers.
5. Re-apply `SetMatrixTransform` with `(1.0 / dpi_scale_x, 1.0 / dpi_scale_y)`.
6. Mark the resized canvas dirty and attempt a synchronized present immediately. A busy latency event or backbuffer defers it to the next composition tick.

### 2.5 Color Space Awareness

- Document color spaces supported: `sRGB` (`0`), `Display P3` (`1`), `Adobe RGB (1998)` (`2`).
- Document tile and export data use the document's premultiplied working RGB. For the SDR canvas, `displayTile` unpremultiplies the sampled color, decodes the source transfer curve, transforms Display P3 or Adobe RGB primaries into linear sRGB, clips to the display gamut and re-encodes to sRGB. It applies coverage before drawing over the checkerboard. Solo masks use their original grayscale values.
- The composition swap chain declares `DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709`. The offscreen viewport and benchmark use the same frame builder and display shader. [DXGI color spaces](https://learn.microsoft.com/en-us/windows/win32/api/dxgicommon/ne-dxgicommon-dxgi_color_space_type) · [RGB primaries and transfer curves](https://www.w3.org/TR/css-color-4/#predefined)

---

## 3. Direct3D 12 Compute & Shader Architecture (`inkstone-gpu`)

### 3.1 Adapter & Device Initialization
- Enumerate adapters via `IDXGIFactory6::EnumAdapterByGpuPreference(DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE)` and choose the first hardware adapter supporting feature level 12.0. The verification run identified the selected adapter by its DXGI device description.
- Create `ID3D12Device` at `D3D_FEATURE_LEVEL_12_0` (falling back cleanly if needed).
- Query `D3D12_FEATURE_DATA_D3D12_OPTIONS::TypedUAVLoadAdditionalFormats`:
  - When supported (true on RTX 5070 Ti), `RWTexture2D<float4>` on `R8G8B8A8_UNORM` and `R16G16B16A16_FLOAT` supports direct typed UAV loads.
  - Provide an automatic SRV + UAV ping-pong fallback path if running on hardware/WARP without typed UAV loads.

### 3.2 Tile Format & Memory Pool
- Tile geometry: `TILE_SIDE = 256`, `TILE_BYTES = 256 * 256 * 4 = 262,144` bytes (256 KiB).
- Formats:
  - Layer & mask & composite cache tiles: `DXGI_FORMAT_R8G8B8A8_UNORM` (premultiplied RGBA)
  - Stroke coverage accumulation: `DXGI_FORMAT_R16_FLOAT`
  - FP16 smudge working tiles, scratch & reduced/filtered smudge buffers: `DXGI_FORMAT_R16G16B16A16_FLOAT`
  - Selection masks & Willow per-tile coverage: `DXGI_FORMAT_R8_UNORM`
  - Thumbnail accumulation & 1024-entry gradient LUT: `DXGI_FORMAT_R32G32B32A32_FLOAT`
- Copy-on-Write (`Arc<GpuTile>`): untouched layers, duplicated layers, solid-filled layers, and undo snapshots share immutable `Arc<GpuTile>` handles; only mutated tiles are cloned via `CopyTextureRegion`.
- Dedicated upload & readback ring buffers (staging heap `D3D12_HEAP_TYPE_UPLOAD` / `D3D12_HEAP_TYPE_READBACK`) for tile upload, eyedropper 1×1 readback, thumbnail readback, and banded export.

### 3.3 Offline HLSL Shader Compilation (`dxc.exe`)
- All shaders live in `core/shaders/`:
  - `spectral.hlsli` (+ `Spectral-LICENSE.txt`): 38-band reflectance/Kubelka–Munk pigment tables, `weights`, `pigment`, `smudgePigments` with violet & earth-tone corrections.
  - 21 compute kernels (`cs_6_0` / `cs_6_6`): `fillTex`, `paint`, `paintWillow`, `smudge`, `reduceSmudgeColor`, `filterSmudgeColor`, `loadSmudgeTile`, `resolveSmudgeTile`, `applyLayerMask`, `invertLayerMask`, `pasteLayerMask`, `composite`, `bakeMergeBackdrop`, `thumbnailGround`, `thumbnailTile`, `thumbnailResolve`, `boundsK`, `lift`, `warp`, `editSelection`, `applyGradient`.
  - 3 render shaders (`vs_6_0`/`ps_6_0` or `6_6`): `canvasQuad`, `displayTile`, `selectionEdge`.
- `inkstone-gpu/build.rs` locates `dxc.exe` (via `INKSTONE_DXC` env var or Windows SDK `10.0.26100.0\x64\dxc.exe`), compiles all entrypoints to `.dxil` in `OUT_DIR`, and embeds them with `include_bytes!`.

---

## 4. Threading & Concurrency Model

| Thread / Pool | Responsibility | Blocking / Sync Rules |
|---|---|---|
| **WinUI 3 UI Thread (STA)** | Pointer/Pen events (`GetIntermediatePoints`), keyboard shortcuts, XAML controls, `CompositionTarget.Rendering` dirty check & present, SwapChainPanel attach/resize | Never run LZFSE compression, PSD decode, PNG/JPEG encode, or full-canvas Magic Wand flood-fill synchronously on UI thread if avoidable; keep stroke ingestion < 1 ms |
| **Rust Engine Core** | Document state, `StrokeSampler`, layer tree, dirty-tile tracking, command list recording & submission | Guarded safely behind engine lock; GPU work executes asynchronously on D3D12 queue; readbacks wait only on targeted fence |
| **Background Worker Pool** | Async `.inkstone` snapshot save, UndoArchive disk spill (192 MiB hot RAM budget, 1 GiB temp disk budget in `%TEMP%\InkStoneUndo\`), banded export, streaming PSD import, Magic Wand CPU flood-fill, GPU brush preview & layer thumbnail jobs | Operates on immutable CoW snapshots (`Arc<GpuTile>` / CPU tile copies); atomic temp-file + `MoveFileExW`/`std::fs::rename` replacement |

---

### Pen input modes

`CanvasControl.PenInput.cs` owns the lifetime of the two receivers. The default receiver in `Controls/Input/WinUiPenInput.cs` reads WinUI events on its dispatcher. The compatibility receiver in `Controls/Input/NativePenSurface*.cs` owns its Win32 window, pointer history and touch handling. The coordinator drains the old WinUI dispatcher before creating the native window and destroys that window before restoring WinUI. Only the active receiver can start a pen stroke.

Both receivers deliver samples to the same brush tools, document and D3D12 presenter. A mode switch keeps the same undo and redo stacks. Both normal and compatibility modes enable the background undo archiver in `engine/background_undo.rs` by default (using the synchronous drain fallback only under memory pressure, worker failure, or teardown). Disabling pen compatibility leaves background undo archiving enabled. Polling a disabled worker leaves the policy unchanged.

`StudioView.NativePen.cs` creates the UI bindings only when compatibility is enabled. The docked editor and detached panels share those bindings, and each window owns a `NativeUiPenSurface` for its own contacts. `NativeUiPenActions` uses XAML geometry and invokes control actions directly. Control-specific adapters live in `*.NativePen.cs` and share action methods with the routed handlers. If Windows omits the device type during hit testing and delivers a mouse contact to the compatibility window, the window handles that contact using the same control actions. Text editing and unsupported targets fall through. Closing a panel destroys its native input window. Disabling compatibility destroys all native input windows and releases the UI bindings.

`scripts/test.ps1 -VerifyOnly` checks receiver dependencies and runs the engine history tests. On an interactive Windows desktop, run `scripts/test-pen-modes.ps1 -ExePath <InkStone.App.exe>` to check native window ownership, color and inspector input, and undo across mode switches. `-HitTestOnly` checks window ownership and hit testing without creating a synthetic pen device.

## 5. Native Storage & Persistence (`inkstone-io`)

- **`.inkstone` v1 / v2 / v3** binary parity with macOS `NativePaintingFile.swift`:
  - Headers: `INKSTONE01\n` (v1), `INKSTONE02\n` (v2), `INKSTONE03\n` (v3 with layer masks)
  - Little-endian `u32` manifest length + UTF-8 JSON manifest (`maxManifestBytes = 8 MiB`) + `u32` record count + tile records
  - Real **LZFSE** compression/decompression, 32-byte SHA-256 checksums, solid tile code `0` (+ 4-byte RGBA), back-reference bit `1 << 31`, `maxUniqueTiles = 32,768`, reusable payload cache on overwrite, atomic save
- **User Data Root**: `%LOCALAPPDATA%\InkStone\`
  - `Library/library.json` (Gallery index, sort order, projects, stacks)
  - `Library/Projects/<uuid>.inkstone` (+ `<uuid>.pending` crash-recovery receipts)
  - `Library/Thumbnails/<uuid>.png` (512px GPU cover)
  - `custom_brushes.json` (user brush presets)
  - `workspace_state.json` (active brush, per-brush edits, eraser settings, fg/bg/recent colors, sidebar width/split/visibility, expanded folders, floating panel rects)

---

## 6. C ABI Contract Rules (`inkstone_core.h`)

1. **Flat C99 ABI**: Opaque handles (`InkEngine*`, `InkLibrary*`), POD `#[repr(C)]` structs, `InkStatus` (`int32_t`) return codes.
2. **Blittable Booleans (`InkBool = uint8_t`)**: Struct fields and parameters use `InkBool` (`0` = false, `1` = true) instead of C99 `bool` to eliminate C# `[StructLayout(LayoutKind.Sequential)]` 4-byte `BOOL` mismatch bugs.
3. **UUID Byte Order**: `InkUuid { uint8_t bytes[16]; }` is always RFC 4122 big-endian (`uuid::Uuid::as_bytes()` in Rust; `guid.ToByteArray(bigEndian: true)` / `new Guid(span, bigEndian: true)` in .NET 10).
4. **Panic Safety**: Every `extern "C"` entrypoint in `inkstone-ffi` wraps execution in `std::panic::catch_unwind`, storing formatted error text in thread-local storage (`inkstone_last_error()`) and returning `INK_ERR_PANIC` on unwind.
5. **Memory Ownership**: Any `char*` or `InkByteBuffer` / `InkImageBuffer` returned via out-parameter is freed by the caller using `inkstone_string_free`, `inkstone_bytes_free`, or `inkstone_image_buffer_free`.

---

## 7. Shared Rust Crate Interfaces

- **`inkstone-gpu`**:
  - `GpuContext`: device, direct queue, swapchain presenter, shader pipelines, tile allocator (`TileHandle`), staging upload/readback, compute & render encoders.
  - `SwapChainPresenter`: `attach_swap_chain_panel`, `detach`, `resize`, `begin_frame`, `present_vblank_dirty_only`.
- **`inkstone-io`**:
  - `native_format`: `read_inkstone`, `write_inkstone` (v1/v2/v3 with LZFSE + SHA-256 dedup).
  - `psd`: streaming layered PSD importer.
  - `image_io`: banded PNG/JPEG/TIFF/BMP/WebP import & export.
  - `library`: `ProjectLibrary`, `BrushPresetStore`, `WorkspaceState`, `CanvasPreset` templates.
- **`inkstone-engine`**:
  - `Engine`: holds `GpuContext`, `Painting` (layers, masks, CoW tiles), `Selection`, `StrokeSampler`, `WillowStroke`, `FloatingTransform`, `UndoHistory`, `BrushSettings`, `EraserSettings`, `Viewport`, notifications queue.
  - `color`: `InkColor`, HSV/HSL/LAB conversions, factory color palettes.
  - `brush`: 11 factory presets (`BrushCatalog`), `BrushProfile`, GPU stroke preview generator.
- **`inkstone-ffi`**:
  - Thin, panic-safe C ABI wrapper over `inkstone-engine`, `inkstone-gpu`, and `inkstone-io` compiling to `inkstone_core.dll`.
