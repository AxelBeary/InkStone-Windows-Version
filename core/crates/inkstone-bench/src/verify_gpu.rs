//! Direct3D 12 compute & render parity verification suite for `inkstone-gpu`.
//!
//! Covers RTX 5070 Ti adapter selection & typed UAV capabilities, all 21 compute kernels,
//! both canvas render passes (`displayTile`, `selectionEdge`),
//! all 13 compositing blend modes vs analytical formulas, spectral pigment mix &
//! zero-white-halo checks, pressure opacity ceilings, and ping-pong fallback parity.

use std::sync::Arc;

use inkstone_gpu::{
    BoundsQueryEntry, DabGpu, GpuContext, GpuOptions, PaintParamsGpu, RegionGpu, RenderScene,
    RenderSelection, RenderTile, SwapChainPresenter, TextureFormat, ThumbDrawQuad, ViewportParams,
    WarpParamsGpu, TILE_BYTES, TILE_SIDE,
};

fn unpremul_min_channel(px: [u8; 4]) -> u8 {
    let a = px[3] as f32 / 255.0;
    if a <= 0.0 {
        return 255;
    }
    let r = (px[0] as f32 / a).clamp(0.0, 255.0).round() as u8;
    let g = (px[1] as f32 / a).clamp(0.0, 255.0).round() as u8;
    let b = (px[2] as f32 / a).clamp(0.0, 255.0).round() as u8;
    r.min(g).min(b)
}

fn analytical_blend_rgb(d: [f32; 3], s: [f32; 3], mode: u32) -> [f32; 3] {
    let mut out = [0.0f32; 3];
    for c in 0..3 {
        let dc = d[c];
        let sc = s[c];
        out[c] = match mode {
            1 => dc * sc,
            2 => dc + sc - dc * sc,
            3 => {
                if dc > 0.5 {
                    1.0 - 2.0 * (1.0 - dc) * (1.0 - sc)
                } else {
                    2.0 * dc * sc
                }
            }
            4 => {
                let g = if dc > 0.25 {
                    dc.max(0.0).sqrt()
                } else {
                    ((16.0 * dc - 12.0) * dc + 4.0) * dc
                };
                if sc > 0.5 {
                    dc + (2.0 * sc - 1.0) * (g - dc)
                } else {
                    dc - (1.0 - 2.0 * sc) * dc * (1.0 - dc)
                }
            }
            5 => {
                if sc > 0.5 {
                    1.0 - 2.0 * (1.0 - dc) * (1.0 - sc)
                } else {
                    2.0 * dc * sc
                }
            }
            6 => dc.min(sc),
            7 => dc.max(sc),
            8 => {
                if dc == 0.0 {
                    0.0
                } else {
                    1.0f32.min(dc / (1.0 - sc).max(1e-5))
                }
            }
            9 => {
                if dc == 1.0 {
                    1.0
                } else {
                    1.0 - 1.0f32.min((1.0 - dc) / sc.max(1e-5))
                }
            }
            10 => (dc - sc).abs(),
            11 => dc + sc - 2.0 * dc * sc,
            12 => 1.0f32.min(dc + sc),
            _ => sc,
        };
    }
    out
}

fn analytical_composite(d: [f32; 4], s_in: [f32; 4], opacity: f32, mode: u32, atop: bool) -> [u8; 4] {
    let s = [
        s_in[0] * opacity,
        s_in[1] * opacity,
        s_in[2] * opacity,
        s_in[3] * opacity,
    ];
    if s[3] <= 0.0 {
        return d.map(|v| (v.clamp(0.0, 1.0) * 255.0).round() as u8);
    }
    let da = d[3];
    let sa = s[3];
    let d_u = [
        d[0] / da.max(1e-5),
        d[1] / da.max(1e-5),
        d[2] / da.max(1e-5),
    ];
    let s_u = [
        s[0] / sa.max(1e-5),
        s[1] / sa.max(1e-5),
        s[2] / sa.max(1e-5),
    ];
    let b = analytical_blend_rgb(d_u, s_u, mode);
    let out = if atop {
        [
            d[0] * (1.0 - sa) + b[0] * (da * sa),
            d[1] * (1.0 - sa) + b[1] * (da * sa),
            d[2] * (1.0 - sa) + b[2] * (da * sa),
            da,
        ]
    } else {
        [
            (1.0 - sa) * d[0] + (1.0 - da) * s[0] + b[0] * (sa * da),
            (1.0 - sa) * d[1] + (1.0 - da) * s[1] + b[1] * (sa * da),
            (1.0 - sa) * d[2] + (1.0 - da) * s[2] + b[2] * (sa * da),
            sa + da * (1.0 - sa),
        ]
    };
    out.map(|v| (v.clamp(0.0, 1.0) * 255.0).round() as u8)
}

pub fn run_gpu_verifications() -> Result<usize, String> {
    let mut checks = 0usize;

    // 1. Hardware adapter selection & sentinels
    let ctx = GpuContext::new().map_err(|e| format!("GpuContext::new failed: {e}"))?;
    let info = ctx.info();
    if info.adapter_name.is_empty() {
        return Err("Empty D3D12 adapter name".into());
    }
    if info.dedicated_video_memory == 0 {
        return Err(format!("Expected discrete VRAM > 0 on {}", info.adapter_name));
    }
    if !info.typed_uav_load_additional_formats || info.using_pingpong_fallback {
        return Err(format!(
            "Expected typed UAV load support on {}, info={}",
            info.adapter_name,
            info.to_json()
        ));
    }
    checks += 1;

    if ctx.read_pixel_rgba8(ctx.empty_tile(), 10, 10).map_err(|e| e.to_string())? != [0, 0, 0, 0] {
        return Err("empty_tile mismatch".into());
    }
    if ctx.read_pixel_rgba8(ctx.black_tile(), 10, 10).map_err(|e| e.to_string())? != [0, 0, 0, 255] {
        return Err("black_tile mismatch".into());
    }
    if ctx.read_pixel_rgba8(ctx.paper_tile(), 10, 10).map_err(|e| e.to_string())? != [255, 255, 255, 255] {
        return Err("paper_tile mismatch".into());
    }
    if ctx.read_texture_bytes(ctx.full_mask()).map_err(|e| e.to_string())? != vec![255] {
        return Err("full_mask mismatch".into());
    }
    checks += 4;

    // 2. Spectral pigment mix & no-white-halo checks
    let orig = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let dst = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let cov = ctx
        .create_texture(TILE_SIDE, TILE_SIDE, TextureFormat::R16Float, false)
        .map_err(|e| e.to_string())?;

    let center_dab = DabGpu {
        shape: [128.0, 128.0, 32.0, 1.0],
        dynamics: [0.0, 1.0, 0.55, 1.0],
        grain_phase: 0,
        bristle_travel: 0.0,
        bristle_direction: 0.0,
        _pad: 0,
    };
    let region_center = RegionGpu {
        area: [64, 64, 128, 128],
        origin: [0, 0, 0, 0],
    };

    // Yellow + Blue -> Green (spectral)
    {
        let mut b = ctx.begin_batch();
        b.fill_texture(&orig, [1.0, 1.0, 0.0, 1.0]);
        b.copy_texture(&orig, &dst);
        b.fill_texture(&cov, [0.0; 4]);
        b.paint(
            &dst,
            &orig,
            &cov,
            None,
            [0, 0, 255, 0],
            region_center,
            PaintParamsGpu {
                color: [0.0, 0.0, 1.0, 1.0],
                controls: [1.0, 0.0, 1.0, 0.0],
                flags: [0, 1, 0, PaintParamsGpu::flags_bits(false, false, true, false)],
                grain: [0.0; 4],
            },
            vec![center_dab],
        );
        b.submit_and_wait().map_err(|e| e.to_string())?;
        let px = ctx.read_pixel_rgba8(&dst, 128, 128).map_err(|e| e.to_string())?;
        if !(px[1] > px[0] && px[1] > px[2]) {
            return Err(format!("Yellow+Blue spectral mix expected green, got {px:?}"));
        }
        checks += 1;
    }

    // Red + Blue -> Violet (spectral)
    {
        let mut b = ctx.begin_batch();
        b.fill_texture(&orig, [1.0, 0.0, 0.0, 1.0]);
        b.copy_texture(&orig, &dst);
        b.fill_texture(&cov, [0.0; 4]);
        b.paint(
            &dst,
            &orig,
            &cov,
            None,
            [0, 0, 255, 0],
            region_center,
            PaintParamsGpu {
                color: [0.0, 0.0, 1.0, 1.0],
                controls: [1.0, 0.0, 1.0, 0.0],
                flags: [0, 1, 0, PaintParamsGpu::flags_bits(false, false, true, false)],
                grain: [0.0; 4],
            },
            vec![center_dab],
        );
        b.submit_and_wait().map_err(|e| e.to_string())?;
        let px = ctx.read_pixel_rgba8(&dst, 128, 128).map_err(|e| e.to_string())?;
        if !(px[0] > px[1] && px[2] > px[1]) {
            return Err(format!("Red+Blue spectral mix expected violet, got {px:?}"));
        }
        checks += 1;
    }

    // Spectral no-white-halo: 0xffff00 + 0xff00ff, and 0x00ff00 + 0xff0000
    for (c1, c2, label) in [
        ([1.0, 1.0, 0.0, 1.0], [1.0, 0.0, 1.0, 1.0], "yellow+magenta"),
        ([0.0, 1.0, 0.0, 1.0], [1.0, 0.0, 0.0, 1.0], "green+red"),
    ] {
        for &opacity in &[0.1f32, 0.25, 0.5, 0.8] {
            let mut b1 = ctx.begin_batch();
            b1.fill_texture(&orig, [0.0; 4]);
            b1.copy_texture(&orig, &dst);
            b1.fill_texture(&cov, [0.0; 4]);
            b1.paint(
                &dst,
                &orig,
                &cov,
                None,
                [0, 0, 255, 0],
                region_center,
                PaintParamsGpu {
                    color: c1,
                    controls: [1.0, 0.0, 1.0, 0.0],
                    flags: [0, 1, 0, PaintParamsGpu::flags_bits(false, false, true, false)],
                    grain: [0.0; 4],
                },
                vec![DabGpu {
                    shape: [120.0, 128.0, 28.0, opacity],
                    dynamics: [0.0, 1.0, 1.0, 1.0],
                    ..Default::default()
                }],
            );
            b1.submit_and_wait().map_err(|e| e.to_string())?;

            let mut b2 = ctx.begin_batch();
            b2.copy_texture(&dst, &orig);
            b2.fill_texture(&cov, [0.0; 4]);
            b2.paint(
                &dst,
                &orig,
                &cov,
                None,
                [0, 0, 255, 0],
                region_center,
                PaintParamsGpu {
                    color: c2,
                    controls: [1.0, 0.0, 1.0, 0.0],
                    flags: [0, 1, 0, PaintParamsGpu::flags_bits(false, false, true, false)],
                    grain: [0.0; 4],
                },
                vec![DabGpu {
                    shape: [136.0, 128.0, 28.0, opacity],
                    dynamics: [0.0, 1.0, 1.0, 1.0],
                    ..Default::default()
                }],
            );
            b2.submit_and_wait().map_err(|e| e.to_string())?;

            let overlap = ctx.read_pixel_rgba8(&dst, 128, 128).map_err(|e| e.to_string())?;
            let min_c = unpremul_min_channel(overlap);
            if min_c > 8 {
                return Err(format!(
                    "White halo detected for {label} @ opacity {opacity}: px={overlap:?}, unpremul_min={min_c}"
                ));
            }
            checks += 1;
        }
    }

    // 3. All 5 brush tips + pressure opacity ceiling + alpha lock + erase
    for tip_shape in 0..=4u32 {
        let mut b = ctx.begin_batch();
        b.fill_texture(&orig, [0.0; 4]);
        b.copy_texture(&orig, &dst);
        b.fill_texture(&cov, [0.0; 4]);
        let dab = DabGpu {
            shape: [128.0, 128.0, 24.0, 0.4],
            dynamics: [0.3, 0.65, 0.9, 0.85],
            grain_phase: 0x1234_5678,
            bristle_travel: 1.2,
            bristle_direction: 0.3,
            _pad: 0,
        };
        b.paint(
            &dst,
            &orig,
            &cov,
            None,
            [0, 0, 255, 0],
            region_center,
            PaintParamsGpu {
                color: [0.2, 0.6, 0.9, 1.0],
                controls: [1.0, 0.0, 0.85, 0.0],
                flags: [tip_shape, 4, 0, PaintParamsGpu::flags_bits(false, false, false, true)],
                grain: [0.94, 1.0, 0.0, 0.0],
            },
            vec![dab; 4],
        );
        b.submit_and_wait().map_err(|e| e.to_string())?;
        let px = ctx.read_pixel_rgba8(&dst, 128, 128).map_err(|e| e.to_string())?;
        if px[3] <= 20 || px[3] > 105 {
            return Err(format!(
                "Tip {tip_shape} pressure opacity ceiling violation: px={px:?}"
            ));
        }
        checks += 1;
    }

    // Alpha-lock prevents painting transparent pixels; eraser removes alpha
    {
        let mut b = ctx.begin_batch();
        b.fill_texture(&orig, [0.0; 4]);
        b.copy_texture(&orig, &dst);
        b.fill_texture(&cov, [0.0; 4]);
        b.paint(
            &dst,
            &orig,
            &cov,
            None,
            [0, 0, 255, 0],
            region_center,
            PaintParamsGpu {
                color: [1.0, 0.0, 0.0, 1.0],
                controls: [1.0, 0.0, 1.0, 0.0],
                flags: [0, 1, 0, PaintParamsGpu::flags_bits(true, false, false, false)],
                grain: [0.0; 4],
            },
            vec![center_dab],
        );
        b.submit_and_wait().map_err(|e| e.to_string())?;
        if ctx.read_pixel_rgba8(&dst, 128, 128).map_err(|e| e.to_string())?[3] != 0 {
            return Err("Alpha lock failed to preserve transparent pixel".into());
        }

        let mut be = ctx.begin_batch();
        be.fill_texture(&orig, [0.8, 0.2, 0.2, 1.0]);
        be.copy_texture(&orig, &dst);
        be.fill_texture(&cov, [0.0; 4]);
        be.paint(
            &dst,
            &orig,
            &cov,
            None,
            [0, 0, 255, 0],
            region_center,
            PaintParamsGpu {
                color: [0.0; 4],
                controls: [1.0, 0.0, 1.0, 0.0],
                flags: [0, 1, 0, PaintParamsGpu::flags_bits(false, true, false, false)],
                grain: [0.0; 4],
            },
            vec![DabGpu {
                dynamics: [0.0, 1.0, 1.0, 1.0],
                ..center_dab
            }],
        );
        be.submit_and_wait().map_err(|e| e.to_string())?;
        if ctx.read_pixel_rgba8(&dst, 128, 128).map_err(|e| e.to_string())?[3] != 0 {
            return Err("Eraser failed to clear alpha at center".into());
        }
        checks += 2;
    }

    // 4. All 13 compositing blend modes vs analytical formulas + bakeMergeBackdrop
    let comp_dst = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let comp_src = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let d_pre = [0.32f32, 0.40, 0.48, 0.80]; // unpremul [0.4, 0.5, 0.6] @ a=0.8
    let s_pre = [0.35f32, 0.15, 0.10, 0.50]; // unpremul [0.7, 0.3, 0.2] @ a=0.5
    for mode in 0..=12u32 {
        for &atop in &[false, true] {
            let mut cb = ctx.begin_batch();
            cb.fill_texture(&comp_dst, d_pre);
            cb.fill_texture(&comp_src, s_pre);
            cb.composite(&comp_dst, &comp_src, 0.85, mode, atop);
            cb.submit_and_wait().map_err(|e| e.to_string())?;
            let got = ctx.read_pixel_rgba8(&comp_dst, 16, 16).map_err(|e| e.to_string())?;
            let exp = analytical_composite(d_pre, s_pre, 0.85, mode, atop);
            for ch in 0..4 {
                if (got[ch] as i32 - exp[ch] as i32).abs() > 3 {
                    return Err(format!(
                        "Blend mode {mode} (atop={atop}) mismatch: got={got:?}, exp={exp:?}"
                    ));
                }
            }
            checks += 1;
        }
    }

    // bakeMergeBackdrop verification (multiply over backdrop re-baked to normal)
    {
        let backdrop = ctx.create_document_tile().map_err(|e| e.to_string())?;
        let app = ctx.create_document_tile().map_err(|e| e.to_string())?;
        let layer = ctx.create_document_tile().map_err(|e| e.to_string())?;
        let re_comp = ctx.create_document_tile().map_err(|e| e.to_string())?;
        let mut mb = ctx.begin_batch();
        mb.fill_texture(&backdrop, [0.6, 0.5, 0.4, 1.0]);
        mb.fill_texture(&layer, [0.4, 0.2, 0.1, 0.5]);
        mb.copy_texture(&backdrop, &app);
        mb.composite(&app, &layer, 1.0, 1, false); // Multiply
        mb.bake_merge_backdrop(&layer, &backdrop, &app);
        mb.copy_texture(&backdrop, &re_comp);
        mb.composite(&re_comp, &layer, 1.0, 0, false); // Normal with baked layer
        mb.submit_and_wait().map_err(|e| e.to_string())?;

        let app_px = ctx.read_pixel_rgba8(&app, 32, 32).map_err(|e| e.to_string())?;
        let rec_px = ctx.read_pixel_rgba8(&re_comp, 32, 32).map_err(|e| e.to_string())?;
        for ch in 0..4 {
            if (app_px[ch] as i32 - rec_px[ch] as i32).abs() > 2 {
                return Err(format!(
                    "bakeMergeBackdrop parity failed: app={app_px:?}, re_comp={rec_px:?}"
                ));
            }
        }
        checks += 1;
    }

    // 5. Willow, layer masks, smudge pipeline (all 5 smudge kernels)
    let r8_mask = ctx
        .create_texture(TILE_SIDE, TILE_SIDE, TextureFormat::R8Unorm, false)
        .map_err(|e| e.to_string())?;
    let mut mask_bytes = vec![0u8; (TILE_SIDE * TILE_SIDE) as usize];
    for y in 20..80 {
        for x in 20..80 {
            mask_bytes[(y * TILE_SIDE + x) as usize] = 200;
        }
    }
    let mask_rgba = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let masked_out = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let inv_mask = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let pasted_mask = ctx.create_document_tile().map_err(|e| e.to_string())?;

    {
        let mut wb = ctx.begin_batch();
        wb.fill_texture(&orig, [0.0; 4]);
        wb.upload_texture(&r8_mask, mask_bytes, TILE_SIDE as usize);
        wb.paint_willow(&dst, &orig, &r8_mask, [1.0, 0.2, 0.1, 1.0], 0);
        wb.fill_texture(&mask_rgba, [0.5, 0.5, 0.5, 1.0]);
        wb.apply_layer_mask(&masked_out, &dst, &mask_rgba);
        wb.invert_layer_mask(&inv_mask, &mask_rgba);
        wb.paste_layer_mask(&pasted_mask, &mask_rgba, &dst, None, [0, 0, 255, 0], [0, 0]);
        wb.submit_and_wait().map_err(|e| e.to_string())?;

        let wp = ctx.read_pixel_rgba8(&dst, 40, 40).map_err(|e| e.to_string())?;
        let mp = ctx.read_pixel_rgba8(&masked_out, 40, 40).map_err(|e| e.to_string())?;
        let ip = ctx.read_pixel_rgba8(&inv_mask, 40, 40).map_err(|e| e.to_string())?;
        if wp[0] <= 180 || wp[3] <= 180 || mp[3] <= 80 || mp[3] >= 130 || (ip[0] as i32 - 127).abs() > 2 {
            return Err(format!("Willow/mask failure: wp={wp:?} mp={mp:?} ip={ip:?}"));
        }
        checks += 4;
    }

    // Smudge pipeline: load -> reduce -> filter -> smudge -> resolve
    let working = ctx
        .create_texture(TILE_SIDE, TILE_SIDE, TextureFormat::Rgba16Float, false)
        .map_err(|e| e.to_string())?;
    let snapshot = ctx
        .create_texture(TILE_SIDE, TILE_SIDE, TextureFormat::Rgba16Float, false)
        .map_err(|e| e.to_string())?;
    let reduced = ctx
        .create_texture(32, 32, TextureFormat::Rgba16Float, false)
        .map_err(|e| e.to_string())?;
    let filtered = ctx
        .create_texture(32, 32, TextureFormat::Rgba16Float, false)
        .map_err(|e| e.to_string())?;
    let resolved = ctx.create_document_tile().map_err(|e| e.to_string())?;
    {
        let mut sb = ctx.begin_batch();
        sb.load_smudge_tile(&dst, &working);
        sb.copy_texture(&working, &snapshot);
        sb.reduce_smudge_color(&snapshot, &reduced, [TILE_SIDE, TILE_SIDE, 8, 0]);
        sb.filter_smudge_color(&reduced, &filtered, [32, 32, 2, 0], vec![[0.0, 0.6], [1.0, 0.2]]);
        sb.smudge(
            &working,
            &snapshot,
            None,
            &filtered,
            [0, 0, 255, 0],
            RegionGpu {
                area: [40, 40, 64, 64],
                origin: [0, 0, 0, 0],
            },
            PaintParamsGpu {
                color: [TILE_SIDE as f32, TILE_SIDE as f32, 32.0, 32.0],
                controls: [0.8, 0.1, 8.0, 0.5],
                flags: [0, 1, 0, PaintParamsGpu::flags_bits(false, false, true, false)],
                grain: [0.0; 4],
            },
            DabGpu {
                shape: [80.0, 80.0, 24.0, 1.0],
                dynamics: [0.0, 1.0, 0.85, 1.0],
                ..Default::default()
            },
        );
        sb.resolve_smudge_tile(
            &working,
            &dst,
            &resolved,
            None,
            [0, 0, 255, 0],
            RegionGpu {
                area: [0, 0, TILE_SIDE, TILE_SIDE],
                origin: [0, 0, 0, 0],
            },
            [0x1234, 1, 0, 0],
        );
        sb.submit_and_wait().map_err(|e| e.to_string())?;
        let edge = ctx.read_pixel_rgba8(&resolved, 82, 82).map_err(|e| e.to_string())?;
        if edge[3] == 0 {
            return Err("Smudge kernel failed to pull paint past edge (82, 82)".into());
        }
        checks += 1;
    }

    // 6. Bounds, lift, warp, editSelection, applyGradient, thumbnails, and canvas rendering
    let bounds_tile = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let mut sparse = vec![0u8; TILE_BYTES];
    for y in 60..90usize {
        for x in 40..60usize {
            let idx = (y * TILE_SIDE as usize + x) * 4;
            sparse[idx] = 255;
            sparse[idx + 3] = 255;
        }
    }
    ctx.upload_texture(&bounds_tile, &sparse, (TILE_SIDE * 4) as usize)
        .map_err(|e| e.to_string())?;
    let bounds = ctx
        .compute_bounds(
            &[BoundsQueryEntry {
                texture: bounds_tile.clone(),
                origin_x: 0,
                origin_y: 0,
                doc_width: 256,
                doc_height: 256,
                background: -1.0,
            }],
            None,
            [0, 0, 255, 0],
        )
        .map_err(|e| e.to_string())?;
    if bounds[0].0 != [40, 60, 60, 90] {
        return Err(format!("boundsK mismatch: {:?}", bounds[0].0));
    }

    let lifted = ctx
        .create_texture(20, 30, TextureFormat::Rgba8Unorm, false)
        .map_err(|e| e.to_string())?;
    let warped = ctx.create_document_tile().map_err(|e| e.to_string())?;
    let ramp = ctx
        .create_texture(256, 1, TextureFormat::Rgba32Float, false)
        .map_err(|e| e.to_string())?;
    let mut ramp_data = Vec::with_capacity(256 * 16);
    for i in 0..256 {
        let t = i as f32 / 255.0;
        for f in [t, 1.0 - t, 0.5f32, 1.0f32] {
            ramp_data.extend_from_slice(&f.to_le_bytes());
        }
    }
    let mut tb = ctx.begin_batch();
    tb.fill_texture(&lifted, [0.0; 4]);
    tb.lift(
        &lifted,
        &bounds_tile,
        None,
        [0, 0, 255, 0],
        RegionGpu {
            area: [40, 60, 20, 30],
            origin: [0, 0, 40, 60],
        },
    );
    tb.warp(
        &warped,
        ctx.empty_tile(),
        &lifted,
        None,
        [0, 0, 255, 0],
        [0, 0, 256, 256],
        WarpParamsGpu {
            inv_x: [1.0, 0.0, -10.0, 0.0],
            inv_y: [0.0, 1.0, -10.0, 0.0],
            source: [40, 60, 60, 90],
            core: [40, 60, 60, 90],
            sample_origin_and_pass: [40, 60, 1, 0],
        },
    );
    tb.edit_selection(
        &warped,
        &warped,
        None,
        [0, 0, 255, 0],
        RegionGpu {
            area: [0, 0, 16, 16],
            origin: [0, 0, 0, 0],
        },
        [0.0, 1.0, 0.0, 1.0],
        1,
    );
    tb.upload_texture(&ramp, ramp_data, 256 * 16);
    tb.apply_gradient(
        &warped,
        &warped,
        None,
        &ramp,
        [0, 0, 255, 0],
        RegionGpu {
            area: [100, 100, 64, 64],
            origin: [0, 0, 0, 0],
        },
        [100.0, 100.0, 64.0, 0.0],
        [0.0, 1.0, 0.0, 0.0],
    );
    tb.submit_and_wait().map_err(|e| e.to_string())?;
    if ctx.read_pixel_rgba8(&warped, 55, 75).map_err(|e| e.to_string())? != [255, 0, 0, 255] {
        return Err("warp result pixel mismatch".into());
    }
    if ctx.read_pixel_rgba8(&warped, 10, 10).map_err(|e| e.to_string())? != [0, 255, 0, 255] {
        return Err("edit_selection fill pixel mismatch".into());
    }
    if ctx.read_pixel_rgba8(&warped, 150, 120).map_err(|e| e.to_string())?[0] <= 150 {
        return Err("apply_gradient pixel mismatch".into());
    }
    checks += 4;

    // Thumbnails + scene render passes (displayTile, selectionEdge)
    let sums = ctx
        .create_texture(64, 64, TextureFormat::Rgba32Float, false)
        .map_err(|e| e.to_string())?;
    let thumb_out = ctx
        .create_texture(64, 64, TextureFormat::Rgba8Unorm, false)
        .map_err(|e| e.to_string())?;
    let mut thb = ctx.begin_batch();
    thb.thumbnail_ground(&sums, ctx.paper_tile());
    thb.thumbnail_tile(&sums, &warped, ctx.paper_tile(), [0, 0, 0, 0], [4.0, 4.0]);
    thb.thumbnail_resolve(&thumb_out, &sums);
    thb.submit_and_wait().map_err(|e| e.to_string())?;
    if ctx.read_texture_bytes(&thumb_out).map_err(|e| e.to_string())?.len() != 64 * 64 * 4 {
        return Err("thumbnail_resolve size mismatch".into());
    }

    let layer_thumb = ctx
        .render_layer_thumbnail(
            64,
            Some(([0.0, 0.0, 64.0, 64.0], ctx.paper_tile())),
            &[ThumbDrawQuad {
                doc_rect: [0.0, 0.0, 64.0, 64.0],
                uv_rect: [0.0, 0.0, 1.0, 1.0],
                texture: &warped,
            }],
        )
        .map_err(|e| e.to_string())?;
    if layer_thumb.len() != 64 * 64 * 4 {
        return Err("render_layer_thumbnail size mismatch".into());
    }

    let scene = RenderScene {
        color_space: inkstone_gpu::SceneColorSpace::Srgb,
        doc_width: 256,
        doc_height: 256,
        viewport: ViewportParams {
            offset_x: 64.0,
            offset_y: 64.0,
            zoom: 1.5,
            rotation: 0.15,
            dpi_scale_x: 1.0,
            dpi_scale_y: 1.0,
            matte_color: [0.18, 0.19, 0.21, 1.0],
            ants_phase: 0.25,
            flipped_h: false,
            flipped_v: false,
            dark_mode: true,
        },
        ground: ctx.paper_tile(),
        tiles: vec![RenderTile {
            doc_rect: [0.0, 0.0, 256.0, 256.0],
            uv_rect: [0.0, 0.0, 1.0, 1.0],
            texture: &warped,
        }],
        selection: Some(RenderSelection {
            bounds: [0.0, 0.0, 256.0, 256.0],
            mapping: [0, 0, 255, 1],
            canvas_size: [256, 256],
            texture: &r8_mask,
        }),
    };
    let rendered = ctx
        .render_scene_to_rgba(512, 512, None, &scene)
        .map_err(|e| e.to_string())?;
    if rendered.len() != 512 * 512 * 4 || rendered.chunks_exact(4).any(|px| px[3] != 255) {
        return Err("render_scene_to_rgba size or opaque alpha invariant failed".into());
    }
    let persistent_bgra = ctx
        .create_texture(256, 256, TextureFormat::Bgra8Unorm, true)
        .map_err(|e| e.to_string())?;
    if persistent_bgra.format() != TextureFormat::Bgra8Unorm {
        return Err("Persistent Bgra8Unorm render target reported wrong format".into());
    }
    for _ in 0..2 {
        ctx.render_scene_to_texture(&persistent_bgra, None, &scene)
            .map_err(|e| e.to_string())?;
    }
    let bgra_bytes = ctx
        .read_texture_bytes(&persistent_bgra)
        .map_err(|e| e.to_string())?;
    if bgra_bytes.len() != 256 * 256 * 4 || bgra_bytes.chunks_exact(4).any(|px| px[3] != 255) {
        return Err("render_scene_to_texture Bgra8Unorm invariant failed".into());
    }
    checks += 4;

    // 7. Native typed-UAV-load vs Ping-Pong fallback byte-for-byte parity
    let fallback = GpuContext::new_with_options(GpuOptions {
        force_pingpong: true,
        ..Default::default()
    })
    .map_err(|e| e.to_string())?;
    if !fallback.info().using_pingpong_fallback {
        return Err("force_pingpong did not activate fallback mode".into());
    }
    let run_pingpong_probe = |g: &Arc<GpuContext>| -> Result<Vec<u8>, String> {
        let o = g.create_document_tile().map_err(|e| e.to_string())?;
        let d = g.create_document_tile().map_err(|e| e.to_string())?;
        let c = g
            .create_texture(TILE_SIDE, TILE_SIDE, TextureFormat::R16Float, false)
            .map_err(|e| e.to_string())?;
        let over = g.create_document_tile().map_err(|e| e.to_string())?;
        let mut b = g.begin_batch();
        b.fill_texture(&o, [0.9, 0.8, 0.1, 1.0]);
        b.copy_texture(&o, &d);
        b.fill_texture(&c, [0.0; 4]);
        b.paint(
            &d,
            &o,
            &c,
            None,
            [0, 0, 255, 0],
            RegionGpu {
                area: [80, 80, 96, 96],
                origin: [0, 0, 0, 0],
            },
            PaintParamsGpu {
                color: [0.1, 0.2, 0.9, 1.0],
                controls: [0.9, 0.0, 0.8, 0.0],
                flags: [0, 1, 0, PaintParamsGpu::flags_bits(false, false, true, false)],
                grain: [0.0; 4],
            },
            vec![DabGpu {
                shape: [128.0, 128.0, 30.0, 0.8],
                dynamics: [0.2, 0.8, 0.7, 0.8],
                ..Default::default()
            }],
        );
        b.fill_texture(&over, [0.3, 0.6, 0.7, 0.5]);
        b.composite(&d, &over, 0.8, 3, false);
        b.submit_and_wait().map_err(|e| e.to_string())?;
        g.read_texture_bytes(&d).map_err(|e| e.to_string())
    };
    if run_pingpong_probe(&ctx)? != run_pingpong_probe(&fallback)? {
        return Err("Ping-pong fallback diverged from native typed-UAV-load output".into());
    }
    checks += 1;

    // 8. Tile pool trim & null SwapChainPanel guard
    for _ in 0..32 {
        let _t = ctx.create_document_tile().map_err(|e| e.to_string())?;
    }
    ctx.trim_pools();
    let null_res = unsafe {
        SwapChainPresenter::attach_panel(ctx.clone(), std::ptr::null_mut(), 800, 600, 1.0, 1.0)
    };
    if null_res.is_ok() {
        return Err("attach_panel with null IUnknown unexpectedly succeeded".into());
    }
    checks += 1;

    Ok(checks)
}

#[cfg(test)]
mod tests {
    use super::run_gpu_verifications;

    #[test]
    fn gpu_verification_parity_suite() {
        let passed = run_gpu_verifications().expect("GPU verification checks should pass");
        assert!(passed >= 45);
    }
}
