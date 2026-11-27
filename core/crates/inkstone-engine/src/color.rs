//! Color math (sRGB / Linear / HSV / HSL / CIE LAB D65 / Hex) and factory palettes.
//! Exact port of `ColorMath.swift` and `ColorPalettes.swift`.

use serde::{Deserialize, Serialize};

use crate::types::clamp_f32;

#[derive(Debug, Clone, Copy, PartialEq, Default, Serialize, Deserialize)]
pub struct InkColor {
    pub r: f32,
    pub g: f32,
    pub b: f32,
}

#[derive(Debug, Clone, Copy, PartialEq, Default, Serialize, Deserialize)]
pub struct HsvColor {
    pub h: f32, // [0, 1]
    pub s: f32, // [0, 1]
    pub v: f32, // [0, 1]
}

#[derive(Debug, Clone, Copy, PartialEq, Default, Serialize, Deserialize)]
pub struct HslColor {
    pub h: f32, // [0, 360]
    pub s: f32, // [0, 100]
    pub l: f32, // [0, 100]
}

#[derive(Debug, Clone, Copy, PartialEq, Default, Serialize, Deserialize)]
pub struct LabColor {
    pub l: f32, // [0, 100]
    pub a: f32,
    pub b: f32,
}

const D65_XN: f32 = 0.95047;
const D65_YN: f32 = 1.0;
const D65_ZN: f32 = 1.08883;
const LAB_EPSILON: f32 = 216.0 / 24389.0;
const LAB_KAPPA: f32 = 24389.0 / 27.0;

impl InkColor {
    pub const BLACK: Self = Self::new(0.0, 0.0, 0.0);
    pub const WHITE: Self = Self::new(1.0, 1.0, 1.0);

    #[inline]
    pub const fn new(r: f32, g: f32, b: f32) -> Self {
        Self { r, g, b }
    }

    #[inline]
    pub fn from_hex(hex: u32) -> Self {
        Self {
            r: ((hex >> 16) & 0xFF) as f32 / 255.0,
            g: ((hex >> 8) & 0xFF) as f32 / 255.0,
            b: (hex & 0xFF) as f32 / 255.0,
        }
    }

    pub fn from_hex_str(s: &str) -> Option<Self> {
        let trimmed = s.trim().trim_start_matches('#').trim();
        if trimmed.len() == 6 {
            let value = u32::from_str_radix(trimmed, 16).ok()?;
            return Some(Self::from_hex(value));
        }
        if trimmed.len() == 3 {
            let short = u32::from_str_radix(trimmed, 16).ok()?;
            let r = (short >> 8) & 0xF;
            let g = (short >> 4) & 0xF;
            let b = short & 0xF;
            return Some(Self::from_hex(
                (r << 20) | (r << 16) | (g << 12) | (g << 8) | (b << 4) | b,
            ));
        }
        None
    }

    pub fn to_hex_string(self) -> String {
        let r = (clamp_f32(self.r, 0.0, 1.0) * 255.0).round() as u8;
        let g = (clamp_f32(self.g, 0.0, 1.0) * 255.0).round() as u8;
        let b = (clamp_f32(self.b, 0.0, 1.0) * 255.0).round() as u8;
        format!("#{:02X}{:02X}{:02X}", r, g, b)
    }

    #[inline]
    pub fn grayscale(self) -> Self {
        let tone = clamp_f32(0.2126 * self.r + 0.7152 * self.g + 0.0722 * self.b, 0.0, 1.0);
        Self::new(tone, tone, tone)
    }

    #[inline]
    pub const fn to_vec4(self) -> [f32; 4] {
        [self.r, self.g, self.b, 1.0]
    }

    #[inline]
    pub fn srgb_to_linear(c: f32) -> f32 {
        let v = clamp_f32(c, 0.0, 1.0);
        if v <= 0.04045 {
            v / 12.92
        } else {
            ((v + 0.055) / 1.055).powf(2.4)
        }
    }

    #[inline]
    pub fn linear_to_srgb(c: f32) -> f32 {
        let v = clamp_f32(c, 0.0, 1.0);
        if v <= 0.0031308 {
            12.92 * v
        } else {
            1.055 * v.powf(1.0 / 2.4) - 0.055
        }
    }

    pub fn to_lab(self) -> LabColor {
        let lr = Self::srgb_to_linear(self.r);
        let lg = Self::srgb_to_linear(self.g);
        let lb = Self::srgb_to_linear(self.b);

        let x = 0.4124564 * lr + 0.3575761 * lg + 0.1804375 * lb;
        let y = 0.2126729 * lr + 0.7151522 * lg + 0.0721750 * lb;
        let z = 0.0193339 * lr + 0.1191920 * lg + 0.9503041 * lb;

        let lab_f = |t: f32| -> f32 {
            if t > LAB_EPSILON {
                t.cbrt()
            } else {
                (LAB_KAPPA * t + 16.0) / 116.0
            }
        };

        let fx = lab_f(x / D65_XN);
        let fy = lab_f(y / D65_YN);
        let fz = lab_f(z / D65_ZN);

        LabColor {
            l: clamp_f32(116.0 * fy - 16.0, 0.0, 100.0),
            a: 500.0 * (fx - fy),
            b: 200.0 * (fy - fz),
        }
    }

    pub fn from_lab(lab: LabColor) -> (Self, bool) {
        let fy = (lab.l + 16.0) / 116.0;
        let fx = lab.a / 500.0 + fy;
        let fz = fy - lab.b / 200.0;

        let fx3 = fx * fx * fx;
        let fz3 = fz * fz * fz;

        let xr = if fx3 > LAB_EPSILON {
            fx3
        } else {
            (116.0 * fx - 16.0) / LAB_KAPPA
        };
        let yr = if lab.l > (LAB_KAPPA * LAB_EPSILON) {
            fy * fy * fy
        } else {
            lab.l / LAB_KAPPA
        };
        let zr = if fz3 > LAB_EPSILON {
            fz3
        } else {
            (116.0 * fz - 16.0) / LAB_KAPPA
        };

        let x = xr * D65_XN;
        let y = yr * D65_YN;
        let z = zr * D65_ZN;

        let lr = 3.2404542 * x - 1.5371385 * y - 0.4985314 * z;
        let lg = -0.9692660 * x + 1.8760108 * y + 0.0415560 * z;
        let lb = 0.0556434 * x - 0.2040259 * y + 1.0572252 * z;

        let in_gamut = (-0.0005..=1.0005).contains(&lr)
            && (-0.0005..=1.0005).contains(&lg)
            && (-0.0005..=1.0005).contains(&lb);

        (
            Self::new(
                Self::linear_to_srgb(lr),
                Self::linear_to_srgb(lg),
                Self::linear_to_srgb(lb),
            ),
            in_gamut,
        )
    }

    pub fn to_hsl(self) -> HslColor {
        let r = clamp_f32(self.r, 0.0, 1.0);
        let g = clamp_f32(self.g, 0.0, 1.0);
        let b = clamp_f32(self.b, 0.0, 1.0);
        let max_c = r.max(g.max(b));
        let min_c = r.min(g.min(b));
        let delta = max_c - min_c;
        let l = (max_c + min_c) * 0.5;
        let mut h = 0.0f32;
        let mut s = 0.0f32;
        if delta > 1e-6 {
            s = if l > 0.5 {
                delta / (2.0 - max_c - min_c).max(1e-6)
            } else {
                delta / (max_c + min_c).max(1e-6)
            };
            if max_c == r {
                h = (g - b) / delta + if g < b { 6.0 } else { 0.0 };
            } else if max_c == g {
                h = (b - r) / delta + 2.0;
            } else {
                h = (r - g) / delta + 4.0;
            }
            h *= 60.0;
        }
        HslColor {
            h: clamp_f32(h, 0.0, 360.0),
            s: clamp_f32(s * 100.0, 0.0, 100.0),
            l: clamp_f32(l * 100.0, 0.0, 100.0),
        }
    }

    pub fn from_hsl(hsl: HslColor) -> Self {
        let mut h = hsl.h % 360.0;
        if h < 0.0 {
            h += 360.0;
        }
        let s = clamp_f32(hsl.s, 0.0, 100.0) / 100.0;
        let l = clamp_f32(hsl.l, 0.0, 100.0) / 100.0;
        if s <= 1e-6 {
            return Self::new(l, l, l);
        }
        let q = if l < 0.5 {
            l * (1.0 + s)
        } else {
            l + s - l * s
        };
        let p = 2.0 * l - q;
        let hk = h / 360.0;

        let hue_to_channel = |mut t: f32| -> f32 {
            if t < 0.0 {
                t += 1.0;
            }
            if t > 1.0 {
                t -= 1.0;
            }
            if t < 1.0 / 6.0 {
                return p + (q - p) * 6.0 * t;
            }
            if t < 0.5 {
                return q;
            }
            if t < 2.0 / 3.0 {
                return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
            }
            p
        };

        Self::new(
            hue_to_channel(hk + 1.0 / 3.0),
            hue_to_channel(hk),
            hue_to_channel(hk - 1.0 / 3.0),
        )
    }

    pub fn to_hsv(self) -> HsvColor {
        let r = clamp_f32(self.r, 0.0, 1.0);
        let g = clamp_f32(self.g, 0.0, 1.0);
        let b = clamp_f32(self.b, 0.0, 1.0);
        let max_c = r.max(g.max(b));
        let min_c = r.min(g.min(b));
        let delta = max_c - min_c;
        let v = max_c;
        let s = if max_c > 1e-6 { delta / max_c } else { 0.0 };
        let mut h = 0.0f32;
        if delta > 1e-6 {
            if max_c == r {
                h = (g - b) / delta + if g < b { 6.0 } else { 0.0 };
            } else if max_c == g {
                h = (b - r) / delta + 2.0;
            } else {
                h = (r - g) / delta + 4.0;
            }
            h /= 6.0;
        }
        HsvColor {
            h: clamp_f32(h, 0.0, 1.0),
            s: clamp_f32(s, 0.0, 1.0),
            v: clamp_f32(v, 0.0, 1.0),
        }
    }

    pub fn from_hsv(hsv: HsvColor) -> Self {
        let mut h = hsv.h % 1.0;
        if h < 0.0 {
            h += 1.0;
        }
        let s = clamp_f32(hsv.s, 0.0, 1.0);
        let v = clamp_f32(hsv.v, 0.0, 1.0);
        if s <= 1e-6 {
            return Self::new(v, v, v);
        }
        let h6 = h * 6.0;
        let sector = (h6.floor() as i32).rem_euclid(6);
        let f = h6 - h6.floor();
        let p = v * (1.0 - s);
        let q = v * (1.0 - s * f);
        let t = v * (1.0 - s * (1.0 - f));
        match sector {
            0 => Self::new(v, t, p),
            1 => Self::new(q, v, p),
            2 => Self::new(p, v, t),
            3 => Self::new(p, q, v),
            4 => Self::new(t, p, v),
            _ => Self::new(v, p, q),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum ColorPalettePreset {
    Inkstone,
    Nature,
    Grayscale,
    Custom,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PaletteSwatchJson {
    pub name: String,
    pub hex: String,
    pub r: f32,
    pub g: f32,
    pub b: f32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PalettePresetJson {
    pub id: String,
    pub title: String,
    pub swatches: Vec<PaletteSwatchJson>,
}

impl ColorPalettePreset {
    pub const ALL: [Self; 4] = [Self::Inkstone, Self::Nature, Self::Grayscale, Self::Custom];

    pub fn id(self) -> &'static str {
        match self {
            Self::Inkstone => "inkstone",
            Self::Nature => "nature",
            Self::Grayscale => "grayscale",
            Self::Custom => "custom",
        }
    }

    pub fn title(self) -> &'static str {
        match self {
            Self::Inkstone => "砚绘经典",
            Self::Nature => "自然写生",
            Self::Grayscale => "灰度明度",
            Self::Custom => "自定色板",
        }
    }

    pub fn swatches(self) -> &'static [(&'static str, u32)] {
        match self {
            Self::Inkstone => &[
                ("墨黑", 0x1F2421),
                ("松烟", 0x364D56),
                ("暖白", 0xF3EDE1),
                ("宣纸", 0xE7DFCE),
                ("镉黄", 0xF2BE43),
                ("藤黄", 0xE39B2D),
                ("朱砂", 0xD64E51),
                ("胭脂", 0xA4374C),
                ("紫罗兰", 0x87589B),
                ("花青", 0x2F4E78),
                ("群青", 0x395BB2),
                ("石青", 0x4E86C6),
                ("石绿", 0x299387),
                ("竹青", 0x5D8F68),
                ("赭石", 0x93644D),
                ("焦茶", 0x5B3E31),
            ],
            Self::Nature => &[
                ("晴空", 0x76B3DE),
                ("湖蓝", 0x3C7FA6),
                ("深海", 0x1E4663),
                ("雾灰", 0x98A8B3),
                ("嫩芽", 0xA8C968),
                ("苔藓", 0x6D8C4A),
                ("松针", 0x2F5238),
                ("橄榄", 0x7F7D3E),
                ("向日葵", 0xF5C742),
                ("杏橙", 0xE88A3E),
                ("陶土", 0xC45D3B),
                ("秋枫", 0x8C3626),
                ("沙丘", 0xDCC6A0),
                ("卡其", 0xB3936A),
                ("树皮", 0x6F513B),
                ("岩灰", 0x4E4A45),
            ],
            Self::Grayscale => &[
                ("纯黑", 0x000000),
                ("90% 灰", 0x1A1A1A),
                ("80% 灰", 0x333333),
                ("70% 灰", 0x4D4D4D),
                ("60% 灰", 0x666666),
                ("50% 灰", 0x808080),
                ("40% 灰", 0x999999),
                ("30% 灰", 0xB3B3B3),
                ("20% 灰", 0xCCCCCC),
                ("10% 灰", 0xE5E5E5),
                ("5% 灰", 0xF2F2F2),
                ("纯白", 0xFFFFFF),
                ("冷灰深", 0x3E464D),
                ("冷灰浅", 0xC8D0D6),
                ("暖灰深", 0x4C463F),
                ("暖灰浅", 0xD8D1C7),
            ],
            Self::Custom => &[],
        }
    }

    pub fn all_json() -> String {
        let items: Vec<PalettePresetJson> = Self::ALL
            .iter()
            .map(|preset| PalettePresetJson {
                id: preset.id().to_string(),
                title: preset.title().to_string(),
                swatches: preset
                    .swatches()
                    .iter()
                    .map(|&(name, hex)| {
                        let c = InkColor::from_hex(hex);
                        PaletteSwatchJson {
                            name: name.to_string(),
                            hex: format!("#{:06X}", hex),
                            r: c.r,
                            g: c.g,
                            b: c.b,
                        }
                    })
                    .collect(),
            })
            .collect();
        serde_json::to_string(&items).unwrap_or_else(|_| "[]".to_string())
    }
}
