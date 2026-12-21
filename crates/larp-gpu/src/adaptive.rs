//! BLACK-TEA. Compare CPU scheduling policies on real present intervals.
//! No changes to shader variants, render scale, draw order or frame generation.
use std::sync::{Mutex, OnceLock, atomic::{AtomicU8, Ordering}};

const SERIAL: u8 = 0;
const HYBRID: u8 = 2;
const NAMES: [&str; 3] = ["Serial", "Parallel", "Hybrid"];
const ORDER: [[u8; 3]; 3] = [[0, 1, 2], [1, 2, 0], [2, 0, 1]];
const N: usize = 48;
const SETTLE: usize = 12;
const WARM: usize = 90;
const HOLD: usize = 5400;
static CURRENT: AtomicU8 = AtomicU8::new(SERIAL);

fn enabled() -> bool {
    static ON: OnceLock<bool> = OnceLock::new();
    *ON.get_or_init(|| std::env::var("BLACK_TEA_ADAPTIVE").as_deref() == Ok("1"))
}

/// Sample once at the start of a wave. Existing per-phase eligibility and
/// outstanding-work checks still apply to every individual injection.
pub fn allow_splits() -> bool {
    !enabled() || CURRENT.load(Ordering::Relaxed) != SERIAL
}

/// Only used for a newly scheduled, closed recording. An existing translator
/// retains ownership of its stream. Never run inline inside a table rewrite.
#[inline]
pub(crate) fn help_short_list() -> bool {
    CURRENT.load(Ordering::Relaxed) == HYBRID
}

#[derive(Clone, Copy, Default, Debug)]
struct Sample {
    mean: f64,
    p95: f64,
    worst: f64,
    draws: f64,
}

impl Sample {
    fn cost(self) -> f64 {
        0.65 * self.mean + 0.30 * self.p95 + 0.05 * self.worst
    }
}

fn comparable(row: &[Sample; 3]) -> bool {
    let high = row.iter().map(|s| s.draws).fold(0., f64::max);
    row.iter().all(|s| s.draws >= high * 0.85 && s.draws >= 2500.)
}

fn median(mut xs: [f64; 3]) -> f64 {
    xs.sort_unstable_by(f64::total_cmp);
    xs[1]
}

fn select(rounds: &[[Sample; 3]; 3]) -> u8 {
    let mut best = SERIAL;
    let mut best_cost = 0.97;
    for i in 1..3 {
        let cost = median(rounds.map(|r| r[i].cost() / r[0].cost()));
        let mean = median(rounds.map(|r| r[i].mean / r[0].mean));
        let tail = median(rounds.map(|r| r[i].p95 / r[0].p95));
        // A single lucky camera angle cannot win. Reject throughput gains
        // paid for with long frames, or gains from a single baseline hitch.
        if cost < best_cost && mean <= 1.01 && tail <= 1.04 && (mean < 0.98 || tail < 0.95) {
            best = i as u8;
            best_cost = cost;
        }
    }
    best
}

struct Trial {
    mode: u8,
    warm: usize,
    step: usize,
    attempts: usize,
    accepted: usize,
    pos: usize,
    times: [u32; N],
    draws: u64,
    rows: [[Sample; 3]; 3],
    hold: usize,
    reference: f64,
    shifted: usize,
}

impl Default for Trial {
    fn default() -> Self {
        Self {
            mode: SERIAL, warm: WARM, step: 0, attempts: 0, accepted: 0, pos: 0,
            times: [0; N], draws: 0, rows: Default::default(), hold: 0, reference: 0., shifted: 0,
        }
    }
}

impl Trial {
    fn feed(&mut self, us: u32, draws: u64) -> bool {
        if self.hold > 0 {
            self.hold -= 1;
            return false;
        }
        if self.reference > 0. {
            // Hold the winner indefinitely on similar workloads. Re-evaluate
            // only after a sustained scene change or an inconclusive trial.
            if draws >= 2500 && ((draws as f64 - self.reference).abs() > self.reference * 0.30 || self.accepted < 3) {
                self.shifted += 1;
                if self.shifted >= 120 {
                    *self = Self::default();
                }
            } else {
                self.shifted = 0;
            }
            return false;
        }
        if draws < 2000 || !(2000..=250_000).contains(&us) {
            // A menu, loading pause or a severe stall breaks adjacency.
            // Never compare across that gap. Abort a stalled candidate.
            if us > 250_000 && self.mode != SERIAL && draws >= 2000 {
                self.accepted = 0;
                self.finish(draws);
                return true;
            }
            if self.warm != WARM {
                *self = Self::default();
            }
            return false;
        }
        if self.warm != 0 {
            self.warm -= 1;
            return false;
        }
        if self.pos >= SETTLE {
            self.times[self.pos - SETTLE] = us;
            self.draws += draws;
        }
        self.pos += 1;
        if self.pos != SETTLE + N {
            return false;
        }
        self.times.sort_unstable();
        self.rows[self.accepted][self.mode as usize] = Sample {
            mean: self.times.iter().sum::<u32>() as f64 / N as f64,
            p95: self.times[(N * 95).div_ceil(100) - 1] as f64,
            worst: self.times[N - 1] as f64,
            draws: self.draws as f64 / N as f64,
        };
        self.pos = 0;
        self.draws = 0;
        self.step += 1;
        if self.step == 3 {
            self.attempts += 1;
            self.step = 0;
            if comparable(&self.rows[self.accepted]) {
                self.accepted += 1;
            }
            if self.accepted == 3 || self.attempts >= 6 {
                self.finish(draws);
                return true;
            }
        }
        self.mode = ORDER[self.accepted][self.step];
        false
    }

    fn finish(&mut self, draws: u64) {
        self.mode = if self.accepted == 3 { select(&self.rows) } else { SERIAL };
        self.reference = if self.accepted == 3 {
            median(self.rows.map(|r| r[self.mode as usize].draws))
        } else {
            draws.max(1) as f64
        };
        self.hold = HOLD;
    }
}

pub(crate) fn present(us: u32, draws: u64) {
    if !enabled() || crate::pipeline::startup_active() {
        return;
    }
    static TRIAL: OnceLock<Mutex<Trial>> = OnceLock::new();
    let trial = TRIAL.get_or_init(|| {
        tracing::info!("BLACK-TEA adaptive active | waiting for comparable frames");
        Mutex::new(Trial::default())
    });
    let mut t = trial.lock().unwrap_or_else(|e| e.into_inner());
    // Do not mix a resolution/model change or its reset hitches into a trial.
    if crate::dlss::transition::active() {
        if t.warm != WARM || t.mode != SERIAL || t.reference != 0. {
            *t = Trial::default();
            CURRENT.store(SERIAL, Ordering::Relaxed);
            tracing::info!("BLACK-TEA adaptive restarting after graphics edit");
        }
        return;
    }
    let last = t.mode;
    let done = t.feed(us, draws);
    if t.mode != last {
        CURRENT.store(t.mode, Ordering::Relaxed);
    }
    if done {
        let name = NAMES[t.mode as usize];
        if t.accepted == 3 {
            let time = |i: usize| median(t.rows.map(|r| r[i].mean)) / 1000.;
            let tail = |i: usize| median(t.rows.map(|r| r[i].p95)) / 1000.;
            tracing::info!("BLACK-TEA adaptive winner={name} serial_ms={:.2} parallel_ms={:.2} hybrid_ms={:.2} p95_ms={:.2} draws={:.0} serial_p95_ms={:.2} parallel_p95_ms={:.2} hybrid_p95_ms={:.2}",
                time(0), time(1), time(2), tail(t.mode as usize), t.reference, tail(0), tail(1), tail(2));
        } else {
            tracing::info!("BLACK-TEA adaptive winner=Serial fallback=unstable_load");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn compares_three_rotated_rounds_and_retains_the_faster_policy() {
        for winner in 0..3 {
            let mut t = Trial::default();
            let mut counts = [0; 3];
            for _ in 0..WARM + 9 * (SETTLE + N) {
                let mode = t.mode as usize;
                if t.pos >= SETTLE { counts[mode] += 1; }
                t.feed(if mode == winner { 22000 } else { 27000 }, 7500);
            }
            assert_eq!(counts, [N * 3; 3]);
            assert_eq!(t.mode as usize, winner);
            for _ in 0..HOLD + 200 { t.feed(26000, 7500); }
            assert_eq!(t.mode as usize, winner);
            for _ in 0..120 { t.feed(24000, 11000); }
            assert_eq!(t.warm, WARM);
            assert_eq!(t.mode, SERIAL);
        }
    }
    #[test]
    fn protects_frame_pacing_and_rejects_unsustained_wins() {
        let normal = Sample { mean: 26., p95: 30., worst: 34., draws: 6000. };
        let mut rows = [[normal; 3]; 3];
        rows[0][2].mean = 10.;
        assert_eq!(select(&rows), SERIAL);
        for row in &mut rows {
            row[1].mean = 20.;
            row[1].p95 = 35.;
        }
        assert_eq!(select(&rows), SERIAL);
    }
    #[test]
    fn skips_menus_mismatched_loads_and_aborts_a_stall() {
        let mut t = Trial::default();
        for _ in 0..500 { t.feed(16_000, 500); }
        assert_eq!(t.warm, WARM);
        for _ in 0..WARM + 18 * (SETTLE + N) {
            t.feed(24_000, if t.mode == SERIAL { 7000 } else { 4000 });
        }
        assert_eq!(t.accepted, 0);
        assert_eq!(t.hold, HOLD);
        let mut t = Trial { mode: HYBRID, ..Trial::default() };
        assert!(t.feed(300_000, 8000));
        assert_eq!(t.mode, SERIAL);
    }
}
