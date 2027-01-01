//! BLACK-TEA: an opt-in reserve for the driver, DLSS and transient allocations.
//! Keep DXGI's actual budget intact. The lower soft target only affects
//! optional work. The original hard pressure floor still protects nearby mips.
use std::sync::LazyLock;

const MIB: u64 = 1 << 20;
const GIB: u64 = 1024 * MIB;

#[derive(Clone, Copy, PartialEq, Debug)]
pub(super) enum Mode {
    Base,
    Balanced,
    Fast,
    Best,
    Full,
}

#[derive(Clone, Copy)]
pub(super) struct Policy {
    mode: Mode,
    frame_gen: bool,
}

pub(super) static POLICY: LazyLock<Policy> = LazyLock::new(|| {
    let mode = match std::env::var("BLACK_TEA_VRAM").as_deref() {
        Ok("balanced") => Mode::Balanced,
        Ok("best") => Mode::Best,
        Ok("full") => Mode::Full,
        Ok("fast") => Mode::Fast,
        _ => Mode::Base,
    };
    let frame_gen = matches!(std::env::var("BLACK_TEA_FG").as_deref(), Ok("1"));
    Policy { mode, frame_gen }
});

impl Policy {
    pub(super) fn reuse_reads(self) -> bool {
        self.mode != Mode::Base
    }

    // Limit extra reserve on small cards and taper it above a 12 GiB
    // DXGI budget. The driver may vary the budget on each frame.
    fn scale(self, budget: u64, bytes: u64) -> u64 {
        if matches!(self.mode, Mode::Base | Mode::Full) || budget == 0 || budget >= 16 * GIB {
            return 0;
        }
        let bytes = bytes.min(budget / 20);
        let taper = (16 * GIB - budget).min(4 * GIB);
        bytes * taper / (4 * GIB)
    }

    pub(super) fn margin(self, budget: u64) -> u64 {
        if self.mode == Mode::Best {
            return self.scale(budget, if self.frame_gen { 64 * MIB } else { 0 });
        }
        let base = if self.mode == Mode::Fast { 256 } else { 128 };
        self.scale(budget, (base + if self.frame_gen { 128 } else { 0 }) * MIB)
    }

    // Before the first generated frame NGX has not allocated its surfaces.
    // Avoid filling that space with optional copies during loading. Never
    // stack this with the existing small-card reservation.
    pub(super) fn placement(self, budget: u64, active: bool, original: u64) -> u64 {
        if !self.frame_gen && !active {
            return original;
        }
        let room = if self.mode == Mode::Best { 192 } else if self.mode == Mode::Fast { 512 } else { 384 };
        original.max(self.scale(budget, room * MIB))
    }

    pub(super) fn compact_heaps(self, budget: u64) -> bool {
        self.mode != Mode::Base && budget > 0 && budget < 13 * GIB
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn best_keeps_driver_and_startup_floors() {
        let p = Policy { mode: Mode::Best, frame_gen: true };
        assert!(p.reuse_reads() && p.compact_heaps(10 * GIB));
        assert_eq!(p.margin(10 * GIB), 64 * MIB);
        assert_eq!(p.placement(8 * GIB, true, 512 * MIB), 512 * MIB);
        assert_eq!(Policy { frame_gen: false, ..p }.margin(8 * GIB), 0);
    }

    #[test]
    fn full_keeps_the_dxgi_floor_without_extra_reservations() {
        let p = Policy { mode: Mode::Full, frame_gen: true };
        assert!(p.reuse_reads());
        assert_eq!(p.margin(10 * GIB), 0);
        assert_eq!(p.placement(10 * GIB, true, 0), 0);
        assert_eq!(p.placement(6 * GIB, true, 512 * MIB), 512 * MIB);
    }

    #[test]
    fn stock_is_inert() {
        let p = Policy { mode: Mode::Base, frame_gen: true };
        for mb in [0, 4096, 8192, 10961, 16384, 24576] {
            assert_eq!(p.margin(mb * MIB), 0);
            assert_eq!(p.placement(mb * MIB, true, 0), 0);
            assert!(!p.compact_heaps(mb * MIB));
        }
    }

    #[test]
    fn startup_reserves_space_without_double_counting() {
        let p = Policy { mode: Mode::Balanced, frame_gen: true };
        let b = 10961 * MIB;
        assert_eq!(p.margin(b), 256 * MIB);
        assert_eq!(p.placement(b, false, 0), 384 * MIB);
        assert_eq!(p.placement(7200 * MIB, true, 512 * MIB), 512 * MIB);
        assert!(p.compact_heaps(b));
        let off = Policy { frame_gen: false, ..p };
        assert_eq!(off.placement(b, false, 0), 0);
        assert_eq!(off.margin(b), 128 * MIB);
    }

    #[test]
    fn bounded_over_changing_budgets() {
        for mode in [Mode::Fast, Mode::Balanced] {
            let p = Policy { mode, frame_gen: true };
            let mut last = 0;
            for mb in 0..=32768 {
                let b = mb * MIB;
                let target = b.saturating_sub((b / 32).max(160 * MIB) + p.margin(b));
                assert!(target >= last && target <= b);
                assert!(p.placement(b, true, 0) <= b / 20);
                if mb >= 16384 {
                    assert_eq!(p.margin(b), 0);
                }
                last = target;
            }
        }
    }
}
