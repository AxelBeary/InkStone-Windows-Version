//! Canvas specifications, defaults, and template catalog matching `CanvasSpec.swift`.

use serde::{Deserialize, Serialize};

use crate::types::{CanvasColorSpace, MAX_CANVAS_SIDE};

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct CanvasSpec {
    pub title: String,
    pub width: u32,
    pub height: u32,
    pub dpi: u32,
    pub color_space: CanvasColorSpace,
    pub paper: bool,
}

impl Default for CanvasSpec {
    fn default() -> Self {
        Self {
            title: "未命名作品".to_string(),
            width: 3000,
            height: 4000,
            dpi: 300,
            color_space: CanvasColorSpace::DisplayP3,
            paper: true,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct CanvasPreset {
    pub id: String,
    pub title: String,
    pub category: String,
    pub width: u32,
    pub height: u32,
    pub dpi: u32,
    pub color_space: CanvasColorSpace,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct CanvasTemplateGroup {
    pub id: String,
    pub title: String,
    pub presets: Vec<CanvasPreset>,
    pub shows_dimensions: bool,
}

impl CanvasPreset {
    pub fn defaults(screen_width_px: u32, screen_height_px: u32) -> Vec<Self> {
        let sw = if screen_width_px > 0 {
            screen_width_px.clamp(1, MAX_CANVAS_SIDE)
        } else {
            2560
        };
        let sh = if screen_height_px > 0 {
            screen_height_px.clamp(1, MAX_CANVAS_SIDE)
        } else {
            1600
        };

        vec![
            Self {
                id: "screen".into(),
                title: "屏幕尺寸".into(),
                category: "屏幕".into(),
                width: sw,
                height: sh,
                dpi: 144,
                color_space: CanvasColorSpace::DisplayP3,
            },
            Self {
                id: "illustration-portrait".into(),
                title: "插画竖版".into(),
                category: "插画".into(),
                width: 3000,
                height: 4000,
                dpi: 300,
                color_space: CanvasColorSpace::DisplayP3,
            },
            Self {
                id: "illustration-landscape".into(),
                title: "插画横版".into(),
                category: "插画".into(),
                width: 4000,
                height: 3000,
                dpi: 300,
                color_space: CanvasColorSpace::DisplayP3,
            },
            Self {
                id: "square".into(),
                title: "方形画稿".into(),
                category: "插画".into(),
                width: 2400,
                height: 2400,
                dpi: 300,
                color_space: CanvasColorSpace::DisplayP3,
            },
            Self {
                id: "4k-widescreen".into(),
                title: "4K 宽屏".into(),
                category: "屏幕".into(),
                width: 3840,
                height: 2160,
                dpi: 144,
                color_space: CanvasColorSpace::DisplayP3,
            },
            Self {
                id: "a4-print".into(),
                title: "A4 印刷".into(),
                category: "印刷".into(),
                width: 2480,
                height: 3508,
                dpi: 300,
                color_space: CanvasColorSpace::AdobeRgb,
            },
            Self {
                id: "social-portrait".into(),
                title: "社媒竖版".into(),
                category: "社媒".into(),
                width: 1242,
                height: 1660,
                dpi: 144,
                color_space: CanvasColorSpace::SRgb,
            },
        ]
    }

    pub fn template_groups(screen_width_px: u32, screen_height_px: u32) -> Vec<CanvasTemplateGroup> {
        let base = Self::defaults(screen_width_px, screen_height_px);
        let find = |id: &str| base.iter().find(|p| p.id == id).cloned();

        let story_vertical = Self {
            id: "story-vertical".into(),
            title: "竖屏故事".into(),
            category: "社媒".into(),
            width: 1080,
            height: 1920,
            dpi: 144,
            color_space: CanvasColorSpace::SRgb,
        };
        let sketchbook = Self {
            id: "sketchbook".into(),
            title: "速写本".into(),
            category: "插画".into(),
            width: 2732,
            height: 2048,
            dpi: 264,
            color_space: CanvasColorSpace::DisplayP3,
        };
        let a3_print = Self {
            id: "a3-print".into(),
            title: "A3 印刷".into(),
            category: "印刷".into(),
            width: 3508,
            height: 4961,
            dpi: 300,
            color_space: CanvasColorSpace::AdobeRgb,
        };
        let postcard = Self {
            id: "postcard".into(),
            title: "明信片".into(),
            category: "印刷".into(),
            width: 1748,
            height: 1240,
            dpi: 300,
            color_space: CanvasColorSpace::AdobeRgb,
        };
        let full_hd = Self {
            id: "fhd-screen".into(),
            title: "1080p 屏幕".into(),
            category: "屏幕".into(),
            width: 1920,
            height: 1080,
            dpi: 72,
            color_space: CanvasColorSpace::SRgb,
        };

        let mut default_group = Vec::new();
        if let Some(p) = find("illustration-portrait") {
            default_group.push(p);
        }
        if let Some(p) = find("screen") {
            default_group.push(p);
        }

        let mut creative = Vec::new();
        if let Some(p) = find("illustration-landscape") {
            creative.push(p);
        }
        if let Some(p) = find("square") {
            creative.push(p);
        }
        creative.push(sketchbook);
        if let Some(p) = find("social-portrait") {
            creative.push(p);
        }
        creative.push(story_vertical);

        let mut print_screen = Vec::new();
        if let Some(p) = find("a4-print") {
            print_screen.push(p);
        }
        print_screen.push(a3_print);
        print_screen.push(postcard);
        if let Some(p) = find("4k-widescreen") {
            print_screen.push(p);
        }
        print_screen.push(full_hd);

        vec![
            CanvasTemplateGroup {
                id: "default".into(),
                title: "默认画布".into(),
                presets: default_group,
                shows_dimensions: true,
            },
            CanvasTemplateGroup {
                id: "creative".into(),
                title: "常用创作".into(),
                presets: creative,
                shows_dimensions: false,
            },
            CanvasTemplateGroup {
                id: "print-screen".into(),
                title: "印刷与屏幕".into(),
                presets: print_screen,
                shows_dimensions: false,
            },
        ]
    }

    pub fn templates_json(screen_width_px: u32, screen_height_px: u32) -> String {
        let groups = Self::template_groups(screen_width_px, screen_height_px);
        serde_json::to_string(&groups).unwrap_or_else(|_| "[]".to_string())
    }
}
