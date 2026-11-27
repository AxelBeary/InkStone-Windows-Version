//! Factory brush catalog (all 11 presets) and exact arc-length `StrokeSampler`.
//! Ported from `BrushCatalog.swift`, `BrushPreview.swift`, and `Types.swift`.

use serde::{Deserialize, Serialize};

use crate::types::{
    clamp_f32, clamp_f64, BrushFamily, BrushProfile, BrushSettings, BrushTipShape, CharcoalGrain,
    Dab, PointF, Sample, Tool,
};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
#[repr(i32)]
pub enum BrushPresetGroup {
    Painting = 0,
    Sketching = 1,
    Texture = 2,
    Custom = 3,
}

impl BrushPresetGroup {
    pub const ALL: [Self; 4] = [Self::Painting, Self::Sketching, Self::Texture, Self::Custom];

    pub fn title(self) -> &'static str {
        match self {
            Self::Painting => "厚涂",
            Self::Sketching => "素描",
            Self::Texture => "质感",
            Self::Custom => "自定义",
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct BrushRecipe {
    pub brush: BrushFamily,
    pub profile: BrushProfile,
    pub size: f32,
    pub opacity: f32,
    pub pigment: bool,
}

impl BrushRecipe {
    pub fn from_settings(settings: &BrushSettings) -> Self {
        Self {
            brush: settings.brush,
            profile: settings.profile(),
            size: settings.size,
            opacity: settings.opacity,
            pigment: settings.pigment,
        }
    }

    pub fn apply_to(&self, settings: &mut BrushSettings) {
        settings.brush = self.brush;
        settings.set_profile(self.profile);
        settings.size = self.size;
        settings.opacity = self.opacity;
        settings.pigment = self.pigment;
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct BrushPreset {
    pub id: String,
    pub title: String,
    pub group: BrushPresetGroup,
    pub recipe: BrushRecipe,
}

pub struct BrushCatalog;

impl BrushCatalog {
    fn make(
        id: &str,
        group: BrushPresetGroup,
        brush: BrushFamily,
        title: Option<&str>,
        size: Option<f32>,
        opacity: f32,
        pigment: bool,
        configure: impl FnOnce(&mut BrushProfile),
    ) -> BrushPreset {
        let mut settings = BrushSettings {
            brush,
            size: size.unwrap_or_else(|| brush.default_size()),
            opacity,
            pigment,
            ..BrushSettings::default()
        };
        let mut profile = settings.profile();
        configure(&mut profile);
        settings.set_profile(profile);
        BrushPreset {
            id: id.to_string(),
            title: title.unwrap_or_else(|| brush.title()).to_string(),
            group,
            recipe: BrushRecipe::from_settings(&settings),
        }
    }

    pub fn default_preset() -> BrushPreset {
        Self::make(
            "nineteen",
            BrushPresetGroup::Painting,
            BrushFamily::Nineteen,
            None,
            None,
            1.0,
            true,
            |_| {},
        )
    }

    pub fn factory() -> Vec<BrushPreset> {
        vec![
            // 厚涂 (Painting)
            Self::default_preset(),
            Self::make(
                "hard-round",
                BrushPresetGroup::Painting,
                BrushFamily::Hard,
                None,
                None,
                1.0,
                true,
                |_| {},
            ),
            Self::make(
                "flat",
                BrushPresetGroup::Painting,
                BrushFamily::Hard,
                Some("扁平刷"),
                Some(56.0),
                1.0,
                true,
                |p| {
                    p.tip_shape = BrushTipShape::Flat;
                    p.hardness = 0.96;
                    p.roundness = 0.37;
                    p.angle = 343.0;
                    p.spacing = 0.052;
                    p.flow = 0.66;
                    p.size_pressure_min = 0.50;
                    p.pressure_flow_enabled = true;
                    p.flow_pressure_min = 0.34;
                },
            ),
            Self::make(
                "bristle",
                BrushPresetGroup::Painting,
                BrushFamily::Bristle,
                None,
                None,
                1.0,
                true,
                |_| {},
            ),
            Self::make(
                "airbrush",
                BrushPresetGroup::Painting,
                BrushFamily::Air,
                None,
                None,
                1.0,
                true,
                |_| {},
            ),
            // 素描 (Sketching)
            Self::make(
                "graphite-2h",
                BrushPresetGroup::Sketching,
                BrushFamily::Pencil,
                Some("2H 结构铅笔"),
                Some(5.0),
                0.73,
                false,
                |p| {
                    p.hardness = 0.94;
                    p.roundness = 0.97;
                    p.spacing = 0.09;
                    p.flow = 0.26;
                    p.size_pressure_min = 0.58;
                    p.size_pressure_curve = 0.82;
                    p.flow_pressure_min = 0.17;
                    p.flow_pressure_curve = 1.30;
                    p.follow_direction = false;
                    p.tilt_enabled = false;
                    p.grain = CharcoalGrain {
                        intensity: 0.34,
                        size: 1.0,
                    };
                },
            ),
            Self::make(
                "graphite",
                BrushPresetGroup::Sketching,
                BrushFamily::Pencil,
                None,
                None,
                1.0,
                false,
                |p| {
                    p.grain = CharcoalGrain {
                        intensity: 0.55,
                        size: 1.0,
                    };
                    p.flow = 0.38;
                    p.flow_pressure_curve = 1.14;
                },
            ),
            Self::make(
                "graphite-6b",
                BrushPresetGroup::Sketching,
                BrushFamily::Pencil,
                Some("6B 石墨侧锋"),
                Some(18.0),
                1.0,
                false,
                |p| {
                    p.hardness = 0.57;
                    p.roundness = 0.74;
                    p.spacing = 0.10;
                    p.flow = 0.56;
                    p.size_pressure_min = 0.48;
                    p.size_pressure_curve = 0.84;
                    p.flow_pressure_min = 0.28;
                    p.flow_pressure_curve = 0.90;
                    p.grain = CharcoalGrain {
                        intensity: 0.67,
                        size: 1.2,
                    };
                },
            ),
            // 质感 (Texture)
            Self::make(
                "soft-charcoal",
                BrushPresetGroup::Texture,
                BrushFamily::Pencil,
                Some("软炭条"),
                Some(32.0),
                1.0,
                false,
                |p| {
                    p.hardness = 0.74;
                    p.roundness = 0.78;
                    p.spacing = 0.12;
                    p.flow = 0.49;
                    p.size_pressure_min = 0.36;
                    p.size_pressure_curve = 0.82;
                    p.flow_pressure_min = 0.25;
                    p.flow_pressure_curve = 1.15;
                    p.grain = CharcoalGrain {
                        intensity: 0.96,
                        size: 2.0,
                    };
                },
            ),
            Self::make(
                "dry-pastel",
                BrushPresetGroup::Texture,
                BrushFamily::Pencil,
                Some("干粉彩"),
                Some(42.0),
                0.90,
                false,
                |p| {
                    p.hardness = 0.67;
                    p.roundness = 0.55;
                    p.spacing = 0.11;
                    p.flow = 0.64;
                    p.size_pressure_min = 0.62;
                    p.size_pressure_curve = 0.78;
                    p.flow_pressure_min = 0.45;
                    p.flow_pressure_curve = 0.82;
                    p.grain = CharcoalGrain {
                        intensity: 0.74,
                        size: 3.3,
                    };
                },
            ),
            Self::make(
                "dry-bristle",
                BrushPresetGroup::Texture,
                BrushFamily::Bristle,
                Some("干扫鬃毛"),
                Some(54.0),
                1.0,
                true,
                |p| {
                    p.hardness = 0.78;
                    p.roundness = 0.73;
                    p.spacing = 0.145;
                    p.flow = 0.31;
                    p.size_pressure_min = 0.63;
                    p.flow_pressure_min = 0.13;
                    p.flow_pressure_curve = 1.21;
                },
            ),
        ]
    }

    pub fn factory_preset_for(brush: BrushFamily) -> BrushPreset {
        let id = match brush {
            BrushFamily::Hard => "hard-round",
            BrushFamily::Air => "airbrush",
            BrushFamily::Nineteen => "nineteen",
            BrushFamily::Bristle => "bristle",
            BrushFamily::Pencil => "graphite",
        };
        Self::factory()
            .into_iter()
            .find(|p| p.id == id)
            .unwrap_or_else(Self::default_preset)
    }

    pub fn find_factory(id: &str) -> Option<BrushPreset> {
        Self::factory().into_iter().find(|p| p.id == id)
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct BrushPreviewKey {
    pub brush: BrushFamily,
    pub profile: BrushProfile,
    pub size: f32,
    pub opacity: f32,
}

impl BrushPreviewKey {
    pub fn new(settings: &BrushSettings, height: u32) -> Self {
        Self {
            brush: settings.brush,
            profile: settings.profile(),
            size: clamp_f32(settings.size, 8.0, (height as f32) * 0.72),
            opacity: settings.opacity.max(0.25),
        }
    }
}

/// Arc-length phase persists across event and display batches so 30 Hz and 120 Hz
/// input produce identical dab spacing and dynamics.
#[derive(Debug, Clone)]
pub struct StrokeSampler {
    pub settings: BrushSettings,
    pub tool: Tool,
    profile: BrushProfile,
    previous: Option<Sample>,
    initial_sample: Option<Sample>,
    smoothed_point: Option<PointF>,
    last_dab_time: Option<f64>,
    remaining: f64,
    last_angle: f32,
}

impl StrokeSampler {
    pub fn new(settings: BrushSettings, tool: Tool) -> Self {
        let profile = settings.stroke_profile(tool);
        Self {
            settings,
            tool,
            profile,
            previous: None,
            initial_sample: None,
            smoothed_point: None,
            last_dab_time: None,
            remaining: 0.0,
            last_angle: 0.0,
        }
    }

    pub fn last_angle(&self) -> f32 {
        self.last_angle
    }

    fn dab(&self, s: Sample, angle: f32, elapsed: f64) -> Dab {
        let p = clamp_f32(s.pressure, 0.001, 1.0);
        let brush = if self.tool == Tool::Eraser {
            BrushFamily::Hard
        } else {
            self.settings.brush
        };
        let (mut width, mut aspect) = self.profile.tip_scale(brush, p, s.tilt);
        let flow_factor = if self.profile.pressure_flow_enabled {
            self.profile.flow_pressure_min
                + (1.0 - self.profile.flow_pressure_min)
                    * p.powf(self.profile.flow_pressure_curve)
        } else {
            1.0
        };
        let mut flow = if brush == BrushFamily::Air && self.tool != Tool::Eraser {
            let rate = 0.4 + 2.4 * if self.profile.pressure_flow_enabled { p } else { 1.0 };
            clamp_f32(
                (1.0 - (-(elapsed as f32) * rate).exp()) * (self.profile.flow / 0.35),
                0.001,
                1.0,
            )
        } else if brush == BrushFamily::Nineteen && self.tool != Tool::Eraser {
            let base = clamp_f32(self.profile.flow * flow_factor, 0.01, 0.99);
            let contact = if self.profile.tip_shape == BrushTipShape::ObtuseTriangle {
                1.55
            } else {
                1.0
            };
            1.0 - (1.0 - base).powf(self.profile.spacing * contact)
        } else {
            clamp_f32(self.profile.flow * flow_factor, 0.01, 1.0)
        };

        let base_angle = self
            .profile
            .tilt_direction(s.tilt, brush)
            .unwrap_or(if self.profile.follow_direction {
                angle
            } else {
                0.0
            });
        let mut orientation = base_angle + self.profile.angle * (std::f32::consts::PI / 180.0) + s.roll;

        if self.tool == Tool::Smudge {
            width = 0.56 + 0.44 * p;
            aspect = 1.0;
            let strength = clamp_f32(self.settings.strength, 0.0, 1.0);
            let blend = strength * (1.65 - 0.65 * strength);
            let pressure = p * (1.5 - 0.5 * p);
            flow = blend * pressure;
            orientation = angle;
        }

        Dab {
            shape: [
                s.point.x,
                s.point.y,
                (self.settings.size * width * 0.5).max(0.55),
                p,
            ],
            dynamics: [orientation, aspect, flow, self.profile.hardness],
            grain_phase: 0,
            bristle_travel: 0.0,
            bristle_direction: angle,
            _pad: 0,
        }
    }

    fn spacing(&self, d: &Dab) -> f64 {
        let sp = if self.tool == Tool::Smudge {
            0.14
        } else {
            clamp_f32(self.profile.spacing, 0.02, 1.50) as f64
        };
        let mut span = (d.shape[2] * 2.0) as f64;
        if self.tool == Tool::Brush && self.profile.tip_shape == BrushTipShape::Bristle {
            let angle = d.dynamics[0] - d.bristle_direction;
            let factor = angle.cos().hypot(d.dynamics[1] * angle.sin()).max(0.48) as f64;
            span *= factor;
        }
        (span * sp).max(0.55)
    }

    fn start_dab(&mut self, s: Sample, angle: f32) -> Dab {
        let first = self.dab(s, angle, 1.0 / 60.0);
        self.last_dab_time = Some(s.time);
        self.remaining = self.spacing(&first);
        first
    }

    fn resolve_start(&mut self, angle: f32) -> Vec<Dab> {
        match self.initial_sample.take() {
            Some(initial) => vec![self.start_dab(initial, angle)],
            None => Vec::new(),
        }
    }

    pub fn input(&mut self, s: Sample) -> Vec<Dab> {
        let Some(start) = self.previous else {
            self.previous = Some(s);
            self.smoothed_point = Some(s.point);
            if self.tool == Tool::Brush
                && self.profile.follow_direction
                && self
                    .profile
                    .tilt_direction(s.tilt, self.settings.brush)
                    .is_none()
            {
                self.initial_sample = Some(s);
                return Vec::new();
            }
            let angle = self.last_angle;
            return vec![self.start_dab(s, angle)];
        };

        let mut end = s;
        let dt = clamp_f64(s.time - start.time, 0.0005, 0.25);
        end.pressure =
            start.pressure + (s.pressure - start.pressure) * (1.0 - (-dt / 0.006).exp()) as f32;

        if self.tool == Tool::Brush && self.profile.smoothing > 0.001 {
            let tau = 0.004 + (self.profile.smoothing as f64) * 0.055;
            let alpha = (1.0 - (-dt / tau).exp()) as f32;
            let prev = self.smoothed_point.unwrap_or(start.point);
            let next = PointF::new(
                prev.x + (s.point.x - prev.x) * alpha,
                prev.y + (s.point.y - prev.y) * alpha,
            );
            self.smoothed_point = Some(next);
            end.point = next;
        } else {
            self.smoothed_point = Some(end.point);
        }

        let distance = ((end.point.x - start.point.x) as f64)
            .hypot((end.point.y - start.point.y) as f64);
        self.previous = Some(end);
        if distance <= 0.0001 {
            return Vec::new();
        }

        let segment_angle = (end.point.y - start.point.y).atan2(end.point.x - start.point.x);
        let start_angle;
        if self.tool == Tool::Smudge {
            start_angle = self.last_angle;
            let turn = (segment_angle - self.last_angle)
                .sin()
                .atan2((segment_angle - self.last_angle).cos());
            self.last_angle +=
                turn * ((distance as f32) / (self.settings.size * 0.16).max(1.0)).min(1.0);
        } else {
            start_angle = segment_angle;
            self.last_angle = segment_angle;
        }

        let mut dabs = self.resolve_start(start_angle);
        let mut at = self.remaining;
        while at <= distance {
            let t = at / distance;
            let ft = t as f32;
            let roll_delta = (end.roll - start.roll)
                .sin()
                .atan2((end.roll - start.roll).cos());
            let sample = Sample {
                point: PointF::new(
                    (start.point.x as f64 + (end.point.x - start.point.x) as f64 * t) as f32,
                    (start.point.y as f64 + (end.point.y - start.point.y) as f64 * t) as f32,
                ),
                pressure: start.pressure + (end.pressure - start.pressure) * ft,
                tilt: [
                    start.tilt[0] + (end.tilt[0] - start.tilt[0]) * ft,
                    start.tilt[1] + (end.tilt[1] - start.tilt[1]) * ft,
                ],
                time: start.time + (end.time - start.time) * t,
                roll: start.roll + roll_delta * ft,
                is_eraser: s.is_eraser,
            };
            let elapsed = clamp_f64(
                sample.time - self.last_dab_time.unwrap_or(start.time),
                0.00001,
                0.25,
            );
            let d = self.dab(sample, start_angle + (self.last_angle - start_angle) * ft, elapsed);
            self.last_dab_time = Some(sample.time);
            self.remaining = self.spacing(&d);
            dabs.push(d);
            at += self.remaining;
        }
        self.remaining = at - distance;
        dabs
    }

    pub fn finish(&mut self) -> Vec<Dab> {
        self.resolve_start(0.0)
    }

    pub fn air_hold(&mut self, s: Sample, elapsed: f64) -> Vec<Dab> {
        let mut dabs = self.resolve_start(0.0);
        let dt = elapsed.clamp(0.0, 0.06);
        let prev_time = self.previous.map(|p| p.time).unwrap_or(s.time);
        let last_time = self.last_dab_time.unwrap_or(s.time);
        let next = prev_time.max(last_time) + dt;
        if let Some(prev) = &mut self.previous {
            prev.time = next;
        }
        self.last_dab_time = Some(next);
        let d = self.dab(s, self.last_angle, dt);
        dabs.push(d);
        dabs
    }
}
