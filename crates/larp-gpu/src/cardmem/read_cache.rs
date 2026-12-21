//! BLACK-TEA: only reuse immutable data from the same frame and DXGI poll.
//! Placements still serialize on LOOK and charge bytes once under that lock.
use super::{Figures, HELD, LOOK, refresh_look};
use std::cell::Cell;
use std::time::Instant;

#[derive(Clone, Copy)]
struct View {
    frame: u64,
    at: Instant,
    sample: (Option<Figures>, u64),
}

impl View {
    #[inline]
    fn valid(&self, frame: u64) -> bool {
        self.frame == frame && self.at.elapsed() < HELD
    }
}

thread_local! {
    static READ: Cell<Option<View>> = const { Cell::new(None) };
}

#[inline]
pub(super) fn cached() -> (Option<Figures>, u64) {
    READ.with(|slot| {
        if let Some(view) = slot.get()
            && view.valid(crate::frame::current())
        {
            return view.sample;
        }
        let mut l = LOOK.lock().unwrap_or_else(std::sync::PoisonError::into_inner);
        refresh_look(&mut l);
        let sample = (l.figures, l.heaps);
        if let Some(at) = l.at {
            slot.set(Some(View { frame: l.frame, at, sample }));
        }
        sample
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn invalidate_on_frame_change_and_during_long_loads() {
        let v = View { frame: 9, at: Instant::now(), sample: (None, 42) };
        assert!(v.valid(9));
        assert!(!v.valid(10));
        assert!(!View { at: v.at - HELD, ..v }.valid(9));
    }

    #[test]
    fn shares_sample_but_never_caches_placement_accounting() {
        let _ = cached();
        READ.with(|slot| {
            let view = slot.get().unwrap();
            let next = cached();
            if view.valid(crate::frame::current()) {
                assert_eq!(view.sample.1, next.1);
                assert_eq!(view.sample.0.map(|x| x.used), next.0.map(|x| x.used));
            }
        });
    }

    #[test]
    #[ignore = "manual CPU-only microbenchmark, no title or device"]
    fn benchmark_readers() {
        use std::{hint::black_box, sync::Barrier, thread};
        fn run(workers: usize, read: fn() -> (Option<Figures>, u64)) -> f64 {
            let sync = Barrier::new(workers + 1);
            let ns = thread::scope(|s| {
                for _ in 0..workers {
                    s.spawn(|| {
                        let _ = read();
                        sync.wait();
                        for _ in 0..100_000 { black_box(read()); }
                    });
                }
                sync.wait();
                Instant::now()
            }).elapsed().as_nanos();
            ns as f64 / (100_000 * workers) as f64
        }
        for workers in [1, 6] {
            let (mut base, mut tea) = (Vec::new(),Vec::new());
            for i in 0..9 {
                if i % 2 == 0 {
                    base.push(run(workers, super::super::locked_look));
                    tea.push(run(workers, cached));
                } else {
                    tea.push(run(workers, cached));
                    base.push(run(workers, super::super::locked_look));
                }
            }
            base.sort_by(f64::total_cmp);
            tea.sort_by(f64::total_cmp);
            println!("{workers} readers | median wall ns/query | locked {:.2} | cached {:.2}", base[4], tea[4]);
        }
    }
}
