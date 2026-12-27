//! Pair horizontal samples on five opaque deferred programs in FPS mode.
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
    let radeon = larp_shader::emit::host_is_amd() && *RADEON.get_or_init(||
        std::env::var("BLACK_TEA_RADEON_VRS").as_deref() == Ok("1"));
    if !selected(
        hash,
        crate::focus::current(),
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
static STABLE_SR: AtomicU32 = AtomicU32::new(0);
const HISTORY: u32 = 64;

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

pub(crate) fn history(sizes: [u32; 4], continuous: bool) {
    let n = STABLE_SR.load(Ordering::Relaxed);
    let next = next_history(n, sizes, continuous);
    if n != next {
        STABLE_SR.store(next, Ordering::Relaxed);
    }
}

#[inline]
fn allow_scaled(program: bool, sizes: Option<[u32; 4]>, history: u32) -> bool {
    program && history >= HISTORY && sizes.is_some_and(high_input)
}

// Only a successfully reconstructed FSR frame establishes a known input.
// Keep unknown paths (including XeSS and title TAA) at full rate on AMD.
static FSR_VALID: AtomicBool = AtomicBool::new(false);

pub(crate) fn fsr_frame(sizes: [u32; 4], ok: bool, reset: bool) {
    history(sizes, ok && !reset);
    FSR_VALID.store(ok && !reset, Ordering::Relaxed);
}

#[inline]
fn radeon_guard(backend: u32, valid: bool) -> bool {
    backend != crate::dlss::FSR || !valid
}

static SCALED: AtomicU64 = AtomicU64::new(0);
pub(crate) fn scaled() -> u64 {
    SCALED.load(Ordering::Relaxed)
}

// Use measured extents, not a launch preset. During a resize the old sizes
// are cleared before the next dispatch. Unknown DLSS sizes stay full rate.
#[inline]
fn guard_dlss(dlss: bool, sizes: Option<[u32; 4]>) -> bool {
    dlss && !matches!(sizes, Some([w,h,x,y]) if w != 0 && h != 0 && w == x && h == y)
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
pub(crate) fn draw(list: &HostList, candidate: bool, ultra_material: bool, issue: impl FnOnce()) {
    if candidate {
        let sizes = crate::dlss::dispatch_sizes();
        let backend = crate::dlss::upscaler();
        let amd = larp_shader::emit::host_is_amd();
        let unknown = amd && radeon_guard(backend, FSR_VALID.load(Ordering::Relaxed));
        let scaled = guard_dlss(amd || backend == crate::dlss::DLSS, sizes);
        if unknown || (scaled && !allow_scaled(ultra_material, sizes, STABLE_SR.load(Ordering::Relaxed))) {
            static FIRST_GUARD: Once = Once::new();
            FIRST_GUARD.call_once(|| {
                tracing::info!("BLACK-TEA protecting temporal reconstruction and non-eligible programs")
            });
            bump(&list.rate.guarded);
            restore(list);
        } else {
            if scaled {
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
    fn radeon_requires_valid_fsr_and_limits_scaled_shading() {
        use crate::dlss::{OWN, FSR, DLSS, XESS};
        for backend in [OWN, DLSS, XESS] {
            assert!(radeon_guard(backend, true));
        }
        assert!(radeon_guard(FSR, false));
        assert!(!radeon_guard(FSR, true));
        assert!(guard_dlss(true, None));
        assert!(!guard_dlss(true, Some([2560, 1440, 2560, 1440])));
        assert!(!allow_scaled(true, Some([1706, 960, 2560, 1440]), HISTORY));
        assert!(!allow_scaled(false, Some([1920, 1080, 2560, 1440]), HISTORY));
        assert!(allow_scaled(true, Some([1920, 1080, 2560, 1440]), HISTORY));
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
    fn scaled_dlss_and_unknown_sizes_are_protected() {
        for s in [
            None,
            Some([1968, 1104, 2560, 1440]),
            Some([2560, 1408, 2560, 1440]),
            Some([0; 4]),
        ] {
            assert!(guard_dlss(true, s));
            assert!(!guard_dlss(false, s));
        }
        assert!(!guard_dlss(true, Some([2560, 1440, 2560, 1440])));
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
