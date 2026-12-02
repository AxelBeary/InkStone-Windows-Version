//! Banded/streaming PNG, JPEG, TIFF, BMP, and WebP import & export.
//!
//! All internal `PaintingDocument` / engine pixels are premultiplied RGBA8.
//! - Alpha-supporting exports (PNG, TIFF, BMP, WebP) unpremultiply back to straight RGBA8.
//! - Opaque exports (JPEG) flatten premultiplied pixels onto a white background (`flatten_on_white`).
//! - Imports decode and premultiply into deduplicated 256x256 `TilePayload`s while enforcing `MAX_CANVAS_SIDE`.

use std::borrow::Cow;
use std::collections::HashMap;
use std::fs::{self, File};
use std::io::{BufReader, BufWriter, Cursor, Read, Seek, Write};
use std::path::Path;

use image::codecs::jpeg::{JpegEncoder, PixelDensity};
use image::{DynamicImage, ImageDecoder, ImageEncoder, ImageFormat, ImageReader, Limits};
use moxcms::{ColorProfile, Layout, TransformOptions};
use uuid::Uuid;

use crate::error::{IoError, IoResult};
use crate::psd;
use crate::types::{
    CanvasColorSpace, LayerKind, PaintingDocument, TileKey, TilePayload, DEFAULT_DPI,
    MAX_CANVAS_SIDE, TILE_BYTES, TILE_SIDE,
};

/// Export formats matching `InkExportFormat` in `inkstone_core.h`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[repr(i32)]
pub enum ExportImageFormat {
    Png = 0,
    Jpeg = 1,
    Inkstone = 2,
    Tiff = 3,
    Bmp = 4,
    Webp = 5,
}

impl ExportImageFormat {
    pub fn from_i32(v: i32) -> Option<Self> {
        match v {
            0 => Some(Self::Png),
            1 => Some(Self::Jpeg),
            2 => Some(Self::Inkstone),
            3 => Some(Self::Tiff),
            4 => Some(Self::Bmp),
            5 => Some(Self::Webp),
            _ => None,
        }
    }
}

/// Converts premultiplied RGBA8 pixels in-place to straight (unpremultiplied) RGBA8.
pub fn unpremultiply_rgba_in_place(buf: &mut [u8]) {
    for px in buf.chunks_exact_mut(4) {
        let a = u32::from(px[3]);
        if a == 0 {
            px[0] = 0;
            px[1] = 0;
            px[2] = 0;
        } else if a < 255 {
            let half = a / 2;
            px[0] = ((u32::from(px[0]) * 255 + half) / a).min(255) as u8;
            px[1] = ((u32::from(px[1]) * 255 + half) / a).min(255) as u8;
            px[2] = ((u32::from(px[2]) * 255 + half) / a).min(255) as u8;
        }
    }
}

/// Converts straight RGBA8 pixels in-place to premultiplied RGBA8.
pub fn premultiply_rgba_in_place(buf: &mut [u8]) {
    for px in buf.chunks_exact_mut(4) {
        let a = u32::from(px[3]);
        if a == 0 {
            px[0] = 0;
            px[1] = 0;
            px[2] = 0;
        } else if a < 255 {
            px[0] = ((u32::from(px[0]) * a + 127) / 255) as u8;
            px[1] = ((u32::from(px[1]) * a + 127) / 255) as u8;
            px[2] = ((u32::from(px[2]) * a + 127) / 255) as u8;
        }
    }
}

/// Flattens premultiplied RGBA8 onto white (`#FFFFFF`) into `out_rgb` (`RGB8`, 3 bytes per pixel),
/// matching macOS `Files.swift` `flattenOnWhite`.
pub fn flatten_on_white_rgb(premul_rgba: &[u8], out_rgb: &mut [u8]) {
    for (src, dst) in premul_rgba.chunks_exact(4).zip(out_rgb.chunks_exact_mut(3)) {
        let white = 255u16.saturating_sub(u16::from(src[3]));
        dst[0] = (u16::from(src[0]) + white).min(255) as u8;
        dst[1] = (u16::from(src[1]) + white).min(255) as u8;
        dst[2] = (u16::from(src[2]) + white).min(255) as u8;
    }
}

struct ExportTempGuard {
    path: std::path::PathBuf,
    armed: bool,
}

impl ExportTempGuard {
    fn new(path: std::path::PathBuf) -> Self {
        Self { path, armed: true }
    }
    fn disarm(&mut self) {
        self.armed = false;
    }
}

impl Drop for ExportTempGuard {
    fn drop(&mut self) {
        if self.armed {
            let _ = fs::remove_file(&self.path);
        }
    }
}

/// Exports an image atomically from a banded premultiplied RGBA8 pixel source in `color_space`.
///
/// `read_band(y_start, band_height, dst_rgba)` must populate `dst_rgba`
/// (`width * band_height * 4` bytes) with premultiplied RGBA8 pixels for rows
/// `y_start .. y_start + band_height`.
pub fn export_banded(
    path: &Path,
    width: u32,
    height: u32,
    dpi: u32,
    color_space: CanvasColorSpace,
    format: ExportImageFormat,
    jpeg_quality: f32,
    mut read_band: impl FnMut(u32, u32, &mut [u8]) -> IoResult<()>,
) -> IoResult<()> {
    if !(1..=MAX_CANVAS_SIDE).contains(&width) || !(1..=MAX_CANVAS_SIDE).contains(&height) {
        return Err(IoError::InvalidArg(format!(
            "export dimensions {width}x{height} out of range (1..={MAX_CANVAS_SIDE})"
        )));
    }
    if format == ExportImageFormat::Inkstone {
        return Err(IoError::InvalidArg(
            "请使用画稿保存功能导出 InkStone 格式。".into(),
        ));
    }

    let parent = path
        .parent()
        .filter(|p| !p.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    fs::create_dir_all(parent)?;
    let temp_path = parent.join(format!(".inkstone-export-{}", Uuid::new_v4()));
    let mut guard = ExportTempGuard::new(temp_path.clone());

    let resolved_dpi = dpi.max(1);
    let mut profile = rgb_profile(color_space);
    // The ICC colorants and tone curves describe the full-range RGB samples.
    profile.cicp = None;
    let icc = profile
        .encode()
        .map_err(|err| IoError::Format(format!("无法生成导出色彩配置：{err}")))?;
    {
        let file = File::create(&temp_path)?;
        let mut writer = BufWriter::with_capacity(256 * 1024, file);
        match format {
            ExportImageFormat::Png => {
                export_png_banded(
                    &mut writer,
                    width,
                    height,
                    resolved_dpi,
                    &icc,
                    &mut read_band,
                )?;
            }
            ExportImageFormat::Bmp => {
                let source_profile = (color_space != CanvasColorSpace::SRgb).then_some(&profile);
                export_bmp_banded(
                    &mut writer,
                    width,
                    height,
                    resolved_dpi,
                    source_profile,
                    &mut read_band,
                )?;
            }
            ExportImageFormat::Jpeg => {
                export_jpeg_banded(
                    &mut writer,
                    width,
                    height,
                    resolved_dpi,
                    jpeg_quality,
                    icc,
                    &mut read_band,
                )?;
            }
            ExportImageFormat::Tiff => {
                export_tiff_banded(
                    &mut writer,
                    width,
                    height,
                    resolved_dpi,
                    &icc,
                    &mut read_band,
                )?;
            }
            ExportImageFormat::Webp => {
                export_webp_banded(&mut writer, width, height, icc, &mut read_band)?;
            }
            ExportImageFormat::Inkstone => unreachable!(),
        }
        writer.flush()?;
        let file = writer.into_inner().map_err(|e| e.into_error())?;
        file.sync_all()?;
    }

    fs::rename(&temp_path, path)?;
    guard.disarm();
    Ok(())
}

fn export_png_banded<W: Write>(
    writer: W,
    width: u32,
    height: u32,
    dpi: u32,
    icc: &[u8],
    read_band: &mut impl FnMut(u32, u32, &mut [u8]) -> IoResult<()>,
) -> IoResult<()> {
    let mut info = png::Info::with_size(width, height);
    info.icc_profile = Some(Cow::Borrowed(icc));
    let mut encoder = png::Encoder::with_info(writer, info)
        .map_err(|err| IoError::Format(format!("PNG encoder init failed: {err}")))?;
    encoder.set_color(png::ColorType::Rgba);
    encoder.set_depth(png::BitDepth::Eight);
    encoder.set_compression(png::Compression::Fast);
    let ppm = ((f64::from(dpi) / 0.0254).round() as u32).max(1);
    encoder.set_pixel_dims(Some(png::PixelDimensions {
        xppu: ppm,
        yppu: ppm,
        unit: png::Unit::Meter,
    }));

    let mut png_writer = encoder
        .write_header()
        .map_err(|e| IoError::Format(format!("PNG header write failed: {e}")))?;
    let mut stream = png_writer
        .stream_writer()
        .map_err(|e| IoError::Format(format!("PNG stream writer failed: {e}")))?;

    let mut band = Vec::new();
    let mut y = 0u32;
    while y < height {
        let bh = TILE_SIDE.min(height - y);
        let len = (width as usize) * (bh as usize) * 4;
        band.resize(len, 0);
        read_band(y, bh, &mut band)?;
        unpremultiply_rgba_in_place(&mut band);
        stream.write_all(&band)?;
        y += bh;
    }
    stream
        .finish()
        .map_err(|e| IoError::Format(format!("PNG finish failed: {e}")))?;
    Ok(())
}

/// Streams a 32-bit BGRA `BITMAPV4HEADER` BMP bottom-up in 256px stripes (zero full-canvas allocation).
fn export_bmp_banded<W: Write>(
    writer: &mut W,
    width: u32,
    height: u32,
    dpi: u32,
    source_profile: Option<&ColorProfile>,
    read_band: &mut impl FnMut(u32, u32, &mut [u8]) -> IoResult<()>,
) -> IoResult<()> {
    const FILE_HEADER_SIZE: u32 = 14;
    const V4_HEADER_SIZE: u32 = 108;
    let row_bytes = width * 4;
    let image_size = row_bytes
        .checked_mul(height)
        .ok_or_else(|| IoError::InvalidArg("BMP image size overflow".into()))?;
    let pixel_offset = FILE_HEADER_SIZE + V4_HEADER_SIZE;
    let file_size = pixel_offset
        .checked_add(image_size)
        .ok_or_else(|| IoError::InvalidArg("BMP file size overflow".into()))?;
    let ppm = ((f64::from(dpi) / 0.0254).round() as i32).max(1);
    let to_srgb = source_profile
        .map(|profile| {
            profile.create_transform_8bit(
                Layout::Rgba,
                &ColorProfile::new_srgb(),
                Layout::Rgba,
                TransformOptions::default(),
            )
        })
        .transpose()
        .map_err(|err| IoError::Format(format!("无法创建 BMP 色彩转换：{err}")))?;

    // BITMAPFILEHEADER (14 bytes)
    writer.write_all(b"BM")?;
    writer.write_all(&file_size.to_le_bytes())?;
    writer.write_all(&0u16.to_le_bytes())?;
    writer.write_all(&0u16.to_le_bytes())?;
    writer.write_all(&pixel_offset.to_le_bytes())?;

    // BITMAPV4HEADER (108 bytes)
    writer.write_all(&V4_HEADER_SIZE.to_le_bytes())?;
    writer.write_all(&(width as i32).to_le_bytes())?;
    writer.write_all(&(height as i32).to_le_bytes())?; // positive => bottom-up
    writer.write_all(&1u16.to_le_bytes())?; // planes
    writer.write_all(&32u16.to_le_bytes())?; // bpp
    writer.write_all(&3u32.to_le_bytes())?; // BI_BITFIELDS
    writer.write_all(&image_size.to_le_bytes())?;
    writer.write_all(&ppm.to_le_bytes())?;
    writer.write_all(&ppm.to_le_bytes())?;
    writer.write_all(&0u32.to_le_bytes())?; // clr_used
    writer.write_all(&0u32.to_le_bytes())?; // clr_important
    writer.write_all(&0x00FF_0000u32.to_le_bytes())?; // R mask
    writer.write_all(&0x0000_FF00u32.to_le_bytes())?; // G mask
    writer.write_all(&0x0000_00FFu32.to_le_bytes())?; // B mask
    writer.write_all(&0xFF00_0000u32.to_le_bytes())?; // A mask
    writer.write_all(&0x7352_4742u32.to_le_bytes())?; // 'sRGB'
    writer.write_all(&[0u8; 36])?; // CIEXYZTRIPLE
    writer.write_all(&[0u8; 12])?; // Gamma R/G/B

    let mut band = Vec::new();
    let mut row_bgra = vec![0u8; row_bytes as usize];
    let mut row_srgb = vec![0u8; row_bytes as usize];
    let mut remaining = height;
    while remaining > 0 {
        let y_start = ((remaining - 1) / TILE_SIDE) * TILE_SIDE;
        let bh = remaining - y_start;
        let len = (width as usize) * (bh as usize) * 4;
        band.resize(len, 0);
        read_band(y_start, bh, &mut band)?;
        unpremultiply_rgba_in_place(&mut band);

        let stride = (width as usize) * 4;
        for r in (0..(bh as usize)).rev() {
            let row = &band[r * stride..(r + 1) * stride];
            let src = if let Some(transform) = &to_srgb {
                transform
                    .transform(row, &mut row_srgb)
                    .map_err(|err| IoError::Format(format!("BMP 色彩转换失败：{err}")))?;
                &row_srgb
            } else {
                row
            };
            for (s, d) in src.chunks_exact(4).zip(row_bgra.chunks_exact_mut(4)) {
                d[0] = s[2]; // B
                d[1] = s[1]; // G
                d[2] = s[0]; // R
                d[3] = s[3]; // A
            }
            writer.write_all(&row_bgra)?;
        }
        remaining = y_start;
    }
    Ok(())
}

fn export_jpeg_banded<W: Write>(
    writer: &mut W,
    width: u32,
    height: u32,
    dpi: u32,
    jpeg_quality: f32,
    icc: Vec<u8>,
    read_band: &mut impl FnMut(u32, u32, &mut [u8]) -> IoResult<()>,
) -> IoResult<()> {
    let quality = (jpeg_quality.clamp(0.1, 1.0) * 100.0).round() as u8;
    let total_rgb = (width as usize) * (height as usize) * 3;
    let mut rgb = vec![0u8; total_rgb];
    let mut band = Vec::new();

    let mut y = 0u32;
    while y < height {
        let bh = TILE_SIDE.min(height - y);
        band.resize((width as usize) * (bh as usize) * 4, 0);
        read_band(y, bh, &mut band)?;
        let dst_start = (y as usize) * (width as usize) * 3;
        let dst_end = dst_start + (width as usize) * (bh as usize) * 3;
        flatten_on_white_rgb(&band, &mut rgb[dst_start..dst_end]);
        y += bh;
    }

    let mut enc = JpegEncoder::new_with_quality(writer, quality.max(1));
    enc.set_pixel_density(PixelDensity::dpi(u16::try_from(dpi).unwrap_or(u16::MAX)));
    enc.set_icc_profile(icc)
        .map_err(|err| IoError::Format(format!("JPEG ICC write failed: {err}")))?;
    enc.encode(&rgb, width, height, image::ExtendedColorType::Rgb8)
        .map_err(|e| IoError::Format(format!("JPEG encode failed: {e}")))?;
    Ok(())
}

fn export_tiff_banded<W: Write + Seek>(
    writer: &mut W,
    width: u32,
    height: u32,
    dpi: u32,
    icc: &[u8],
    read_band: &mut impl FnMut(u32, u32, &mut [u8]) -> IoResult<()>,
) -> IoResult<()> {
    use tiff::encoder::colortype::RGBA8;
    use tiff::encoder::{Rational, TiffEncoder, TiffValue};
    use tiff::tags::{ExtraSamples, ResolutionUnit, Tag, Type};

    struct TiffIcc<'a>(&'a [u8]);

    impl TiffValue for TiffIcc<'_> {
        const BYTE_LEN: u8 = 1;
        const FIELD_TYPE: Type = Type::UNDEFINED;

        fn count(&self) -> usize {
            self.0.len()
        }

        fn data(&self) -> Cow<'_, [u8]> {
            Cow::Borrowed(self.0)
        }
    }

    let mut tiff = TiffEncoder::new(writer)
        .map_err(|e| IoError::Format(format!("TIFF encoder init failed: {e}")))?;
    let mut img = tiff
        .new_image::<RGBA8>(width, height)
        .map_err(|e| IoError::Format(format!("TIFF image header failed: {e}")))?;
    {
        let ifd = img.encoder();
        ifd.write_tag(Tag::IccProfile, TiffIcc(icc))
            .map_err(|err| IoError::Format(format!("TIFF ICC write failed: {err}")))?;
        ifd.write_tag(Tag::ExtraSamples, [ExtraSamples::UnassociatedAlpha.to_u16()])
            .map_err(|err| IoError::Format(format!("TIFF alpha tag write failed: {err}")))?;
        ifd.write_tag(Tag::ResolutionUnit, ResolutionUnit::Inch.to_u16())
            .map_err(|e| IoError::Format(format!("TIFF tag write failed: {e}")))?;
        ifd.write_tag(
            Tag::XResolution,
            Rational {
                n: dpi,
                d: 1,
            },
        )
        .map_err(|e| IoError::Format(format!("TIFF tag write failed: {e}")))?;
        ifd.write_tag(
            Tag::YResolution,
            Rational {
                n: dpi,
                d: 1,
            },
        )
        .map_err(|e| IoError::Format(format!("TIFF tag write failed: {e}")))?;
    }

    img.rows_per_strip(TILE_SIDE)
        .map_err(|e| IoError::Format(format!("TIFF rows_per_strip failed: {e}")))?;
    let rows_per_strip = TILE_SIDE;
    let mut band = Vec::new();
    let mut y = 0u32;
    let mut strip_idx = 0usize;
    while y < height {
        let sh = rows_per_strip.min(height - y);
        let len = (width as usize) * (sh as usize) * 4;
        band.resize(len, 0);
        read_band(y, sh, &mut band)?;
        unpremultiply_rgba_in_place(&mut band);
        img.write_strip(&band)
            .map_err(|e| IoError::Format(format!("TIFF strip {strip_idx} write failed: {e}")))?;
        y += sh;
        strip_idx += 1;
    }
    img.finish()
        .map_err(|e| IoError::Format(format!("TIFF finish failed: {e}")))?;
    Ok(())
}

fn export_webp_banded<W: Write>(
    writer: W,
    width: u32,
    height: u32,
    icc: Vec<u8>,
    read_band: &mut impl FnMut(u32, u32, &mut [u8]) -> IoResult<()>,
) -> IoResult<()> {
    let mut rgba = vec![0u8; (width as usize) * (height as usize) * 4];
    let mut y = 0u32;
    while y < height {
        let bh = TILE_SIDE.min(height - y);
        let start = (y as usize) * (width as usize) * 4;
        let end = start + (width as usize) * (bh as usize) * 4;
        read_band(y, bh, &mut rgba[start..end])?;
        unpremultiply_rgba_in_place(&mut rgba[start..end]);
        y += bh;
    }
    let mut encoder = image_webp::WebPEncoder::new(writer);
    encoder.set_icc_profile(icc);
    encoder
        .encode(&rgba, width, height, image_webp::ColorType::Rgba8)
        .map_err(|e| IoError::Format(format!("WebP encode failed: {e}")))?;
    Ok(())
}

/// Encodes a premultiplied RGBA8 buffer to in-memory PNG bytes (e.g., for clipboard copy).
pub fn encode_png_bytes(premul_rgba: &[u8], width: u32, height: u32, dpi: u32) -> IoResult<Vec<u8>> {
    let expected = (width as usize) * (height as usize) * 4;
    if premul_rgba.len() != expected {
        return Err(IoError::InvalidArg(format!(
            "expected {expected} RGBA bytes, got {}",
            premul_rgba.len()
        )));
    }
    let mut out = Vec::new();
    {
        let mut encoder = png::Encoder::new(&mut out, width, height);
        encoder.set_color(png::ColorType::Rgba);
        encoder.set_depth(png::BitDepth::Eight);
        encoder.set_compression(png::Compression::Fast);
        let ppm = ((f64::from(dpi.max(1)) / 0.0254).round() as u32).max(1);
        encoder.set_pixel_dims(Some(png::PixelDimensions {
            xppu: ppm,
            yppu: ppm,
            unit: png::Unit::Meter,
        }));
        let mut writer = encoder
            .write_header()
            .map_err(|e| IoError::Format(format!("PNG header error: {e}")))?;
        let mut straight = premul_rgba.to_vec();
        unpremultiply_rgba_in_place(&mut straight);
        writer
            .write_image_data(&straight)
            .map_err(|e| IoError::Format(format!("PNG encode error: {e}")))?;
    }
    Ok(out)
}

/// Decodes an encoded image (`PNG`, `JPEG`, `TIFF`, `BMP`, `WebP`) from memory into
/// premultiplied RGBA8 pixels `(pixels, width, height)`.
pub fn decode_encoded_image_to_premul_rgba(bytes: &[u8]) -> IoResult<(Vec<u8>, u32, u32)> {
    let mut reader = ImageReader::new(Cursor::new(bytes))
        .with_guessed_format()
        .map_err(|e| IoError::Format(format!("无法识别图像格式: {e}")))?;
    let mut limits = Limits::default();
    limits.max_image_width = Some(MAX_CANVAS_SIDE);
    limits.max_image_height = Some(MAX_CANVAS_SIDE);
    reader.limits(limits);

    let dyn_img = reader
        .decode()
        .map_err(|e| IoError::Format(format!("图片解码失败: {e}")))?;
    let w = dyn_img.width();
    let h = dyn_img.height();
    if !(1..=MAX_CANVAS_SIDE).contains(&w) || !(1..=MAX_CANVAS_SIDE).contains(&h) {
        return Err(IoError::Format("图片尺寸超出范围（最大 8192 像素）。".into()));
    }
    let mut rgba = dyn_img.into_rgba8().into_raw();
    premultiply_rgba_in_place(&mut rgba);
    Ok((rgba, w, h))
}

/// Imports an image file (`.psd`, `.png`, `.jpg`/`.jpeg`, `.tif`/`.tiff`, `.bmp`, `.webp`)
/// into a `PaintingDocument` with premultiplied RGBA8 deduplicated tiles.
pub fn import_image(path: &Path) -> IoResult<PaintingDocument> {
    let ext = path
        .extension()
        .and_then(|e| e.to_str())
        .map(|s| s.to_ascii_lowercase());
    if ext.as_deref() == Some("psd") {
        return psd::import_psd(path);
    }

    let layer_name = path
        .file_stem()
        .and_then(|s| s.to_str())
        .filter(|s| !s.is_empty())
        .unwrap_or("图层 1");

    let file = File::open(path)?;
    let mut buf = BufReader::with_capacity(64 * 1024, file);
    let mut magic = [0u8; 12];
    let n = buf.read(&mut magic)?;
    buf.seek(std::io::SeekFrom::Start(0))?;

    if n >= 4 && &magic[..4] == b"8BPS" {
        drop(buf);
        return psd::import_psd(path);
    }
    if n >= 8 && &magic[..8] == b"\x89PNG\r\n\x1a\n" {
        return import_png_streaming(buf, layer_name);
    }

    import_via_image_reader(buf, ext.as_deref(), layer_name)
}

fn import_png_streaming<R: BufReadOrSeek>(reader: R, layer_name: &str) -> IoResult<PaintingDocument> {
    let mut decoder = png::Decoder::new(reader);
    decoder.set_transformations(png::Transformations::EXPAND | png::Transformations::STRIP_16);
    let mut png_reader = decoder
        .read_info()
        .map_err(|e| IoError::Format(format!("PNG 读取失败: {e}")))?;

    let info = png_reader.info();
    let width = info.width;
    let height = info.height;
    if !(1..=MAX_CANVAS_SIDE).contains(&width) || !(1..=MAX_CANVAS_SIDE).contains(&height) {
        return Err(IoError::Format("PNG 尺寸超出支持范围（最大 8192 像素）。".into()));
    }

    let color_space = info
        .icc_profile
        .as_deref()
        .map(CanvasColorSpace::detect_icc)
        .unwrap_or(CanvasColorSpace::SRgb);
    let dpi = info
        .pixel_dims
        .and_then(|pd| match pd.unit {
            png::Unit::Meter if pd.xppu > 0 => {
                Some(((f64::from(pd.xppu) * 0.0254).round() as u32).clamp(1, 2400))
            }
            _ => None,
        })
        .unwrap_or(DEFAULT_DPI);

    let interlaced = info.interlaced;
    let (color_type, _) = png_reader.output_color_type();
    let row_bytes = png_reader
        .output_line_size(width)
        .ok_or_else(|| IoError::Format("PNG 行字节数溢出。".into()))?;
    let mut doc = PaintingDocument::blank(width, height, false, color_space, dpi)?;
    let active_id = doc.active;
    if let Some(layer) = doc.layers.get_mut(&active_id) {
        layer.info.name = layer_name.to_string();
    }

    let cols = width.div_ceil(TILE_SIDE);
    let mut solids: HashMap<u32, TilePayload> = HashMap::new();
    let mut stripe_rgba = vec![0u8; (width as usize) * (TILE_SIDE as usize) * 4];
    let mut tile_buf = vec![0u8; TILE_BYTES];

    if interlaced {
        // Adam7 interlaced PNGs emit narrow sub-rows per pass in `next_row()`;
        // decode via `next_frame()` for complete Adam7 de-interlacing while preserving
        // ICC color_space and pHYs DPI metadata.
        let frame_bytes = png_reader
            .output_buffer_size()
            .ok_or_else(|| IoError::Format("PNG 帧缓冲区尺寸溢出。".into()))?;
        let mut frame = Vec::new();
        frame
            .try_reserve_exact(frame_bytes)
            .map_err(|_| IoError::Format("PNG 帧内存分配失败。".into()))?;
        frame.resize(frame_bytes, 0);
        let frame_info = png_reader
            .next_frame(&mut frame)
            .map_err(|e| IoError::Format(format!("PNG 交错帧解码失败: {e}")))?;
        let frame_stride = frame_info.line_size;
        let expected_frame = frame_stride
            .checked_mul(height as usize)
            .ok_or_else(|| IoError::Format("PNG 帧字节数溢出。".into()))?;
        if frame_info.buffer_size() < expected_frame {
            return Err(IoError::Format("PNG 交错帧数据长度不足。".into()));
        }

        let mut y_base = 0u32;
        while y_base < height {
            let bh = TILE_SIDE.min(height - y_base);
            for dy in 0..bh {
                let src_y = (y_base + dy) as usize;
                let src_row = &frame[src_y * frame_stride..(src_y + 1) * frame_stride];
                let dst_row = &mut stripe_rgba
                    [(dy as usize) * (width as usize) * 4..((dy as usize) + 1) * (width as usize) * 4];
                convert_row_to_premul_rgba(color_type, src_row, dst_row)?;
            }
            write_stripe_to_tiles(
                &stripe_rgba,
                width,
                bh,
                cols,
                y_base / TILE_SIDE,
                &mut tile_buf,
                &mut solids,
                &mut doc.layers.get_mut(&active_id).unwrap().tiles,
            )?;
            y_base += bh;
        }
        return Ok(doc);
    }

    let mut y_base = 0u32;
    while y_base < height {
        let bh = TILE_SIDE.min(height - y_base);
        for dy in 0..bh {
            let row = png_reader
                .next_row()
                .map_err(|e| IoError::Format(format!("PNG 解码行失败: {e}")))?
                .ok_or_else(|| IoError::Format("PNG 行数据提前结束。".into()))?;
            let src = row.data();
            if src.len() != row_bytes {
                return Err(IoError::Format(format!(
                    "PNG 行字节长度异常：期望 {row_bytes}，实际 {}。",
                    src.len()
                )));
            }
            let dst_row = &mut stripe_rgba
                [(dy as usize) * (width as usize) * 4..((dy as usize) + 1) * (width as usize) * 4];
            convert_row_to_premul_rgba(color_type, src, dst_row)?;
        }

        write_stripe_to_tiles(
            &stripe_rgba,
            width,
            bh,
            cols,
            y_base / TILE_SIDE,
            &mut tile_buf,
            &mut solids,
            &mut doc.layers.get_mut(&active_id).unwrap().tiles,
        )?;
        y_base += bh;
    }

    Ok(doc)
}

#[allow(clippy::too_many_arguments)]
fn write_stripe_to_tiles(
    stripe_rgba: &[u8],
    width: u32,
    bh: u32,
    cols: u32,
    ty: u32,
    tile_buf: &mut [u8],
    solids: &mut HashMap<u32, TilePayload>,
    layer_tiles: &mut HashMap<TileKey, TilePayload>,
) -> IoResult<()> {
    for tx in 0..cols {
        let x0 = tx * TILE_SIDE;
        let tw = TILE_SIDE.min(width - x0);
        tile_buf.fill(0);
        for dy in 0..bh {
            let src_off = ((dy as usize) * (width as usize) + (x0 as usize)) * 4;
            let dst_off = (dy as usize) * (TILE_SIDE as usize) * 4;
            tile_buf[dst_off..dst_off + (tw as usize) * 4]
                .copy_from_slice(&stripe_rgba[src_off..src_off + (tw as usize) * 4]);
        }
        if let Some(payload) = deduplicated_tile_from_buf(tile_buf, solids)? {
            layer_tiles.insert(TileKey::new(tx, ty), payload);
        }
    }
    Ok(())
}

pub trait BufReadOrSeek: std::io::BufRead + Seek {}
impl<T: std::io::BufRead + Seek> BufReadOrSeek for T {}

fn convert_row_to_premul_rgba(
    color_type: png::ColorType,
    src: &[u8],
    dst_rgba: &mut [u8],
) -> IoResult<()> {
    if dst_rgba.len() % 4 != 0 {
        return Err(IoError::Format("PNG 目标 RGBA 行缓冲未按 4 字节对齐。".into()));
    }
    let pixels = dst_rgba.len() / 4;
    let expected_src = match color_type {
        png::ColorType::Rgba => pixels.checked_mul(4),
        png::ColorType::Rgb => pixels.checked_mul(3),
        png::ColorType::Grayscale => Some(pixels),
        png::ColorType::GrayscaleAlpha => pixels.checked_mul(2),
        png::ColorType::Indexed => {
            return Err(IoError::Format("PNG indexed palette unexpected after EXPAND".into()));
        }
    }
    .ok_or_else(|| IoError::Format("PNG 行字节长度计算溢出。".into()))?;
    if src.len() != expected_src {
        return Err(IoError::Format(format!(
            "PNG 行数据长度不匹配：期望 {expected_src} 字节，实际 {} 字节。",
            src.len()
        )));
    }
    match color_type {
        png::ColorType::Rgba => {
            dst_rgba.copy_from_slice(src);
            premultiply_rgba_in_place(dst_rgba);
        }
        png::ColorType::Rgb => {
            for (s, d) in src.chunks_exact(3).zip(dst_rgba.chunks_exact_mut(4)) {
                d[0] = s[0];
                d[1] = s[1];
                d[2] = s[2];
                d[3] = 255;
            }
        }
        png::ColorType::Grayscale => {
            for (&g, d) in src.iter().zip(dst_rgba.chunks_exact_mut(4)) {
                d[0] = g;
                d[1] = g;
                d[2] = g;
                d[3] = 255;
            }
        }
        png::ColorType::GrayscaleAlpha => {
            for (s, d) in src.chunks_exact(2).zip(dst_rgba.chunks_exact_mut(4)) {
                let a = u32::from(s[1]);
                let premul = ((u32::from(s[0]) * a + 127) / 255) as u8;
                d[0] = premul;
                d[1] = premul;
                d[2] = premul;
                d[3] = a as u8;
            }
        }
        png::ColorType::Indexed => unreachable!(),
    }
    Ok(())
}

fn import_via_image_reader<R: std::io::BufRead + Seek>(
    reader: R,
    ext: Option<&str>,
    layer_name: &str,
) -> IoResult<PaintingDocument> {
    let (mut image, color_space, dpi) = decode_raster(reader, ext)?;
    premultiply_rgba_in_place(&mut image);
    tiles_from_premul_rgba(&image, image.width(), image.height(), color_space, dpi, layer_name)
}

fn rgb_profile(space: CanvasColorSpace) -> ColorProfile {
    match space {
        CanvasColorSpace::SRgb => ColorProfile::new_srgb(),
        CanvasColorSpace::DisplayP3 => ColorProfile::new_display_p3(),
        CanvasColorSpace::AdobeRgb => ColorProfile::new_adobe_rgb(),
    }
}

/// Decodes a raster for insertion into an existing canvas. Filter premultiplied pixels
/// so downscaling translucent edges cannot bleed hidden RGB into visible pixels.
pub fn read_layer_image(path: &Path, w: u32, h: u32, target: CanvasColorSpace) -> IoResult<image::RgbaImage> {
    let (mut pixels, source, _) = decode_raster(BufReader::new(File::open(path)?), None)?;
    if source != target {
        let transform = rgb_profile(source)
            .create_transform_8bit(Layout::Rgba, &rgb_profile(target), Layout::Rgba, TransformOptions::default())
            .map_err(|e| IoError::Format(format!("色彩转换失败：{e}")))?;
        let stride = pixels.width() as usize * 4;
        let mut converted = vec![0; stride];
        for row in pixels.chunks_exact_mut(stride) {
            transform.transform(row, &mut converted)
                .map_err(|e| IoError::Format(format!("色彩转换失败：{e}")))?;
            row.copy_from_slice(&converted);
        }
    }
    premultiply_rgba_in_place(&mut pixels);
    if pixels.width() <= w && pixels.height() <= h {
        return Ok(pixels);
    }
    let ratio = (w as f64 / pixels.width() as f64).min(h as f64 / pixels.height() as f64);
    let width = ((pixels.width() as f64 * ratio).round() as u32).max(1);
    let height = ((pixels.height() as f64 * ratio).round() as u32).max(1);
    Ok(image::imageops::thumbnail(&pixels, width, height))
}

fn decode_raster<R: std::io::BufRead + Seek>(
    reader: R,
    ext: Option<&str>,
) -> IoResult<(image::RgbaImage, CanvasColorSpace, u32)> {
    let mut img_reader = ImageReader::new(reader);
    if let Some(fmt) = ext.and_then(ImageFormat::from_extension) {
        img_reader.set_format(fmt);
    } else {
        img_reader = img_reader
            .with_guessed_format()
            .map_err(|e| IoError::Format(format!("无法识别图片格式: {e}")))?;
    }

    let (tiff_color_space, dpi) = if img_reader.format() == Some(ImageFormat::Tiff) {
        let mut reader = img_reader.into_inner();
        let metadata = read_tiff_metadata(&mut reader);
        reader.rewind()?;
        img_reader = ImageReader::with_format(reader, ImageFormat::Tiff);
        metadata.unwrap_or((None, DEFAULT_DPI))
    } else {
        (None, DEFAULT_DPI)
    };

    let mut limits = Limits::default();
    limits.max_image_width = Some(MAX_CANVAS_SIDE);
    limits.max_image_height = Some(MAX_CANVAS_SIDE);
    img_reader.limits(limits);

    let mut decoder = img_reader
        .into_decoder()
        .map_err(|e| IoError::Format(format!("图片读取失败: {e}")))?;
    let (w, h) = decoder.dimensions();
    if !(1..=MAX_CANVAS_SIDE).contains(&w) || !(1..=MAX_CANVAS_SIDE).contains(&h) {
        return Err(IoError::Format("图片无法读取，或边长超过 8192 像素。".into()));
    }
    let orientation = decoder.orientation().ok();
    let color_space = tiff_color_space
        .or_else(|| {
            decoder
                .icc_profile()
                .ok()
                .flatten()
                .map(|icc| CanvasColorSpace::detect_icc(&icc))
        })
        .unwrap_or(CanvasColorSpace::SRgb);

    let mut dyn_img = DynamicImage::from_decoder(decoder)
        .map_err(|e| IoError::Format(format!("图片解码失败: {e}")))?;
    if let Some(orient) = orientation {
        dyn_img.apply_orientation(orient);
    }

    Ok((dyn_img.into_rgba8(), color_space, dpi))
}

fn read_tiff_metadata<R: Read + Seek>(reader: R) -> tiff::TiffResult<(Option<CanvasColorSpace>, u32)> {
    use tiff::decoder::{ifd::Value, Decoder};
    use tiff::tags::{ResolutionUnit, Tag, Type, ValueBuffer};

    let mut decoder = Decoder::new(reader)?;
    let mut profile = ValueBuffer::empty(Type::UNDEFINED);
    // Read ICC as bytes to avoid allocating a separate TIFF value for every byte.
    let color_space = decoder
        .image_ifd()
        .find_tag_buf(Tag::IccProfile, &mut profile)
        .ok()
        .flatten()
        .filter(|_| matches!(profile.data_type(), Type::UNDEFINED | Type::BYTE))
        .map(|_| CanvasColorSpace::detect_icc(profile.as_bytes()));
    let dpi = match (
        decoder.get_tag_unsigned::<u16>(Tag::ResolutionUnit),
        decoder.get_tag(Tag::XResolution),
    ) {
        (Ok(unit), Ok(Value::Rational(n, d))) if n > 0 && d > 0 => {
            let resolution = f64::from(n) / f64::from(d);
            if unit == ResolutionUnit::Inch.to_u16() {
                (resolution.round() as u32).clamp(1, 2400)
            } else if unit == ResolutionUnit::Centimeter.to_u16() {
                ((resolution * 2.54).round() as u32).clamp(1, 2400)
            } else {
                DEFAULT_DPI
            }
        }
        _ => DEFAULT_DPI,
    };
    Ok((color_space, dpi))
}

/// Splits a full premultiplied RGBA8 buffer into deduplicated `TilePayload`s on a single paint layer.
pub fn tiles_from_premul_rgba(
    premul_rgba: &[u8],
    width: u32,
    height: u32,
    color_space: CanvasColorSpace,
    dpi: u32,
    layer_name: &str,
) -> IoResult<PaintingDocument> {
    let expected = (width as usize) * (height as usize) * 4;
    if premul_rgba.len() != expected {
        return Err(IoError::InvalidArg(format!(
            "expected {expected} RGBA bytes, got {}",
            premul_rgba.len()
        )));
    }
    let mut doc = PaintingDocument::blank(width, height, false, color_space, dpi)?;
    let active_id = doc.active;
    if let Some(layer) = doc.layers.get_mut(&active_id) {
        layer.info.name = layer_name.to_string();
    }

    let cols = width.div_ceil(TILE_SIDE);
    let rows = height.div_ceil(TILE_SIDE);
    let mut solids: HashMap<u32, TilePayload> = HashMap::new();
    let mut tile_buf = vec![0u8; TILE_BYTES];

    for ty in 0..rows {
        let y0 = ty * TILE_SIDE;
        let th = TILE_SIDE.min(height - y0);
        for tx in 0..cols {
            let x0 = tx * TILE_SIDE;
            let tw = TILE_SIDE.min(width - x0);
            tile_buf.fill(0);
            for dy in 0..th {
                let src_off = (((y0 + dy) as usize) * (width as usize) + (x0 as usize)) * 4;
                let dst_off = (dy as usize) * (TILE_SIDE as usize) * 4;
                tile_buf[dst_off..dst_off + (tw as usize) * 4]
                    .copy_from_slice(&premul_rgba[src_off..src_off + (tw as usize) * 4]);
            }
            if let Some(payload) = deduplicated_tile_from_buf(&tile_buf, &mut solids)? {
                doc.layers
                    .get_mut(&active_id)
                    .unwrap()
                    .tiles
                    .insert(TileKey::new(tx, ty), payload);
            }
        }
    }
    Ok(doc)
}

fn deduplicated_tile_from_buf(
    tile_buf: &[u8],
    solids: &mut HashMap<u32, TilePayload>,
) -> IoResult<Option<TilePayload>> {
    if let Some(rgba) = TilePayload::constant_pixel(tile_buf) {
        if rgba == 0 {
            return Ok(None);
        }
        if let Some(existing) = solids.get(&rgba) {
            return Ok(Some(existing.clone()));
        }
        let payload = TilePayload::Solid(rgba);
        solids.insert(rgba, payload.clone());
        return Ok(Some(payload));
    }
    TilePayload::from_tile_bytes(tile_buf)
}

/// Pure-CPU banded compositor helper for `PaintingDocument` (supports paper ground,
/// visible paint layers/groups, opacity, and Normal alpha-over compositing).
/// Used for CPU export tests and non-GPU headless tools; GPU exports in `inkstone-engine`
/// pass their own GPU-composited band reader directly to `export_banded`.
pub fn cpu_composite_band(
    doc: &PaintingDocument,
    y_start: u32,
    band_height: u32,
    dst_premul_rgba: &mut [u8],
) -> IoResult<()> {
    let expected = (doc.width as usize) * (band_height as usize) * 4;
    if dst_premul_rgba.len() != expected {
        return Err(IoError::InvalidArg("band buffer size mismatch".into()));
    }
    dst_premul_rgba.fill(0);

    fn composite_layer_list(
        doc: &PaintingDocument,
        ids: &[Uuid],
        y_start: u32,
        band_height: u32,
        dst: &mut [u8],
        tile_scratch: &mut [u8],
    ) {
        let cols = doc.tile_cols();
        let ty_start = y_start / TILE_SIDE;
        let ty_end = (y_start + band_height - 1) / TILE_SIDE;

        for id in ids {
            let Some(layer) = doc.layers.get(id) else {
                continue;
            };
            if !layer.info.visible || layer.info.opacity <= 0.0 {
                continue;
            }
            match layer.info.kind {
                LayerKind::Paper => {
                    // Opaque warm white paper ground matching InkStone studio paper.
                    for px in dst.chunks_exact_mut(4) {
                        px[0] = 255;
                        px[1] = 255;
                        px[2] = 255;
                        px[3] = 255;
                    }
                }
                LayerKind::Group => {
                    composite_layer_list(
                        doc,
                        &layer.info.children,
                        y_start,
                        band_height,
                        dst,
                        tile_scratch,
                    );
                }
                LayerKind::Paint => {
                    let op = layer.info.opacity.clamp(0.0, 1.0);
                    for ty in ty_start..=ty_end {
                        for tx in 0..cols {
                            let Some(payload) = layer.tiles.get(&TileKey::new(tx, ty)) else {
                                continue;
                            };
                            let _ = payload.write_into(tile_scratch);
                            let tile_y0 = ty * TILE_SIDE;
                            let y0 = y_start.max(tile_y0);
                            let y1 = (y_start + band_height).min(tile_y0 + TILE_SIDE);
                            let tile_x0 = tx * TILE_SIDE;
                            let x1 = doc.width.min(tile_x0 + TILE_SIDE);
                            for y in y0..y1 {
                                let sy = (y - tile_y0) as usize;
                                let dy = (y - y_start) as usize;
                                for x in tile_x0..x1 {
                                    let sx = (x - tile_x0) as usize;
                                    let s_off = (sy * (TILE_SIDE as usize) + sx) * 4;
                                    let sa = (f32::from(tile_scratch[s_off + 3]) / 255.0) * op;
                                    if sa <= 0.0 {
                                        continue;
                                    }
                                    let sr = (f32::from(tile_scratch[s_off]) / 255.0) * op;
                                    let sg = (f32::from(tile_scratch[s_off + 1]) / 255.0) * op;
                                    let sb = (f32::from(tile_scratch[s_off + 2]) / 255.0) * op;

                                    let d_off = (dy * (doc.width as usize) + (x as usize)) * 4;
                                    let inv = 1.0 - sa;
                                    let dr = f32::from(dst[d_off]) / 255.0;
                                    let dg = f32::from(dst[d_off + 1]) / 255.0;
                                    let db = f32::from(dst[d_off + 2]) / 255.0;
                                    let da = f32::from(dst[d_off + 3]) / 255.0;

                                    dst[d_off] = ((sr + dr * inv).clamp(0.0, 1.0) * 255.0).round() as u8;
                                    dst[d_off + 1] = ((sg + dg * inv).clamp(0.0, 1.0) * 255.0).round() as u8;
                                    dst[d_off + 2] = ((sb + db * inv).clamp(0.0, 1.0) * 255.0).round() as u8;
                                    dst[d_off + 3] = ((sa + da * inv).clamp(0.0, 1.0) * 255.0).round() as u8;
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    let mut scratch = vec![0u8; TILE_BYTES];
    composite_layer_list(doc, &doc.roots, y_start, band_height, dst_premul_rgba, &mut scratch);
    Ok(())
}
