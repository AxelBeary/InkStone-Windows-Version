//! Synthetic multi-layer PSD generator matching `makePSDLayersAndChannels()` and
//! `testPSDImport()` in `InkStone macOS/Tests/Verification.swift`.

/// PackBits RLE encoder for a single 8-bit PSD channel scanline.
pub fn packbits_encode_row(row: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(row.len());
    let mut i = 0;
    while i < row.len() {
        let mut run_len = 1;
        while i + run_len < row.len() && run_len < 128 && row[i + run_len] == row[i] {
            run_len += 1;
        }
        if run_len >= 3 {
            out.push((1_i32 - (run_len as i32)) as i8 as u8);
            out.push(row[i]);
            i += run_len;
        } else {
            let mut lit_len = 0;
            while i + lit_len < row.len() && lit_len < 128 {
                let mut ahead = 1;
                while i + lit_len + ahead < row.len()
                    && ahead < 3
                    && row[i + lit_len + ahead] == row[i + lit_len]
                {
                    ahead += 1;
                }
                if ahead >= 3 && lit_len > 0 {
                    break;
                }
                lit_len += 1;
            }
            out.push((lit_len - 1) as u8);
            out.extend_from_slice(&row[i..i + lit_len]);
            i += lit_len;
        }
    }
    out
}

fn push_u16_be(buf: &mut Vec<u8>, v: u16) {
    buf.extend_from_slice(&v.to_be_bytes());
}

fn push_i16_be(buf: &mut Vec<u8>, v: i16) {
    buf.extend_from_slice(&v.to_be_bytes());
}

fn push_u32_be(buf: &mut Vec<u8>, v: u32) {
    buf.extend_from_slice(&v.to_be_bytes());
}

fn push_i32_be(buf: &mut Vec<u8>, v: i32) {
    buf.extend_from_slice(&v.to_be_bytes());
}

struct SpecLayer<'a> {
    top: i32,
    left: i32,
    bottom: i32,
    right: i32,
    blend: &'a [u8; 4],
    opacity: u8,
    clipped: u8,
    flags: u8,
    pascal_name: &'a str,
    unicode_name: Option<&'a str>,
    section_divider: Option<u32>,
    channels: Vec<(i16, Vec<u8>)>,
    mask: Option<Vec<u8>>,
}

fn raw_channel(pixels: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(2 + pixels.len());
    push_u16_be(&mut out, 0);
    out.extend_from_slice(pixels);
    out
}

fn packbits_channel(pixels: &[u8], width: usize, height: usize) -> Vec<u8> {
    let mut rows = Vec::with_capacity(height);
    for y in 0..height {
        let start = y * width;
        rows.push(packbits_encode_row(&pixels[start..start + width]));
    }
    let mut out = Vec::new();
    push_u16_be(&mut out, 1);
    for r in &rows {
        push_u16_be(&mut out, r.len() as u16);
    }
    for r in &rows {
        out.extend_from_slice(r);
    }
    out
}

fn empty_channel() -> Vec<u8> {
    let mut out = Vec::with_capacity(2);
    push_u16_be(&mut out, 0);
    out
}

fn build_layer_and_mask_section() -> Vec<u8> {
    // Layer 2: Base paint layer [10..110, 10..80] (100x70) with Raw channels
    let base_count = 100 * 70;
    let base_channels = vec![
        (0_i16, raw_channel(&vec![200_u8; base_count])),
        (1_i16, raw_channel(&vec![160_u8; base_count])),
        (2_i16, raw_channel(&vec![120_u8; base_count])),
        (-1_i16, raw_channel(&vec![255_u8; base_count])),
    ];

    // Layer 3: Clipped multiply paint layer [0..128, 0..96] with PackBits RLE & UTF-16BE "线稿图层"
    let full_w = 128;
    let full_h = 96;
    let mut r_bytes = vec![100_u8; full_w * full_h];
    let mut g_bytes = vec![200_u8; full_w * full_h];
    let mut b_bytes = vec![50_u8; full_w * full_h];
    let a_bytes = vec![255_u8; full_w * full_h];
    for y in 0..5 {
        for x in 90..full_w {
            let idx = y * full_w + x;
            r_bytes[idx] = ((x * 7 + y * 13) & 0xFF) as u8;
            g_bytes[idx] = ((x * 11 + y * 3) & 0xFF) as u8;
            b_bytes[idx] = ((x * 5 + y * 19) & 0xFF) as u8;
        }
    }
    let line_art_channels = vec![
        (0_i16, packbits_channel(&r_bytes, full_w, full_h)),
        (1_i16, packbits_channel(&g_bytes, full_w, full_h)),
        (2_i16, packbits_channel(&b_bytes, full_w, full_h)),
        (-1_i16, packbits_channel(&a_bytes, full_w, full_h)),
    ];

    // Hidden layer and its offset inverted mask crossing a 256-row band & starting off-canvas
    let hidden_w = 137;
    let hidden_h = 262;
    let hidden_red: Vec<u8> = (0..(hidden_w * hidden_h))
        .map(|i| (((i % hidden_w) * 13 + (i / hidden_w) * 7) & 0xFF) as u8)
        .collect();
    let mut padded_green = Vec::with_capacity((hidden_w + 1) * hidden_h);
    for y in 0..hidden_h {
        padded_green.extend(std::iter::repeat_n((y & 0xFF) as u8, hidden_w));
        padded_green.push(0xFA);
    }
    let mask_w = 37;
    let mask_h = 274;
    let mask_pixels: Vec<u8> = (0..(mask_w * mask_h))
        .map(|i| (((i % mask_w) + (i / mask_w) * 5) & 0xFF) as u8)
        .collect();
    let mut mask_extra = Vec::new();
    for val in [-4_i32, -3, 270, 34] {
        push_i32_be(&mut mask_extra, val);
    }
    mask_extra.extend_from_slice(&[0, 4, 0, 0]);
    let hidden_channels = vec![
        (0_i16, packbits_channel(&hidden_red, hidden_w, hidden_h)),
        (1_i16, raw_channel(&padded_green)),
        (2_i16, raw_channel(&vec![255_u8; hidden_w * hidden_h])),
        (-1_i16, raw_channel(&vec![240_u8; hidden_w * hidden_h])),
        (-2_i16, packbits_channel(&mask_pixels, mask_w, mask_h)),
    ];

    let divider_channels = || {
        vec![
            (0_i16, empty_channel()),
            (1_i16, empty_channel()),
            (2_i16, empty_channel()),
            (-1_i16, empty_channel()),
        ]
    };

    let specs = vec![
        SpecLayer {
            top: 0,
            left: 0,
            bottom: 0,
            right: 0,
            blend: b"norm",
            opacity: 255,
            clipped: 0,
            flags: 0,
            pascal_name: "</Layer group>",
            unicode_name: None,
            section_divider: Some(3),
            channels: divider_channels(),
            mask: None,
        },
        SpecLayer {
            top: 0,
            left: 0,
            bottom: 0,
            right: 0,
            blend: b"norm",
            opacity: 255,
            clipped: 0,
            flags: 0,
            pascal_name: "</Layer group>",
            unicode_name: None,
            section_divider: Some(3),
            channels: divider_channels(),
            mask: None,
        },
        SpecLayer {
            top: 10,
            left: 10,
            bottom: 80,
            right: 110,
            blend: b"norm",
            opacity: 255,
            clipped: 0,
            flags: 0,
            pascal_name: "Base",
            unicode_name: Some("底色图层"),
            section_divider: None,
            channels: base_channels,
            mask: None,
        },
        SpecLayer {
            top: 0,
            left: 0,
            bottom: 96,
            right: 128,
            blend: b"mul ",
            opacity: 128,
            clipped: 1,
            flags: 0,
            pascal_name: "LineArt",
            unicode_name: Some("线稿图层"),
            section_divider: None,
            channels: line_art_channels,
            mask: None,
        },
        SpecLayer {
            top: 0,
            left: 0,
            bottom: 0,
            right: 0,
            blend: b"norm",
            opacity: 255,
            clipped: 0,
            flags: 0,
            pascal_name: "InnerGroup",
            unicode_name: Some("线稿组"),
            section_divider: Some(1),
            channels: divider_channels(),
            mask: None,
        },
        SpecLayer {
            top: -2,
            left: -9,
            bottom: 260,
            right: 128,
            blend: b"norm",
            opacity: 255,
            clipped: 0,
            flags: 2,
            pascal_name: "Hidden",
            unicode_name: Some("隐藏参考"),
            section_divider: None,
            channels: hidden_channels,
            mask: Some(mask_extra),
        },
        SpecLayer {
            top: 0,
            left: 0,
            bottom: 0,
            right: 0,
            blend: b"norm",
            opacity: 255,
            clipped: 0,
            flags: 0,
            pascal_name: "OuterGroup",
            unicode_name: Some("主图层组"),
            section_divider: Some(1),
            channels: divider_channels(),
            mask: None,
        },
    ];

    let mut layer_info = Vec::new();
    push_i16_be(&mut layer_info, specs.len() as i16);

    for spec in &specs {
        push_i32_be(&mut layer_info, spec.top);
        push_i32_be(&mut layer_info, spec.left);
        push_i32_be(&mut layer_info, spec.bottom);
        push_i32_be(&mut layer_info, spec.right);
        push_u16_be(&mut layer_info, spec.channels.len() as u16);
        for (cid, bytes) in &spec.channels {
            push_i16_be(&mut layer_info, *cid);
            push_u32_be(&mut layer_info, bytes.len() as u32);
        }
        layer_info.extend_from_slice(b"8BIM");
        layer_info.extend_from_slice(spec.blend);
        layer_info.push(spec.opacity);
        layer_info.push(spec.clipped);
        layer_info.push(spec.flags);
        layer_info.push(0); // filler

        let mut extra = Vec::new();
        if let Some(mask) = &spec.mask {
            push_u32_be(&mut extra, mask.len() as u32);
            extra.extend_from_slice(mask);
        } else {
            push_u32_be(&mut extra, 0);
        }
        push_u32_be(&mut extra, 0); // layer blending ranges length

        let name_bytes = spec.pascal_name.as_bytes();
        let p_len = name_bytes.len().min(255);
        extra.push(p_len as u8);
        extra.extend_from_slice(&name_bytes[..p_len]);
        let pad = (4 - ((1 + p_len) % 4)) % 4;
        extra.extend(std::iter::repeat_n(0_u8, pad));

        if let Some(u_name) = spec.unicode_name {
            let units: Vec<u16> = u_name.encode_utf16().collect();
            let mut luni = Vec::with_capacity(4 + units.len() * 2);
            push_u32_be(&mut luni, units.len() as u32);
            for u in units {
                push_u16_be(&mut luni, u);
            }
            extra.extend_from_slice(b"8BIM");
            extra.extend_from_slice(b"luni");
            push_u32_be(&mut extra, luni.len() as u32);
            extra.extend_from_slice(&luni);
        }

        if let Some(div) = spec.section_divider {
            extra.extend_from_slice(b"8BIM");
            extra.extend_from_slice(b"lsct");
            push_u32_be(&mut extra, 4);
            push_u32_be(&mut extra, div);
        }

        push_u32_be(&mut layer_info, extra.len() as u32);
        layer_info.extend_from_slice(&extra);
    }

    for spec in &specs {
        for (_, bytes) in &spec.channels {
            layer_info.extend_from_slice(bytes);
        }
    }

    if layer_info.len() % 2 != 0 {
        layer_info.push(0);
    }

    let mut section = Vec::with_capacity(4 + layer_info.len());
    push_u32_be(&mut section, layer_info.len() as u32);
    section.extend_from_slice(&layer_info);
    section
}

/// Builds the complete synthetic PSD byte stream matching `testPSDImport()` in `Verification.swift`:
/// 128x300, 600 DPI, Display P3 ICC resource, nested groups, clipped multiply layer with UTF-16BE
/// `luni` ("线稿图层"), and off-canvas hidden layer with inverted PackBits mask crossing y=256.
pub fn build_verification_psd() -> Vec<u8> {
    let mut psd = Vec::new();
    // 1. Header (26 bytes): 8BPS v1, 4 channels, 300x128 (H x W), 8-bit RGB
    psd.extend_from_slice(b"8BPS");
    push_u16_be(&mut psd, 1);
    psd.extend_from_slice(&[0_u8; 6]);
    push_u16_be(&mut psd, 4);
    push_u32_be(&mut psd, 300);
    push_u32_be(&mut psd, 128);
    push_u16_be(&mut psd, 8);
    push_u16_be(&mut psd, 3);

    // 2. Color Mode Data (empty)
    push_u32_be(&mut psd, 0);

    // 3. Image Resources: 1005 (600 DPI) + 1039 (Display P3 ICC)
    let mut resources = Vec::new();
    let mut res1005 = Vec::new();
    push_u32_be(&mut res1005, 600_u32 << 16);
    push_i16_be(&mut res1005, 1);
    push_u16_be(&mut res1005, 1);
    push_u32_be(&mut res1005, 600_u32 << 16);
    push_i16_be(&mut res1005, 1);
    push_u16_be(&mut res1005, 1);
    resources.extend_from_slice(b"8BIM");
    push_u16_be(&mut resources, 1005);
    push_u16_be(&mut resources, 0);
    push_u32_be(&mut resources, res1005.len() as u32);
    resources.extend_from_slice(&res1005);

    let icc = b"Display P3";
    resources.extend_from_slice(b"8BIM");
    push_u16_be(&mut resources, 1039);
    push_u16_be(&mut resources, 0);
    push_u32_be(&mut resources, icc.len() as u32);
    resources.extend_from_slice(icc);
    if icc.len() % 2 != 0 {
        resources.push(0);
    }

    push_u32_be(&mut psd, resources.len() as u32);
    psd.extend_from_slice(&resources);

    // 4. Layer and Mask Information
    let layer_mask_section = build_layer_and_mask_section();
    push_u32_be(&mut psd, layer_mask_section.len() as u32);
    psd.extend_from_slice(&layer_mask_section);

    // 5. Merged Image Data (compression=0, 4 planes of 128*300 zeros)
    push_u16_be(&mut psd, 0);
    psd.extend(std::iter::repeat_n(0_u8, 4 * 128 * 300));
    psd
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn generates_valid_psd_header_and_size() {
        let psd = build_verification_psd();
        assert_eq!(&psd[0..4], b"8BPS");
        assert!(psd.len() > 4 * 128 * 300);
    }
}
