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
    row: [&'static str; 12],
    enhanced: bool,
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
        let id = match style {
            Style::Fps => "FPS",
            Style::Best => "BEST",
            Style::Ultra => "ULTRA",
        };
        let row = include_str!("scenes.tsv")
            .lines()
            .filter(|line| !line.starts_with('#'))
            .filter_map(|line| {
                <[&str; 12]>::try_from(line.split_whitespace().collect::<Vec<_>>()).ok()
            })
            .find(|r| r[0] == profile && r[1] == id)?;
        Some(Self {
            row,
            enhanced: false,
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
            enhanced,
            row,
        } = self;
        let fps = style == Style::Fps;
        let ultra = style == Style::Ultra;
        let [
            _,
            _,
            quality,
            lighting,
            atmos,
            detail,
            cars,
            surface,
            samples,
            boosted,
            width,
            boosted_width,
        ] = row;
        // The Series S renderer has a matched set of moving-caster, BVH and
        // filtering defaults. Forcing the dynamic or particle bits off can
        // remove a caster when it changes state. Auto also uses S below Ultra.
        let series_s = row[0] == "series-s" || (row[0] == "auto" && !ultra);
        if series_s && (key.contains("shadow") || key == "bvh_quality") {
            return Some("default");
        }
        let reflection = if enhanced {
            match surface {
                "low" => "medium",
                "medium" => "high",
                _ => "ultra",
            }
        } else {
            surface
        };
        let width = if enhanced { boosted_width } else { width };
        let shadow_rt = pro && !reduced;
        let on = |b: bool| if b { "on" } else { "off" };
        Some(match key {
            "tree_quality" | "tessellation" | "imposter_quality" => detail,
            // Keep simulation budgets independent from visible surface shading.
            "decal_quality"
            | "pom_quality"
            | "water_lighting_quality"
            | "subsurface_scatter_quality"
            | "deepsurface_quality" => surface,
            "lighting_quality" | "shadow_soft_shadows" => lighting,
            "particle_quality"
            | "fur_display_quality"
            | "water_simulation_quality"
            | "water_surface_wave_sim_quality"
            | "water_tessellation_quality"
            | "water_quality"
            | "shadow_grass_shadows"
            | "shadow_alpha_shadow_quality"
            | "hair_simulation_quality" => quality,
            "global_illumination_quality"
            | "volumetrics_quality"
            | "volumetrics_lighting_quality" => atmos,
            "mirror_quality" | "reflection_quality" => reflection,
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
            "vehicle_hd_count" => cars,
            "shadow_alpha_tinted_shadows" | "shadow_particle_shadows" => on(!fps || pro),
            "shadow_long_shadows" => on(pro || ultra),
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
                } else {
                    "default"
                }
            }
            "rt_dynamic_shadows" | "rt_lod_light_shadows" => {
                if shadow_rt {
                    "on"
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
                if enhanced {
                    boosted
                } else {
                    samples
                }
            }
            "water_reflection_res_x" => width,
            "water_reflection_res_y" => match width {
                "512" => "256",
                "1024" => "512",
                _ => "1024",
            },
            "water_reflection_ssr" => on(enhanced || !low || ultra),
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

fn selected_style() -> Style {
    match std::env::var("BLACK_TEA_FOCUS").as_deref() {
        Ok("FPS") => Style::Fps,
        Ok("ULTRA") => Style::Ultra,
        _ => Style::Best,
    }
}

pub(super) fn apply(opts: &mut [Opt], profile: &str) {
    let style = selected_style();
    let reduced = opts
        .iter()
        .any(|o| o.def.key == "rt_lod_light_shadows" && matches!(o.env, Some((_, 0.0))));
    let full = std::env::var("BLACK_TEA_VRAM").as_deref() == Ok("full");
    if let Some(mut scene) = Scene::new(profile, style, reduced, full) {
        let mode = std::env::var("BLACK_TEA_REFLECTIONS").unwrap_or_else(|_| "game".into());
        scene.enhanced = matches!(mode.as_str(), "enhanced" | "raw");
        let samples = scene.choice("ssro_sample_count").unwrap();
        println!("settings       BLACK-TEA reflections {mode}, SSR {samples}");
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
                        assert!(scene.apply(&mut opts) >= 30);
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
                            assert!(value(&opts, "ssro_sample_count").unwrap() <= 2.0);
                            for key in [
                                "particle_quality",
                                "water_simulation_quality",
                                "hair_simulation_quality",
                            ] {
                                assert!(value(&opts, key) <= Some(1.0), "{key}");
                            }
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
    fn series_s_preserves_title_shadows_across_all_styles() {
        for profile in ["series-s", "auto"] {
            for style in [Style::Fps, Style::Best, Style::Ultra] {
                if profile == "auto" && style == Style::Ultra {
                    continue;
                }
                for enhanced in [false, true] {
                    let mut scene = Scene::new(profile, style, false, false).unwrap();
                    scene.enhanced = enhanced;
                    let mut opts = sample();
                    scene.apply(&mut opts);
                    for o in &opts {
                        let key = o.def.key;
                        if key.contains("shadow") || key == "bvh_quality" {
                            assert_eq!(o.written(), None, "{profile} {style:?} {key}");
                        }
                    }
                }
            }
        }
    }

    #[test]
    fn presets_keep_title_distance_and_change_visible_surfaces() {
        for profile in ["auto", "series-s", "series-x", "pro-rt"] {
            let mut surfaces = Vec::new();
            for style in [Style::Fps, Style::Best, Style::Ultra] {
                let mut opts = sample();
                let scene = Scene::new(profile, style, false, false).unwrap();
                scene.apply(&mut opts);
                assert_eq!(super::super::draw_scale_value(&opts), Some(1.0));
                for key in ["lod_scale", "grass_lod", "small_cull_threshold"] {
                    assert_eq!(value(&opts, key), None);
                }
                let result = [
                    "tree_quality",
                    "decal_quality",
                    "water_lighting_quality",
                    "global_illumination_quality",
                    "lighting_quality",
                    "reflection_quality",
                ]
                .map(|key| value(&opts, key).unwrap());
                assert!(!surfaces.contains(&result), "{profile} {style:?}");
                surfaces.push(result);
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

    #[test]
    fn independent_style_console_and_reflection_choices() {
        for full in [false, true] {
            for reduced in [false, true] {
                let mut all = Vec::new();
                for profile in ["auto", "series-s", "series-x", "pro-rt"] {
                    for style in [Style::Fps, Style::Best, Style::Ultra] {
                        let base = Scene::new(profile, style, reduced, full).unwrap();
                        let mut game = sample();
                        let mut enhanced = sample();
                        base.apply(&mut game);
                        Scene {
                            enhanced: true,
                            ..base
                        }
                        .apply(&mut enhanced);
                        for key in [
                            "ssro_sample_count",
                            "water_reflection_res_x",
                            "water_reflection_res_y",
                        ] {
                            assert!(
                                value(&enhanced, key) > value(&game, key),
                                "{profile} {style:?} {key}"
                            );
                        }
                        for (a, b) in game.iter().zip(&enhanced) {
                            if !a.def.key.contains("reflection")
                                && !matches!(a.def.key, "mirror_quality" | "ssro_sample_count")
                            {
                                assert_eq!(a.written(), b.written(), "{}", a.def.key);
                            }
                        }
                        for opts in [&game, &enhanced] {
                            let fields = opts.iter().map(Opt::written).collect::<Vec<_>>();
                            assert!(!all.contains(&fields), "duplicate {profile} {style:?}");
                            all.push(fields);
                        }
                    }
                }
                assert_eq!(all.len(), 24);
            }
        }
    }
}
