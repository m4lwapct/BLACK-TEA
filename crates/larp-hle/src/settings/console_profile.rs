//! Scene settings are applied to this session's title block only.
//! A style adjusts the cost within the selected profile, never the output size.
use super::{Opt, parse};

#[derive(Clone, Copy, Debug, PartialEq)]
enum Style {
    Fps,
    Best,
    Ultra,
}

#[derive(Clone, Copy, Debug)]
struct Scene {
    low: bool,
    pro: bool,
    style: Style,
    reduced: bool,
    full: bool,
}

impl Scene {
    fn new(profile: &str, style: Style, reduced: bool, full: bool) -> Option<Self> {
        let (low, pro) = match profile {
            "series-s" => (true, false),
            "series-x" => (false, false),
            "pro-rt" => (false, true),
            "auto" => (style == Style::Fps, false),
            _ => return None,
        };
        Some(Self {
            low,
            pro,
            style,
            reduced,
            full,
        })
    }

    fn choice(self, key: &str) -> Option<&'static str> {
        let Self {
            low,
            pro,
            style,
            reduced,
            full,
        } = self;
        let fps = style == Style::Fps;
        let ultra = style == Style::Ultra;
        // Keep the low profile inexpensive even with Ultra selected. The Pro
        // profile spends more on the ray path, rather than doubling shadow maps.
        let quality = if low {
            "low"
        } else if pro && !fps {
            "ultra"
        } else if fps && !pro {
            "medium"
        } else {
            "high"
        };
        let detail = if low {
            if ultra { "medium" } else { "low" }
        } else if pro || ultra {
            "ultra"
        } else {
            quality
        };
        let lighting = if low && !fps { "medium" } else { quality };
        let shadow_rt = pro && !reduced;
        let on = |b: bool| if b { "on" } else { "off" };
        Some(match key {
            "tree_quality" | "tessellation" | "decal_quality" | "pom_quality" => detail,
            "lighting_quality" | "shadow_soft_shadows" => lighting,
            "particle_quality"
            | "subsurface_scatter_quality"
            | "fur_display_quality"
            | "water_lighting_quality"
            | "water_simulation_quality"
            | "water_surface_wave_sim_quality"
            | "water_tessellation_quality"
            | "water_quality"
            | "mirror_quality"
            | "reflection_quality"
            | "shadow_grass_shadows"
            | "shadow_alpha_shadow_quality"
            | "hair_simulation_quality"
            | "deepsurface_quality" => quality,
            "global_illumination_quality"
            | "volumetrics_quality"
            | "volumetrics_lighting_quality" => {
                if low {
                    "low"
                } else if pro && ultra {
                    "ultra"
                } else if ultra || pro {
                    "high"
                } else {
                    "medium"
                }
            }
            "texture_quality"
            | "vehicle_max_texture_quality"
            | "ped_max_texture_quality"
            | "ped_prop_max_texture_quality"
            | "weapon_max_texture_quality" => {
                if full {
                    "ultra"
                } else if low {
                    "low"
                } else if pro || !fps {
                    "ultra"
                } else {
                    "high"
                }
            }
            "texture_streaming_quality" => {
                if full || pro && ultra {
                    "ultra"
                } else if low {
                    "low"
                } else if fps && !pro {
                    "medium"
                } else {
                    "high"
                }
            }
            "max_tex_upgrades_per_frame" if full => "40",
            "vehicle_hd_count" => {
                if low {
                    if fps { "0" } else { "1" }
                } else if pro && ultra {
                    "6"
                } else if pro || ultra {
                    "4"
                } else {
                    "2"
                }
            }
            "shadow_alpha_tinted_shadows" | "shadow_particle_shadows" => on(!low && (!fps || pro)),
            "shadow_long_shadows" => on(pro || ultra && !low),
            "tree_tessellation_enabled" => on(!low && ultra),
            "bvh_quality" => {
                if pro {
                    "ultra"
                } else {
                    quality
                }
            }
            "rt_local_shadows" | "rt_directional_shadows" => {
                if shadow_rt {
                    "high"
                } else if low {
                    "low"
                } else {
                    "default"
                }
            }
            "rt_dynamic_shadows" | "rt_lod_light_shadows" => {
                if shadow_rt {
                    "on"
                } else if low {
                    "off"
                } else {
                    "default"
                }
            }
            "directional_shadow_quality" | "local_shadow_quality" => {
                if shadow_rt {
                    "low"
                } else {
                    lighting
                }
            }
            "ssro_sample_count" => {
                if low {
                    if fps { "1" } else { "2" }
                } else if pro || ultra {
                    "8"
                } else if fps {
                    "2"
                } else {
                    "4"
                }
            }
            "water_reflection_res_x" => {
                if low {
                    "512"
                } else if pro || ultra {
                    "2048"
                } else {
                    "1024"
                }
            }
            "water_reflection_res_y" => {
                if low {
                    "256"
                } else if pro || ultra {
                    "1024"
                } else {
                    "512"
                }
            }
            "water_reflection_ssr" => on(!low || ultra),
            "graphics_quality_preset" | "directional_screen_space_shadow_quality" => "default",
            _ => return None,
        })
    }

    fn apply(self, opts: &mut [Opt]) -> usize {
        let mut count = 0;
        for o in opts {
            if o.env.is_some() || o.def.at_launch() {
                continue;
            }
            let Some(value) = self.choice(o.def.key) else {
                continue;
            };
            if let Some(pick) = parse(o.def, value) {
                o.wanted = pick;
                o.running = pick;
                count += usize::from(pick.is_some());
            } else {
                tracing::warn!(key = o.def.key, value, "unknown scene setting");
            }
        }
        count
    }
}

pub(super) fn apply(opts: &mut [Opt], profile: &str) {
    let reduced = opts
        .iter()
        .any(|o| o.def.key == "rt_lod_light_shadows" && matches!(o.env, Some((_, 0.0))));
    let style = match std::env::var("BLACK_TEA_FOCUS").as_deref() {
        Ok("FPS") => Style::Fps,
        Ok("ULTRA") => Style::Ultra,
        _ => Style::Best,
    };
    let full = std::env::var("BLACK_TEA_VRAM").as_deref() == Ok("full");
    if let Some(scene) = Scene::new(profile, style, reduced, full) {
        let count = scene.apply(opts);
        println!(
            "settings       BLACK-TEA scene {profile} {style:?}: {count} overrides, reduced RT {reduced}, full VRAM {full}"
        );
    }
}

#[cfg(test)]
mod tests {
    use super::super::{BLOCK_SIZE, file, get, options, put};
    use super::*;
    use std::path::Path;

    fn sample() -> Vec<Opt> {
        let file = file::File::parse(
            "tree_quality = high\nmirror_quality = ultra\nssro_sample_count = 8\nrt_local_shadows = low\nframe_rate = 60\ndraw_scale = 100%\n",
        );
        options(Path::new("test.ini"), &file)
    }

    fn value(opts: &[Opt], key: &str) -> Option<f64> {
        opts.iter().find(|o| o.def.key == key).unwrap().written()
    }

    #[test]
    fn all_scene_combinations_resolve_to_valid_title_fields() {
        for profile in ["auto", "series-s", "series-x", "pro-rt"] {
            for style in [Style::Fps, Style::Best, Style::Ultra] {
                for reduced in [true, false] {
                    for full in [true, false] {
                        let scene = Scene::new(profile, style, reduced, full).unwrap();
                        let mut opts = sample();
                        let before = sample();
                        assert!(scene.apply(&mut opts) >= 35);
                        let mut block = [0u8; BLOCK_SIZE];
                        for (o, orig) in opts.iter().zip(before) {
                            if let Some(choice) = scene.choice(o.def.key) {
                                assert!(parse(o.def, choice).is_some(), "{choice} {}", o.def.key);
                                assert!(o.def.target.in_block());
                                if let Some(v) = o.written() {
                                    // SAFETY: these are catalog fields of the complete local block.
                                    unsafe {
                                        put(block.as_mut_ptr(), o.def.target, v);
                                        assert_eq!(get(block.as_ptr(), o.def.target), Some(v));
                                    }
                                }
                            } else {
                                assert_eq!(o.written(), orig.written());
                            }
                        }
                        if full {
                            assert_eq!(value(&opts, "max_tex_upgrades_per_frame"), Some(40.0));
                            assert_eq!(value(&opts, "texture_streaming_quality"), Some(3.0));
                        }
                        if scene.low {
                            assert_eq!(value(&opts, "reflection_quality"), Some(0.0));
                            assert!(value(&opts, "ssro_sample_count").unwrap() <= 2.0);
                            assert!(
                                opts.iter()
                                    .filter(|o| o.written() == Some(0.0)
                                        && scene.choice(o.def.key) == Some("low"))
                                    .count()
                                    >= 16
                            );
                        }
                        if scene.pro {
                            assert_eq!(
                                value(&opts, "rt_local_shadows"),
                                if reduced { None } else { Some(2.0) }
                            );
                            assert!(value(&opts, "mirror_quality") >= Some(2.0));
                        }
                    }
                }
            }
        }
    }
    #[test]
    fn style_and_console_are_independent() {
        for profile in ["series-s", "series-x", "pro-rt", "auto"] {
            let results = [Style::Fps, Style::Best, Style::Ultra].map(|style| {
                let mut opts = sample();
                Scene::new(profile, style, false, false)
                    .unwrap()
                    .apply(&mut opts);
                opts.iter().map(Opt::written).collect::<Vec<_>>()
            });
            assert_ne!(results[0], results[1]);
            assert_ne!(results[1], results[2]);
        }
        assert!(Scene::new("other", Style::Best, false, false).is_none());
    }
}
