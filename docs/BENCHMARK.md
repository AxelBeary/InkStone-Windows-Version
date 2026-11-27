# InkStone Windows — Verification, G-Sync Audit & RTX 5070 Ti Benchmark Report

## 2026-11-28 Windows rerun

The Release executable selected the NVIDIA GeForce RTX 5070 Ti Laptop GPU (driver 621.14, 11.66 GiB dedicated, native typed UAV loads). The measurements below came from three consecutive benchmark processes on the shared Windows desktop. Each process used 8 warmup frames and 120 measured frames per tool. Each cell reports the range of the three individually calculated percentiles.

| Tool | Tip size | P50 (ms) | P95 (ms) | P99 (ms) |
| --- | ---: | ---: | ---: | ---: |
| 硬边圆 | 64 px | 0.31–0.42 | 1.12–1.18 | 1.37–18.06 |
| 喷枪 | 128 px | 0.35–0.40 | 0.82–0.88 | 1.56–1.97 |
| 19 号笔刷 | 19 px | 0.32–0.35 | 0.75–0.85 | 0.92–1.63 |
| 实感鬃毛 | 70 px | 0.34–0.36 | 0.73–0.78 | 1.12–1.17 |
| 石墨铅笔 | 10 px | 0.33–0.35 | 0.72–0.99 | 0.94–2.29 |
| 双轴涂抹 | 96 px | 0.38–0.41 | 1.02–1.55 | 1.53–2.49 |
| 大笔尖鬃毛 | 512 px | 0.38–0.45 | 1.38–2.29 | 2.90–3.78 |
| 大笔尖涂抹 | 512 px | 0.27–0.33 | 1.47–1.70 | 3.33–4.33 |

The timer starts before sampling the simulated pen and stops after the offscreen GPU fence. The 3000 × 4000 Display P3 document had 384 raster tiles, 192 composite cache tiles and a 2048 × 1800 SDR render target. The live canvas and benchmark now share visible-tile selection, preview composition and Display P3 to sRGB conversion. The historical Windows figures below predate that color conversion. The Mac figures come from the project’s M5 Max report.

The largest per-tool P95 was 2.29 ms. The hard-brush P99 reached 18.06 ms in the first process, 2.83 ms in the second and 1.37 ms in the third. These measurements cover CPU submission and GPU completion on a machine with concurrent development activity. Measuring pen-to-screen latency, physical G-Sync brightness changes and the causes of individual stalls requires input and display traces.

The full Release script also passed all 41 workspace tests and its 57 I/O, 64 GPU and 67 engine verification checks. It scanned 37 source files for the presentation contract. The 3000 × 4000 magic-wand measurements in that run were 32.55 ms contiguous and 31.69 ms non-contiguous.

New hardware regressions exercise partial smudge filter extents, exact matte pixels adjacent to a rotated canvas, and document-space versus SDR colors for both opaque and half-transparent pixels. The suite also exercises a small GPU upload/descriptor ring and a Windows latency event across busy composition ticks. The static G-Sync audit covers the synchronized present flags and backbuffer polling.

## Historical test environment

| Component | Observed Value |
| --- | --- |
| **GPU** | `NVIDIA GeForce RTX 5070 Ti Laptop GPU` (11.66 GiB dedicated VRAM, Driver `32.0.16.2114`) |
| **D3D12 Typed UAV Load** | `TypedUAVLoadAdditionalFormats = true` (`Rgba8Unorm`, `Rgba16Float`, `R16Float`, `Rgba32Float`), `usingPingPongFallback = false` |
| **CPU** | `AMD Ryzen AI 9 HX 370 w/ Radeon 890M` (12 cores / 24 logical processors) |
| **OS & Shader Compiler** | `Microsoft Windows NT 10.0.26300.0`, Windows 11 SDK `dxc.exe` `10.0.26100.0` (Shader Model 6.0, `-HV 2021 -O3 -WX`) |
| **Toolchains** | `rustc 1.94.1`, `.NET SDK 10.0.301` |

---

## 2. Historical RTX 5070 Ti and M5 Max benchmark

The methodology follows the [InkStone macOS benchmark](https://github.com/aaronderek/InkStone-macOS-version#性能基准与引擎架构).

- **Canvas**: `3000 × 4000`, Display P3, **2 full raster paint layers** (`384` active `256 × 256` tiles) + **paper ground** (`192` composited cache tiles).
- **Per-Frame Workload**: spectral mixing enabled (`pigment = true`, color `0xe9b843`), **2 simulated input samples/frame**, stroke/smudge compute kernels + dirty-tile compositing + **`2048 × 1800` `Bgra8Unorm` offscreen render** (`zoom = 0.212`, `offset = (194, 26)`, `dpi = 2.0`, zero per-frame CPU readback) + GPU fence synchronization.
- **Timing**: **8 warmup frames** + **120 timed frames** per tool; latencies sorted to `P50 = sorted[60]`, `P95 = sorted[113]`, `P99 = sorted[118]` via [`core/crates/inkstone-bench/src/benchmark.rs`](../core/crates/inkstone-bench/src/benchmark.rs).

| Tool | Tip Size | Windows RTX 5070 Ti P50 (ms) | Windows P95 (ms) | Windows P99 (ms) | macOS M5 Max P50 (ms) | macOS P95 (ms) | macOS P99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 硬边圆 (`Hard`) | 64 px | **0.34** | 1.02 | 1.43 | 0.31 | 0.53 | 0.75 |
| 喷枪 (`Air`) | 128 px | **0.35** | 0.81 | 4.99 | 0.27 | 0.45 | 0.71 |
| 19 号笔刷 (`Nineteen`) | 19 px | **0.33** | 0.76 | 1.05 | 0.26 | 0.42 | 0.69 |
| 实感鬃毛 (`Bristle`) | 70 px | **0.32** | 0.66 | 1.06 | 0.25 | 0.37 | 0.63 |
| 石墨铅笔 (`Pencil`) | 10 px | **0.30** | 0.68 | 0.77 | 0.21 | 0.31 | 0.39 |
| 双轴涂抹 (`Dual-Axis Smudge`) | 96 px | **0.33** | 0.98 | 1.22 | 0.25 | 0.37 | 0.45 |
| 大笔尖鬃毛 (`Big Bristle`) | 512 px | **0.39** | 1.77 | 2.87 | 0.27 | 0.49 | 0.60 |
| 大笔尖涂抹 (`Big Smudge`) | 512 px | **0.27** | 1.55 | 3.40 | 0.19 | 0.83 | 0.91 |

All 8 workloads stay far inside an 8.33 ms (120 Hz) and 4.17 ms (240 Hz) display frame budget at `P50` (`0.27–0.39 ms`) and `P95` (`0.66–1.77 ms`).

### Additional CPU Latency Check (`3000 × 4000` Magic Wand, Release)

Measured inside [`verify_engine.rs`](../core/crates/inkstone-bench/src/verify_engine.rs) against macOS's `< 80 ms` target (`AA on`, warmup + wall-clock):

- **Contiguous Magic Wand**: **31.02 ms** (`< 80 ms` target)
- **Non-Contiguous Magic Wand**: **30.15 ms** (`< 80 ms` target)

---

## 3. G-Sync / VRR Anti-Flicker Code Audit

Audited automatically across **37 source files** (`core/crates/inkstone-gpu/src/*`, `core/crates/inkstone-engine/src/engine/mod.rs`, `core/crates/inkstone-ffi/src/lib.rs`, `app/InkStone.App/**/*.cs`) by [`gsync_audit.rs`](../core/crates/inkstone-bench/src/gsync_audit.rs):

| Layer | Requirement | Status |
| --- | --- | --- |
| `inkstone-gpu` | Zero `ALLOW_TEARING` / `DXGI_PRESENT_ALLOW_TEARING` / `Present(0` / `Present1(0` | PASS (0 occurrences) |
| `InkStone.App` | Zero `ALLOW_TEARING` flags across C# presentation & interop | PASS (0 occurrences) |
| `inkstone-gpu` (`presenter.rs`) | `CreateSwapChainForComposition` with `DXGI_ALPHA_MODE_PREMULTIPLIED` | PASS |
| `inkstone-gpu` (`presenter.rs`) | `DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL` (`BufferCount = 3`) | PASS |
| `inkstone-gpu` (`presenter.rs`) | `DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT` + `SetMaximumFrameLatency(1)` | PASS |
| `inkstone-gpu` (`presenter.rs`) | `WaitForSingleObjectEx` on frame-latency waitable + `Present1(1, DXGI_PRESENT(0), ...)` | PASS |
| `inkstone-gpu` (`presenter.rs`) | Fence-synchronized `ResizeBuffers` (`sync()`) + inverse-DPI `SetMatrixTransform` | PASS |
| `inkstone-engine` (`engine/mod.rs`) | `resize_swap_chain` immediately calls `mark_canvas_dirty()` + `present_if_dirty()` | PASS |
| `inkstone-ffi` (`lib.rs`) | `inkstone_present_resize` & `inkstone_present_render_if_dirty` expose atomic dirty gate | PASS |
| `InkStone.App` (`CanvasControl`) | `CompositionTarget.Rendering` checks `IsPresentDirty()` before `RenderIfDirty()` (zero idle spin) | PASS |
| `InkStone.App` (`InkStoneSession`) | Clean `AttachPanel(...)` & `ResizePresenter(...)` wiring to `inkstone_present_*` | PASS |

---

## 4. Historical verification suite coverage

Executed via [`scripts/test.ps1`](../scripts/test.ps1) in both **Release** and **Debug** configurations:

### Workspace Cargo Tests (`33 / 33 passed`, Release & Debug)

- **`inkstone-io`** (`7/7`): `.inkstone` v1/v2/v3 compatibility, SHA-256 corruption rejection, solid-tile deduplication (`33` layers at `8192²`), layered streaming PSD import (nested groups, clipping, PackBits, `luni` UTF-16BE names, ICC Display P3), banded PNG/JPEG/TIFF/WebP/BMP export & import, brush presets & library stacks.
- **`inkstone-gpu`** (`6/6`): RTX 5070 Ti adapter & typed UAV load capability probe, shared sentinels, yellow+blue & red+blue spectral pigment mixing, all 5 brush tip kernels + pressure opacity ceiling, smudge/willow/mask/13-blend/merge/bounds/lift/warp/editSelection/gradient/thumbnail/scene render passes, native vs `force_pingpong` byte-for-byte parity, tile pool & null-panel safety.
- **`inkstone-engine`** (`11/11`): `ColorMath` (HSV/HSL/LAB/Hex + gamut), 11 factory presets, `StrokeSampler` 30 Hz vs 120 Hz + airbrush hold, sparse selection + D3D12 Free Transform, pigment mix + 30 Hz/120 Hz rendered pixel parity, pressure ceiling / alpha lock / eraser / cross-tile FP16 smudge, Willow + Bucket + Linear/Radial/Gradient-Map, 13 blend modes + layer masks + solo preview + Merge Down (`bakeMergeBackdrop`)/Group/Visible, GPU cover/thumbnails/all 11 brush previews + `.inkstone`/PNG/JPEG round-trip, 72-step LZFSE disk-spill `UndoArchive` + RAII cleanup.
- **`inkstone-ffi`** (`4/4`): ABI v1 version & null-pointer error safety, color math & JSON endpoints, full GPU engine stroke/layer/mask/clipboard/export FFI lifecycle, library stacks/presets/workspace persistence.
- **`inkstone-bench`** (`5/5` parity suites + CLI verification):
  - **`verify_io` (57 checks)**: `NativeStorageVerification`, `testPSDImport` fixture, `BrushCatalog` + `ProjectLibrary` stacks/search/lock/sort, banded `1133×537` Display P3 PNG/JPEG round-trip.
  - **`verify_gpu` (64 checks)**: hardware RTX 5070 Ti + typed UAV load check, spectral green/violet + no-white-halo (`0xffff00`+`0xff00ff`, `0x00ff00`+`0xff0000`), all 5 tips + pressure opacity ceiling + alpha lock + eraser, all 13 compositing blend modes (normal & atop) vs analytical formulas + `bakeMergeBackdrop`, smudge/willow/masks, `boundsK`/`lift`/`warp`/`editSelection`/`applyGradient`, thumbnails + `render_scene_to_rgba` + zero-readback `Bgra8Unorm` `render_scene_to_texture`, native vs `force_pingpong` byte-exact parity, pool trim & null presenter check.
  - **`verify_engine` (67 checks)**: ports `ColorMath`, `BrushOpacityVerification` (`[~8, ~32, ~128, 128]` vs `[~32, ~128, 128, 128]` + preview diff), 2H/Graphite/6B widths/alphas/tilt, all 5 brush families 30 Hz vs 120 Hz (`< 0.12` normalized mass), airbrush hold, anisotropic roundness/angle, charcoal grain ceiling & seed determinism, `19 号笔刷` single-dab obtuse triangle geometry & stroke buildup, engine spectral no-white-halo, cross-tile FP16 smudge + 4 pigment pairs (green/orange/violet/earth) + dither determinism + alpha lock, Willow `0.4px` cross-tile subpixel strips + grouped half-opacity erase preview/commit parity + bowtie even-odd unwind + all 6 `verifyWillowPigment` parity cases, full `LayerMaskVerification` lifecycle + `.inkstone` v3 persistence + paste/invert/solo preview, `SelectionStorageVerification` (`select_all`/`invert` 0-alloc + `3000×4000` AA Magic Wand `< 80 ms`), `SparseTransformVerification` (`8192²` dual-island `< 1 MiB` / `<= 8` affected tiles + cross-tile mirror parity), `UndoHistoryVerification` (72-step max cap, LZFSE cold spill, SHA-256 tamper resilience, low-budget fallback, RAII cleanup), `3000×4000` working-set dedup (`<= 4` tile textures for 192 positions), partial viewport cache, opacity drag backdrop parity, bucket & gradient tools.

---

## 5. Reproduction Commands

```powershell
# Full Release validation: all workspace unit/integration tests + inkstone-bench parity + G-Sync audit + RTX 5070 Ti benchmark
pwsh -NoProfile -File .\scripts\test.ps1 -Configuration Release

# Debug workspace tests + parity & G-Sync audit (skips benchmark)
pwsh -NoProfile -File .\scripts\test.ps1 -Configuration Debug -VerifyOnly

# Benchmark only (Release)
pwsh -NoProfile -File .\scripts\test.ps1 -Configuration Release -BenchOnly

# G-Sync Anti-Flicker static audit only
pwsh -NoProfile -File .\scripts\test.ps1 -AuditOnly
```
