//! Pair only five audited opaque deferred programs when requested.
//! Depth, coverage, output dimensions and all other passes remain full rate.
use crate::{focus::Focus, host::HostList};
use std::sync::{
    Once, OnceLock,
    atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering},
};
use windows::Win32::Graphics::Direct3D12::*;

static BATCHES: AtomicU64 = AtomicU64::new(0);

fn selected(hash: &str, focus: Focus, supported_vendor: bool) -> bool {
    supported_vendor
        && focus == Focus::Fps
        && matches!(
            hash,
            "fb93cb23cbe58dc0"
                | "3b8e20bfbc47af72"
                | "19acd330dacc8f32"
                | "11f05e25425baf60"
                | "2af15279e972b948"
        )
}

pub(crate) fn enabled(device: &ID3D12Device, hash: &str) -> bool {
    static RADEON: OnceLock<bool> = OnceLock::new();
    let radeon = larp_shader::emit::host_is_amd()
        && *RADEON.get_or_init(|| std::env::var("BLACK_TEA_RADEON_VRS").as_deref() == Ok("1"));
    // Manual VRS affects only this list of materials. Never change the
    // scene focus, the recording schedule, or the upscaler.
    static MANUAL: OnceLock<bool> = OnceLock::new();
    let paired = *MANUAL.get_or_init(|| std::env::var("BLACK_TEA_VRS").as_deref() == Ok("1"));
    if !selected(
        hash,
        if paired { Focus::Fps } else { crate::focus::current() },
        larp_shader::emit::host_nvidia() || radeon,
    ) {
        return false;
    }
    static AVAILABLE: OnceLock<bool> = OnceLock::new();
    *AVAILABLE.get_or_init(|| {
        if std::env::var("BLACK_TEA_FULL_RATE").as_deref() == Ok("1") {
            tracing::info!("BLACK-TEA full material shading requested");
            return false;
        }
        let mut options = D3D12_FEATURE_DATA_D3D12_OPTIONS6::default();
        // SAFETY: matching structure and length, synchronous query.
        let queried = unsafe {
            device.CheckFeatureSupport(
                D3D12_FEATURE_D3D12_OPTIONS6,
                (&raw mut options).cast(),
                size_of::<D3D12_FEATURE_DATA_D3D12_OPTIONS6>() as u32,
            )
        };
        let tier = options.VariableShadingRateTier.0;
        let supported = queried.is_ok() && tier >= D3D12_VARIABLE_SHADING_RATE_TIER_2.0;
        tracing::info!(
            tier,
            radeon,
            supported,
            "BLACK-TEA horizontal material shading capability"
        );
        supported
    })
}

#[inline]
pub(crate) fn eligible(count: u32, mask: Option<u64>) -> bool {
    count != 0 && mask.is_none_or(|v| v == u64::MAX)
}

pub(crate) fn total() -> u64 {
    BATCHES.load(Ordering::Relaxed)
}

static RUNS: AtomicU64 = AtomicU64::new(0);
static GUARDED: AtomicU64 = AtomicU64::new(0);

pub(crate) fn runs() -> u64 {
    RUNS.load(Ordering::Relaxed)
}
pub(crate) fn protected() -> u64 {
    GUARDED.load(Ordering::Relaxed)
}

// D3D12 has one recorder per open list. Keep the current rate and statistics
// local to that list, including when a worker hands it to the submitter.
#[derive(Default)]
pub(crate) struct Rate {
    active: AtomicBool,
    paired: AtomicU32,
    runs: AtomicU32,
    guarded: AtomicU32,
    scaled: AtomicU32,
}

#[inline]
fn bump(counter: &AtomicU32) {
    counter.store(
        counter.load(Ordering::Relaxed).saturating_add(1),
        Ordering::Relaxed,
    );
}

impl Rate {
    #[inline]
    fn transition(&self, pair: bool) -> bool {
        if self.active.load(Ordering::Relaxed) == pair {
            return false;
        }
        self.active.store(pair, Ordering::Relaxed);
        if pair {
            bump(&self.runs);
        }
        true
    }

    fn drain(&self) -> [u32; 3] {
        [&self.paired, &self.runs, &self.guarded].map(|c| {
            let count = c.load(Ordering::Relaxed);
            if count != 0 {
                c.store(0, Ordering::Relaxed);
            }
            count
        })
    }
}

// A single high-cost opaque program qualifies for the scaled path. Keep
// rate changes out of temporal history acquisition and the lower presets.
// One release-store per reconstruction state change, one relaxed load per
// material. Publish the exact render extent together with the rate decision.
// Hysteresis is measured in completed upscaler evaluations, never draw calls.
static MATERIAL_WINDOW: AtomicU64 = AtomicU64::new(0);
const HISTORY: u32 = 64;
const NATIVE_HISTORY: u32 = 8;
const SCALED_BIT: u64 = 1 << 32;

#[inline]
fn high_input([w, h, x, y]: [u32; 4]) -> bool {
    x > w && y > h && w >= x.saturating_mul(3).div_ceil(4) && h >= y.saturating_mul(3).div_ceil(4)
}

#[inline]
fn next_history(prior: u32, sizes: [u32; 4], continuous: bool) -> u32 {
    if continuous && high_input(sizes) {
        (prior + 1).min(HISTORY)
    } else {
        0
    }
}

fn next_window(old: u64, sizes: [u32; 4], ok: bool) -> u64 {
    let [w, h, x, y] = sizes;
    if !ok || sizes.iter().any(|&v| v == 0 || v > 65535) {
        return 0;
    }
    let scaled = (w, h) != (x, y);
    let extent = u64::from(w) | (u64::from(h) << 16) | if scaled { SCALED_BIT } else { 0 };
    let n = if old & ((1 << 33) - 1) == extent {
        (old >> 33) as u32
    } else {
        0
    };
    let count = if scaled {
        next_history(n, sizes, true)
    } else {
        (n + 1).min(NATIVE_HISTORY)
    };
    if count == 0 {
        0
    } else {
        extent | (u64::from(count) << 33)
    }
}

pub(crate) fn history(sizes: [u32; 4], continuous: bool) {
    let old = MATERIAL_WINDOW.load(Ordering::Relaxed);
    let new = next_window(old, sizes, continuous);
    if old != new {
        MATERIAL_WINDOW.store(new, Ordering::Release);
    }
}

#[inline]
fn material_rate(window: u64, vp: &[D3D12_VIEWPORT], primary: bool) -> Option<bool> {
    let [v] = vp else { return None };
    let scaled = window & SCALED_BIT != 0;
    let count = (window >> 33) as u32;
    if (scaled && (!primary || count < HISTORY)) || (!scaled && count < NATIVE_HISTORY) {
        return None;
    }
    // A mirror, sub-view, atlas or small water buffer needs its own samples.
    // Fractional viewport jitter is allowed but never a different render size.
    let (w, h) = ((window & 65535) as f32, ((window >> 16) & 65535) as f32);
    (v.Width == w && v.Height == h && v.TopLeftX.abs() < 1. && v.TopLeftY.abs() < 1.)
        .then_some(scaled)
}

#[cfg(test)]
#[inline]
fn allow_scaled(program: bool, sizes: Option<[u32; 4]>, history: u32) -> bool {
    program && history >= HISTORY && sizes.is_some_and(high_input)
}

pub(crate) fn fsr_frame(sizes: [u32; 4], ok: bool, reset: bool) {
    history(sizes, ok && !reset);
}

static SCALED: AtomicU64 = AtomicU64::new(0);
pub(crate) fn scaled() -> u64 {
    SCALED.load(Ordering::Relaxed)
}

#[inline]
pub(crate) fn restore(list: &HostList) {
    if list.rate.transition(false) {
        // SAFETY: only qualified graphics lists can have a non-default rate.
        unsafe { list.list7.RSSetShadingRate(D3D12_SHADING_RATE_1X1, None) };
    }
}

pub(crate) fn finish(list: &HostList) {
    restore(list);
    let [paired, runs, guarded] = list.rate.drain();
    let sr = list.rate.scaled.load(Ordering::Relaxed);
    if sr != 0 {
        list.rate.scaled.store(0, Ordering::Relaxed);
        SCALED.fetch_add(sr.into(), Ordering::Relaxed);
    }
    if paired != 0 {
        BATCHES.fetch_add(paired.into(), Ordering::Relaxed);
        RUNS.fetch_add(runs.into(), Ordering::Relaxed);
    }
    if guarded != 0 {
        GUARDED.fetch_add(guarded.into(), Ordering::Relaxed);
    }
}

#[inline]
pub(crate) fn draw(
    list: &HostList,
    candidate: bool,
    ultra_material: bool,
    viewports: &[D3D12_VIEWPORT],
    issue: impl FnOnce(),
) {
    if candidate {
        let rate = material_rate(
            MATERIAL_WINDOW.load(Ordering::Acquire),
            viewports,
            ultra_material,
        );
        if rate.is_none() {
            static FIRST_GUARD: Once = Once::new();
            FIRST_GUARD.call_once(|| {
                tracing::info!(
                    "BLACK-TEA full-rate protection for temporal warmup and offscreen views"
                )
            });
            bump(&list.rate.guarded);
            restore(list);
        } else {
            if rate == Some(true) {
                static FIRST_SR: Once = Once::new();
                FIRST_SR.call_once(|| {
                    tracing::info!(
                        "BLACK-TEA stable high-resolution temporal material shading active (2x1, fb93)"
                    )
                });
                bump(&list.rate.scaled);
            }
            bump(&list.rate.paired);
            if list.rate.transition(true) {
                static FIRST: Once = Once::new();
                FIRST.call_once(|| {
                    tracing::info!("BLACK-TEA horizontal material shading active (2x1)")
                });
                // SAFETY: only single-sample, opaque, Tier 2 graphics lists.
                unsafe { list.list7.RSSetShadingRate(D3D12_SHADING_RATE_2X1, None) };
            }
        }
    } else {
        restore(list);
    }
    issue();
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn viewport_and_history_protect_mirrors_resets_and_low_inputs() {
        let native = [2560, 1440, 2560, 1440];
        let vp = D3D12_VIEWPORT {
            Width: 2560.,
            Height: 1440.,
            ..Default::default()
        };
        let mut n = 0;
        for _ in 0..NATIVE_HISTORY {
            assert!(material_rate(n, &[vp], true).is_none());
            n = next_window(n, native, true);
        }
        assert_eq!(material_rate(n, &[vp], false), Some(false));
        for other in [
            D3D12_VIEWPORT {
                Width: 1280.,
                Height: 720.,
                ..vp
            },
            D3D12_VIEWPORT {
                TopLeftX: 40.,
                ..vp
            },
            D3D12_VIEWPORT {
                Height: f32::NAN,
                ..vp
            },
        ] {
            assert_eq!(material_rate(n, &[other], true), None);
        }
        assert!(material_rate(n, &[vp, vp], true).is_none());
        assert_eq!(next_window(n, native, false), 0);
        assert_eq!(next_window(n, [0; 4], true), 0);
        assert_eq!(next_window(n, [1280, 720, 2560, 1440], true), 0);
        let sr = D3D12_VIEWPORT {
            Width: 1968.,
            Height: 1104.,
            ..vp
        };
        for _ in 0..HISTORY {
            assert!(material_rate(n, &[sr], true).is_none());
            n = next_window(n, [1968, 1104, 2560, 1440], true);
        }
        assert_eq!(material_rate(n, &[sr], true), Some(true));
        assert_eq!(material_rate(n, &[sr], false), None);
        assert_eq!(
            material_rate(next_window(n, native, true), &[vp], true),
            None
        );
    }

    #[test]
    fn history_must_be_continuous_at_high_input_resolution() {
        let size = [1968, 1104, 2560, 1440];
        let mut n = 0;
        for _ in 0..HISTORY {
            assert!(!allow_scaled(true, Some(size), n));
            n = next_history(n, size, true);
        }
        assert!(allow_scaled(true, Some(size), n));
        assert!(!allow_scaled(false, Some(size), n));
        assert!(!allow_scaled(true, None, n));
        for other in [
            [1712, 960, 2560, 1440],
            [1968, 960, 2560, 1440],
            [0; 4],
            [2560, 1440, 2560, 1440],
        ] {
            assert!(!allow_scaled(true, Some(other), n));
            assert_eq!(next_history(n, other, true), 0);
        }
        assert_eq!(next_history(n, size, false), 0);
    }

    #[test]
    fn runs_do_not_leak_between_lists_or_into_full_rate_draws() {
        let a = Rate::default();
        let b = Rate::default();
        let mut switches = 0;
        for v in [true, true, true, false, false, true, false] {
            switches += usize::from(a.transition(v));
            if v {
                bump(&a.paired);
            }
            assert_eq!(a.active.load(Ordering::Relaxed), v);
            assert!(!b.transition(false));
        }
        assert_eq!(switches, 4);
        assert_eq!(a.drain(), [4, 2, 0]);
        assert_eq!(a.drain(), [0; 3]);
        assert_eq!(b.drain(), [0; 3]);
    }

    #[test]
    fn only_audited_opaque_materials_in_fps() {
        let hash = "fb93cb23cbe58dc0";
        assert!(selected(hash, Focus::Fps, true));
        for mode in [Focus::Graphics, Focus::Balanced, Focus::Best] {
            assert!(!selected(hash, mode, true));
        }
        assert!(!selected(hash, Focus::Fps, false));
        for other in [
            "",
            "6539386abadf88c7",
            "d4f7cbbbf181e452",
            "915ed81ea580a276",
        ] {
            assert!(!selected(other, Focus::Fps, true));
        }
    }
    #[test]
    fn preserve_partial_quads() {
        assert!(eligible(1, None));
        assert!(eligible(1, Some(u64::MAX)));
        assert!(!eligible(1, Some(0)));
        assert!(!eligible(2, Some(0xff)));
        assert!(!eligible(0, None));
    }
}
