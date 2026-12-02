//! Gradient stops, factory presets, 1024-entry color ramp interpolation, and JSON metadata.
//! Exact port of `Gradient.swift`.

use serde::{Deserialize, Serialize};

use crate::color::InkColor;
use crate::types::{clamp_f32, PointF};

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct GradientStop {
    pub position: f32,
    pub color: InkColor,
    pub opacity: f32,
}

impl GradientStop {
    pub const fn new(position: f32, color: InkColor, opacity: f32) -> Self {
        Self {
            position,
            color,
            opacity,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
pub enum GradientPreset {
    #[default]
    Colors,
    Transparent,
    Mist,
    Tide,
    Dusk,
    Jade,
    Violet,
    Amber,
}

impl GradientPreset {
    pub const ALL: [Self; 8] = [
        Self::Colors,
        Self::Transparent,
        Self::Mist,
        Self::Tide,
        Self::Dusk,
        Self::Jade,
        Self::Violet,
        Self::Amber,
    ];

    pub fn id(self) -> &'static str {
        match self {
            Self::Colors => "colors",
            Self::Transparent => "transparent",
            Self::Mist => "mist",
            Self::Tide => "tide",
            Self::Dusk => "dusk",
            Self::Jade => "jade",
            Self::Violet => "violet",
            Self::Amber => "amber",
        }
    }

    pub fn title(self) -> &'static str {
        match self {
            Self::Colors => "前景到背景",
            Self::Transparent => "前景到透明",
            Self::Mist => "松烟",
            Self::Tide => "潮汐",
            Self::Dusk => "落霞",
            Self::Jade => "青瓷",
            Self::Violet => "暮紫",
            Self::Amber => "琥珀",
        }
    }

    pub fn stops(self, foreground: InkColor, background: InkColor) -> Vec<GradientStop> {
        self.stops_with_transparency(foreground, background, false, false)
    }

    /// Halo-free gradient stops supporting transparent foreground/background slots (Trap #6):
    /// single-end transparent borrows the opaque end's RGB to avoid gray/dark haloing;
    /// dual-transparent produces all-zero opacity stops (rejected cleanly by `apply_gradient`).
    pub fn stops_with_transparency(
        self,
        foreground: InkColor,
        background: InkColor,
        foreground_transparent: bool,
        background_transparent: bool,
    ) -> Vec<GradientStop> {
        let hexes: &[u32] = match self {
            Self::Colors => {
                return match (foreground_transparent, background_transparent) {
                    (false, false) => vec![
                        GradientStop::new(0.0, foreground, 1.0),
                        GradientStop::new(1.0, background, 1.0),
                    ],
                    (true, false) => vec![
                        GradientStop::new(0.0, background, 0.0),
                        GradientStop::new(1.0, background, 1.0),
                    ],
                    (false, true) => vec![
                        GradientStop::new(0.0, foreground, 1.0),
                        GradientStop::new(1.0, foreground, 0.0),
                    ],
                    (true, true) => vec![
                        GradientStop::new(0.0, foreground, 0.0),
                        GradientStop::new(1.0, background, 0.0),
                    ],
                };
            }
            Self::Transparent => {
                let start_opacity = if foreground_transparent { 0.0 } else { 1.0 };
                return vec![
                    GradientStop::new(0.0, foreground, start_opacity),
                    GradientStop::new(1.0, foreground, 0.0),
                ];
            }
            Self::Mist => &[0x151E27, 0x627A80, 0xE9E4D5],
            Self::Tide => &[0x142B46, 0x2B7777, 0x81B3A3, 0xF5E7BB],
            Self::Dusk => &[0x382849, 0xA54E69, 0xFF996A, 0xFFDF9B],
            Self::Jade => &[0x173B37, 0x5A957D, 0xD9E4C8],
            Self::Violet => &[0x242143, 0x654B8A, 0xCFA7CF, 0xFAEAF1],
            Self::Amber => &[0x3D2630, 0xB36237, 0xEAB864, 0xFFF0CD],
        };
        let denom = (hexes.len() - 1) as f32;
        hexes
            .iter()
            .enumerate()
            .map(|(i, &hex)| GradientStop::new(i as f32 / denom, InkColor::from_hex(hex), 1.0))
            .collect()
    }

    pub fn all_json() -> String {
        #[derive(Serialize)]
        struct StopJson {
            position: f32,
            r: f32,
            g: f32,
            b: f32,
            opacity: f32,
        }
        #[derive(Serialize)]
        struct PresetJson {
            id: String,
            title: String,
            dynamic: bool,
            stops: Vec<StopJson>,
        }
        let fg = InkColor::from_hex(0x364d56);
        let bg = InkColor::WHITE;
        let list: Vec<PresetJson> = Self::ALL
            .iter()
            .map(|&preset| PresetJson {
                id: preset.id().to_string(),
                title: preset.title().to_string(),
                dynamic: matches!(preset, Self::Colors | Self::Transparent),
                stops: preset
                    .stops(fg, bg)
                    .into_iter()
                    .map(|s| StopJson {
                        position: s.position,
                        r: s.color.r,
                        g: s.color.g,
                        b: s.color.b,
                        opacity: s.opacity,
                    })
                    .collect(),
            })
            .collect();
        serde_json::to_string(&list).unwrap_or_else(|_| "[]".to_string())
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(i32)]
pub enum GradientShape {
    #[default]
    Linear = 0,
    Radial = 1,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum GradientOperation {
    Fill {
        from: PointF,
        to: PointF,
        shape: GradientShape,
    },
    Map,
}

#[derive(Debug, Clone, PartialEq)]
pub struct ColorGradient {
    pub stops: Vec<GradientStop>,
    pub reversed: bool,
}

impl ColorGradient {
    pub const TABLE_SIZE: usize = 1024;

    pub fn new(mut stops: Vec<GradientStop>, reversed: bool) -> Self {
        stops.sort_by(|a, b| a.position.total_cmp(&b.position));
        Self { stops, reversed }
    }

    pub fn color_at(&self, position: f32) -> [f32; 4] {
        if self.stops.is_empty() {
            return [0.0, 0.0, 0.0, 0.0];
        }
        let t = if self.reversed {
            1.0 - position
        } else {
            position
        };
        let end = self.stops.iter().position(|s| s.position >= t);
        let Some(end) = end else {
            return Self::stop_vec(self.stops.last().unwrap());
        };
        if end == 0 {
            return Self::stop_vec(&self.stops[0]);
        }
        let low = &self.stops[end - 1];
        let high = &self.stops[end];
        let span = high.position - low.position;
        let fraction = if span > 1e-6 {
            clamp_f32((t - low.position) / span, 0.0, 1.0)
        } else {
            0.0
        };
        let a = Self::stop_vec(low);
        let b = Self::stop_vec(high);
        let mixed = [
            a[0] * (1.0 - fraction) + b[0] * fraction,
            a[1] * (1.0 - fraction) + b[1] * fraction,
            a[2] * (1.0 - fraction) + b[2] * fraction,
            a[3] * (1.0 - fraction) + b[3] * fraction,
        ];
        if (a[3] - b[3]).abs() > 1e-6 && mixed[3] > 0.0 {
            let wa = a[3] * (1.0 - fraction);
            let wb = b[3] * fraction;
            let inv_w = 1.0 / mixed[3];
            [
                (a[0] * wa + b[0] * wb) * inv_w,
                (a[1] * wa + b[1] * wb) * inv_w,
                (a[2] * wa + b[2] * wb) * inv_w,
                mixed[3],
            ]
        } else {
            mixed
        }
    }

    pub fn build_table(&self, grayscale: bool) -> Vec<[f32; 4]> {
        let denom = (Self::TABLE_SIZE - 1) as f32;
        (0..Self::TABLE_SIZE)
            .map(|i| {
                let c = self.color_at(i as f32 / denom);
                if grayscale {
                    let g = InkColor::new(c[0], c[1], c[2]).grayscale().r;
                    [g, g, g, c[3]]
                } else {
                    c
                }
            })
            .collect()
    }

    #[inline]
    fn stop_vec(stop: &GradientStop) -> [f32; 4] {
        [
            stop.color.r,
            stop.color.g,
            stop.color.b,
            clamp_f32(stop.opacity, 0.0, 1.0),
        ]
    }
}
