//! Coordinate live changes without blocking the render thread on a timer.
//! Only the layer's own reset request is debounced. Title resets still run.
use std::sync::atomic::{AtomicU64, Ordering::Relaxed};

static RESET_AT: AtomicU64 = AtomicU64::new(0);
static NR_AT: AtomicU64 = AtomicU64::new(0);
static RELEASE_UNTIL: AtomicU64 = AtomicU64::new(0);
static RESERVE_UNTIL: AtomicU64 = AtomicU64::new(0);
pub(super) static GENERATION: AtomicU64 = AtomicU64::new(0);

const SETTLE_MS: u64 = 180;
const RESERVE_MS: u64 = 2500;
const MIB: u64 = 1 << 20;
static RESIZE_UNTIL: AtomicU64 = AtomicU64::new(0);

/// Reserve scratch space only while switching resolution. A 1440p full
/// resolution layout plus SR and FG can briefly require over 2 GiB.
pub(crate) fn resize_reserve() -> u64 {
    if live_until(&RESIZE_UNTIL) { 2304 * MIB } else { 1792 * MIB }
}

fn waiting(deadline: u64) -> bool {
    deadline != 0 && crate::host::now_ms() < deadline
}

fn schedule(at: &AtomicU64, now: u64, delay: u64) {
    at.fetch_max(now.saturating_add(delay), Relaxed);
}

pub(super) fn edit(resize: bool) {
    if super::TAKEN.load(Relaxed) == super::NOT_TAKEN {
        return;
    }
    let now = crate::host::now_ms();
    if resize {
        schedule(&RESET_AT, now, SETTLE_MS);
        schedule(&RESIZE_UNTIL, now, RESERVE_MS);
    }
    schedule(&NR_AT, now, SETTLE_MS);
    schedule(&RESERVE_UNTIL, now, RESERVE_MS);
}

// A disable invalidates a timing trial but needs no extra allocation.
pub(super) fn disabled() {
    schedule(&RELEASE_UNTIL, crate::host::now_ms(), 750);
}

pub(super) fn reset_pending() -> bool {
    waiting(RESET_AT.load(Relaxed))
}

pub(super) fn nr_pending() -> bool {
    waiting(NR_AT.load(Relaxed))
}

pub(super) fn resized() {
    let now = crate::host::now_ms();
    schedule(&NR_AT, now, SETTLE_MS);
    schedule(&RESERVE_UNTIL, now, RESERVE_MS);
    schedule(&RESIZE_UNTIL, now, RESERVE_MS);
    GENERATION.fetch_add(1, Relaxed);
    crate::dlssfg::discard_idle_inputs();
}

pub(crate) fn active() -> bool {
    reserving() || live_until(&RELEASE_UNTIL)
}

pub(crate) fn reserving() -> bool {
    live_until(&RESERVE_UNTIL)
}

fn live_until(timer: &AtomicU64) -> bool {
    let deadline = timer.load(Relaxed);
    if waiting(deadline) {
        return true;
    }
    if deadline != 0 {
        // Do not clear an edit from another thread.
        let _ = timer.compare_exchange(deadline, 0, Relaxed, Relaxed);
    }
    false
}

#[derive(Default)]
struct Window {
    peak: u64,
    excess: u64,
    frames: u64,
    min_kept: Option<u64>,
}

impl Window {
    fn record(&mut self, budget: u64, used: u64, kept: u64) {
        if budget == 0 {
            return;
        }
        self.frames += 1;
        self.peak = self.peak.max(used);
        self.excess = self.excess.max(used.saturating_sub(budget));
        self.min_kept = Some(kept.min(self.min_kept.unwrap_or(kept)));
    }
}

// Reuse the frame's existing memory sample. Never query DXGI or block on
// telemetry. Several nearby edits share one window.
pub(crate) fn sample(card: Option<crate::cardmem::Figures>) {
    static OPEN: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
    static STATS: std::sync::OnceLock<std::sync::Mutex<Window>> = std::sync::OnceLock::new();
    let live = active();
    if !live && !OPEN.load(Relaxed) {
        return;
    }
    let Ok(mut stats) = STATS.get_or_init(Default::default).try_lock() else { return };
    if live {
        if let Some(f) = card {
            stats.record(f.budget, f.used, crate::mips::kept_bytes());
            OPEN.store(true, Relaxed);
        }
    } else {
        let w = std::mem::take(&mut *stats);
        OPEN.store(false, Relaxed);
        drop(stats);
        if w.frames != 0 {
            tracing::info!("BLACK-TEA graphics transition frames={} peak_mib={} over_mib={} min_cached_mib={}",
                w.frames, w.peak >> 20, w.excess.div_ceil(1 << 20), w.min_kept.unwrap_or(0) >> 20);
        }
    }
}

// Only unused cached textures count. Keep the requested mip levels and the
// normal cap. Avoid draining a cache in one frame when a reset is pending.
pub(crate) fn cache_limit(normal: u64, kept: u64, headroom: u64) -> u64 {
    if resize_reserve() > 1792 * MIB {
        return resize_limit(normal, kept, headroom);
    }
    let shortage = (1792u64 << 20).saturating_sub(headroom);
    let goal = normal.saturating_sub(shortage).max(64 << 20);
    normal.min(goal.max(kept.saturating_sub(32 << 20)))
}

// Grow headroom from idle entries actually present. Subtracting from
// the theoretical cache cap can leave the entire cache in place until
// the larger render targets have already been created.
fn resize_limit(normal: u64, kept: u64, headroom: u64) -> u64 {
    let shortage = (2304 * MIB).saturating_sub(headroom);
    if shortage == 0 { return normal; }
    let step = if headroom < 1536 * MIB { 64 * MIB } else { 32 * MIB };
    normal.min(kept.saturating_sub(shortage.min(step)).max(64 * MIB))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn transition_compares_each_sample_with_its_own_budget() {
        let mut w = Window::default();
        for (limit, used, kept) in [(0, 9000, 0), (600, 660, 300), (1000, 900, 200)] {
            w.record(limit, used, kept);
        }
        assert_eq!((w.frames, w.peak, w.excess, w.min_kept), (2, 900, 60, Some(200)));
    }

    #[test]
    fn rapid_edits_extend_the_deadline_and_late_writes_cannot_shorten_it() {
        let t = AtomicU64::new(0);
        for at in [10, 100, 80] {
            schedule(&t, at, SETTLE_MS);
        }
        assert_eq!(t.load(Relaxed), 280);
        schedule(&t, u64::MAX - 10, SETTLE_MS);
        assert_eq!(t.load(Relaxed), u64::MAX);
    }

    #[test]
    fn resize_reserve_starts_before_allocation_and_never_raises_a_user_limit() {
        assert_eq!(resize_limit(1024*MIB, 306*MIB, 1361*MIB), 242*MIB);
        assert_eq!(resize_limit(1024*MIB, 306*MIB, 2200*MIB), 274*MIB);
        assert_eq!(resize_limit(1024*MIB, 306*MIB, 2500*MIB), 1024*MIB);
        assert_eq!(resize_limit(0, 40*MIB, 0), 0);
        assert_eq!(resize_limit(512*MIB, 70*MIB, 0), 64*MIB);
    }

    #[test]
    fn temporary_cache_limits_never_raise_a_cap_or_flush_all_at_once() {
        let mb = 1u64 << 20;
        assert_eq!(cache_limit(0, 0, 0), 0);
        assert_eq!(cache_limit(24*mb, 24*mb, 0), 24*mb);
        assert_eq!(cache_limit(420*mb, 420*mb, 2400*mb), 420*mb);
        assert_eq!(cache_limit(420*mb, 420*mb, 900*mb), 388*mb);
        assert_eq!(cache_limit(420*mb, 70*mb, 900*mb), 64*mb);
        assert_eq!(cache_limit(420*mb, 200*mb, 1700*mb), 328*mb);
    }
}
