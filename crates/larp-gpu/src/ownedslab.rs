//! Host copies of memory the GPU owns outside the title's alias pool
//! (`crate::shadow`'s owned copies), placed in heaps shared by many.
//!
//! Each such copy was a committed buffer of its own. Making one is a call
//! into the kernel, 1 to 3 ms on an RTX 5060, on the title's render thread
//! that binds the view asking for it. A frame reset made about 210 of them
//! in one frame (190 to 370 ms of the reset's stall), and the world's entry
//! 2,320 (640 ms). Placing a buffer in a heap made already takes
//! microseconds.
//!
//! A copy is placed at the next free offset of the heap made last, and a
//! range is never placed twice: a heap is zeroed when it is made, so a copy
//! starts with zeroed bytes, as a committed buffer did. When a copy does not
//! fit, a new heap is made and the last one is let go here: each placed copy
//! holds its heap (`crate::poolheap::hold`), so a heap goes with the last
//! copy in it, after the card is done with that copy. A copy larger than
//! [`LARGEST`] is committed as before, and so is one whose heap or placement
//! the host refuses.
//!
//! **What heaps keep.** A copy that lives on keeps its whole heap, with the
//! ranges of copies gone before it. So the bytes of the copies alive
//! (`Counts::live`) and of the heaps they keep (`Counts::kept`) are
//! counted, and a heap is made only while the heaps kept, with it, stay
//! within twice the copies alive and [`SLACK`] ([`may_grow`]). Past that a
//! copy is committed on its own until copies are let go. So the heaps
//! kept never pass twice the most bytes of copies alive at once, the slack
//! and the heap being filled; a committed buffer each kept the bytes alive.

use std::sync::atomic::{AtomicU64, Ordering::Relaxed};
use std::sync::{Arc, Mutex};

use windows::Win32::Graphics::Direct3D12::{
    D3D12_HEAP_DESC, D3D12_HEAP_FLAG_ALLOW_ONLY_BUFFERS, D3D12_HEAP_PROPERTIES,
    D3D12_HEAP_TYPE_DEFAULT, ID3D12Heap,
};

// Inspired by the producer separation in VODKA 0.7.7. Keep fresh-only
// ranges. A resource may outlive its Shadow, so a dropped Placed is
// insufficient proof that it is safe to overwrite the previous contents.
const COMPACT: u64 = 4 << 20;
/// Maximum heap size. Keep large sequential bursts on the existing path.
const HEAP: u64 = 16 << 20;
/// Largest copy placed. A full-size heap can hold at least 16 of these.
const LARGEST: u64 = 1 << 20;
/// A buffer's placement alignment.
const ALIGN: u64 = 1 << 16;
/// What the heaps kept may hold past twice the copies alive.
const SLACK: u64 = 64 << 20;

/// The bytes of copies placed and alive, and of the heaps that hold them
/// (with the one placed in now).
#[derive(Default)]
struct Counts {
    live: AtomicU64,
    kept: AtomicU64,
}

static COUNTS: Counts = Counts {
    live: AtomicU64::new(0),
    kept: AtomicU64::new(0),
};

/// A heap's share of `Counts::kept`, given back when the last copy in it
/// and the heap's turn as the one placed in are over.
struct Book {
    capacity: u64,
    counts: &'static Counts,
}

impl Drop for Book {
    fn drop(&mut self) {
        self.counts.kept.fetch_sub(self.capacity, Relaxed);
    }
}

/// A copy's place: kept with the copy, it counts the copy's bytes as alive
/// and its heap as kept until the copy is let go.
pub(crate) struct Placed {
    book: Arc<Book>,
    bytes: u64,
}

impl Drop for Placed {
    fn drop(&mut self) {
        self.book.counts.live.fetch_sub(self.bytes, Relaxed);
    }
}

/// Where in a heap whose next free offset is `next` a buffer of `size`
/// bytes goes (the offset, and the next free one after it); `None` if it
/// does not fit.
fn fit(next: u64, size: u64, capacity: u64) -> Option<(u64, u64)> {
    let at = next.checked_next_multiple_of(ALIGN)?;
    let end = at.checked_add(size.checked_next_multiple_of(ALIGN)?)?;
    (end <= capacity).then_some((at, end))
}

/// Whether one more heap may be made for a copy of `size` bytes, with
/// `live` bytes of copies alive and `kept` bytes of heaps kept.
fn may_grow(live: u64, kept: u64, size: u64, capacity: u64) -> bool {
    kept.saturating_add(capacity)
        <= live
            .saturating_add(size)
            .saturating_mul(2)
            .saturating_add(SLACK)
}

/// The heap placed in now, and its next free offset.
struct Now<H> {
    heap: H,
    next: u64,
    book: Arc<Book>,
}

/// The heaps copies are placed in, of `H` (a host heap; a stand-in in the
/// tests).
struct Slabs<H> {
    counts: &'static Counts,
    now: Option<Now<H>>,
}

/// Adapted from VODKA #1644 (larpcity/larp #6276, VictoryX-dev/Revive #110).
/// The old heap may call into the driver on final release, even if growth failed.
struct Placing<H> {
    placed: Option<(H, u64, Placed)>,
    gone: Option<H>,
}

impl<H: Clone> Slabs<H> {
    #[cfg(test)]
    fn place(&mut self, size: u64, make: impl FnOnce() -> Option<H>) -> Option<(H, u64, Placed)> {
        self.place_with_gone(size, false, |_| make()).placed
    }

    /// A heap and an offset in it, never placed before, for a buffer of
    /// `size` bytes, made by `make` if the last does not hold it; `None`
    /// for a copy to commit on its own.
    fn place_with_gone(&mut self, size: u64, compact: bool, make: impl FnOnce(u64) -> Option<H>) -> Placing<H> {
        self.place_limited(size, compact, HEAP, make)
    }

    fn place_limited(&mut self, size: u64, compact: bool, cap: u64, make: impl FnOnce(u64) -> Option<H>) -> Placing<H> {
        let mut out = Placing { placed: None, gone: None };
        if size == 0 || size > LARGEST {
            return out;
        }
        let bytes = size.next_multiple_of(ALIGN);
        let counts = self.counts;
        if let Some(n) = self.now.as_mut()
            && let Some((at, end)) = fit(n.next, bytes, n.book.capacity)
        {
            n.next = end;
            counts.live.fetch_add(bytes, Relaxed);
            let placed = Placed {
                book: n.book.clone(),
                bytes,
            };
            out.placed = Some((n.heap.clone(), at, placed));
            return out;
        }
        // Release the book before checking the budget. The last placed
        // copy, if any, still keeps its share of the accounting alive.
        out.gone = self.now.take().map(|n| n.heap);
        let live = counts.live.load(Relaxed);
        let kept = counts.kept.load(Relaxed);
        let capacity = next_capacity(compact, live, kept, bytes).min(cap);
        if !may_grow(live, kept, bytes, capacity) {
            return out;
        }
        let Some((at, end)) = fit(0, bytes, capacity) else { return out };
        let Some(heap) = make(capacity) else { return out };
        counts.kept.fetch_add(capacity, Relaxed);
        let book = Arc::new(Book { counts, capacity });
        counts.live.fetch_add(bytes, Relaxed);
        let placed = Placed {
            book: book.clone(),
            bytes,
        };
        self.now = Some(Now {
            heap: heap.clone(),
            next: end,
            book,
        });
        out.placed = Some((heap, at, placed));
        out
    }
}

// The two heap types have different budgets and mapping requirements.
// Do not let system memory occupancy prevent a VRAM allocation or vice
// versa. A slab never reuses a range, so a partial copy still starts zeroed.
static SHARED_COUNTS: Counts = Counts {
    live: AtomicU64::new(0),
    kept: AtomicU64::new(0),
};
// Separate whole-resource, window and upload lifetimes on compact cards.
// Growth still uses one lock and a single aggregate limit across all lanes.
const PRODUCERS: usize = 3;
static LOCAL: Mutex<[Slabs<ID3D12Heap>; 2 * PRODUCERS]> =
    Mutex::new([const { Slabs { counts: &COUNTS, now: None } }; 2 * PRODUCERS]);

// Under VRAM pressure a 64 KiB survivor should not pin the heap of a
// multi-MiB burst. Split each producer only while memory is tight. Each
// extra open heap is at most 2 MiB, still subject to the aggregate limit.
// No previously used offsets can be returned, even after a pressure change.
fn local_lane(size: u64, producer: usize, compact: bool, pressure: bool) -> (usize, u64) {
    if !compact {
        (0, HEAP)
    } else if pressure && size <= 2 * ALIGN {
        (PRODUCERS + producer, MEDIUM)
    } else {
        (producer, HEAP)
    }
}

fn next_capacity(compact: bool, live: u64, kept: u64, bytes: u64) -> u64 {
    let gap = kept.saturating_sub(live);
    // Reduce stranding for small buffers during long streaming sessions.
    // Large copies retain the normal burst size.
    // During sustained streaming, avoid repeatedly switching back to
    // 2 MiB growth as the gap crosses half the live set. Only use the
    // smaller slab for tiny requests, never for a large streaming burst.
    if compact && bytes <= 2 * ALIGN && gap >= 160 << 20 && gap >= live / 3 {
        return SMALL;
    }
    if compact && bytes <= 4 * ALIGN && gap >= 64 << 20 && gap >= live / 4 {
        return 2 << 20;
    }
    // At startup a full heap avoids extra driver calls. Switch only when
    // enough bytes are stranded or a live graphics edit needs room.
    if compact && (gap >= HEAP || crate::dlss::transition::reserving()) {
        COMPACT
    } else {
        HEAP
    }
}

// A single producer builds zero-initialized heaps off the recording
// threads. Only previously unused heaps enter this queue. Never wait for
// the producer. Two slots per size cost at most 6 MiB in total.
const SMALL: u64 = 1 << 20;
const MEDIUM: u64 = 2 << 20;
static SPARES: Mutex<[Vec<ID3D12Heap>; 2]> = Mutex::new([Vec::new(), Vec::new()]);
static DEPTH: AtomicU64 = AtomicU64::new(0);
static COLD_US: AtomicU64 = AtomicU64::new(0);

// Reclaiming idle resources and feeding the next allocation are different
// decisions. Keep one slot near the soft target. Stop on real budget risk.
// Use distinct start and stop thresholds to avoid toggling on a single frame.
fn depth_for(headroom: u64, old: u64) -> u64 {
    let floor = if old == 0 { 192 } else { 96 };
    let burst = if old == 2 { 640 } else { 896 };
    if headroom < floor << 20 { 0 } else if headroom < burst << 20 { 1 } else { 2 }
}

pub(crate) fn sample_budget(card: Option<crate::cardmem::Figures>) {
    let old = DEPTH.load(Relaxed);
    let next = card.map_or(0, |f| depth_for(f.budget.saturating_sub(f.used), old));
    if next != old { DEPTH.store(next, Relaxed); }
}

// Reuse the once-per-frame DXGI budget sample and its hysteresis.
pub(crate) fn direct_headroom() -> bool {
    depth() == 2
}

fn depth() -> usize {
    if crate::dlss::transition::reserving() { 0 } else { DEPTH.load(Relaxed) as usize }
}

pub(crate) fn cold_time_us() -> u64 { COLD_US.load(Relaxed) }

static WARM: AtomicU64 = AtomicU64::new(0);
static COLD: AtomicU64 = AtomicU64::new(0);

fn spare_index(capacity: u64) -> Option<usize> {
    match capacity { SMALL => Some(0), MEDIUM => Some(1), _ => None }
}

pub(crate) fn supply_stats() -> (u64, u64, u64) {
    let spares = SPARES.lock().unwrap_or_else(|e| e.into_inner());
    let bytes = spares[0].len() as u64 * SMALL + spares[1].len() as u64 * MEDIUM;
    (WARM.load(Relaxed), COLD.load(Relaxed), bytes)
}

fn refill(capacity: u64) {
    use std::sync::{OnceLock, mpsc};
    static REFILL: OnceLock<Option<mpsc::SyncSender<u64>>> = OnceLock::new();
    if spare_index(capacity).is_none() || depth() == 0 { return }
    let sender = REFILL.get_or_init(|| {
        let (tx, rx) = mpsc::sync_channel::<u64>(2);
        let work = move || {
            while let Ok(size) = rx.recv() {
                let Some(i) = spare_index(size) else { continue };
                // Bound each turn so a burst in one size cannot starve the other.
                for _ in 0..2 {
                    if SPARES.lock().unwrap_or_else(|e| e.into_inner())[i].len() >= depth() { break }
                    let Some(heap) = make(false, size) else { break };
                    let mut spare = SPARES.lock().unwrap_or_else(|e| e.into_inner());
                    if spare[i].len() >= depth() { break }
                    spare[i].push(heap);
                }
            }
        };
        std::thread::Builder::new().name("tea-copy-heaps".into()).spawn(work).ok().map(|_| tx)
    });
    if let Some(tx) = sender { let _ = tx.try_send(capacity); }
}

fn next_heap(capacity: u64) -> Option<ID3D12Heap> {
    if let Some(i) = spare_index(capacity) {
        let heap = SPARES.lock().unwrap_or_else(|e| e.into_inner())[i].pop();
        if heap.is_some() {
            WARM.fetch_add(1, Relaxed);
            return heap;
        }
        COLD.fetch_add(1, Relaxed);
        let start = std::time::Instant::now();
        let heap = make(false, capacity);
        COLD_US.fetch_add(start.elapsed().as_micros() as u64, Relaxed);
        return heap;
    }
    make(false, capacity)
}

pub(crate) fn occupancy() -> (u64, u64) {
    (COUNTS.live.load(Relaxed), COUNTS.kept.load(Relaxed))
}

fn local(size: u64, lane: usize) -> Option<(ID3D12Heap, u64, Placed)> {
    if !enabled() || size == 0 || size > LARGEST {
        return None;
    }
    let compact = crate::cardmem::tight_budget();
    let (index, cap) = local_lane(size, lane, compact, crate::cardmem::trim_idle());
    let out = LOCAL.lock().unwrap_or_else(|e| e.into_inner())[index]
        .place_limited(size, compact, cap, next_heap);
    drop(out.gone);
    if let Some((_, 0, placed)) = &out.placed {
        refill(placed.book.capacity);
    }
    out.placed
}
static SHARED: Mutex<Slabs<ID3D12Heap>> = Mutex::new(Slabs { counts: &SHARED_COUNTS, now: None });

/// Owned-copy slab placement defaults on (VGLALALA, vodka#1634).
fn enabled() -> bool {
    static ON: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
    crate::perf_flags::env_bool(&ON, "LARP_COPY_SLAB", "owned-copy slab heaps")
}

/// A fresh range for an owned copy, or None to commit on its own.
pub(crate) fn place(size: u64, window: bool) -> Option<(ID3D12Heap, u64, Placed)> {
    local(size, usize::from(window))
}

fn place_owned<H: Clone>(
    slabs: &Mutex<Slabs<H>>,
    size: u64,
    enabled: bool,
    make: impl FnOnce() -> Option<H>,
) -> Option<(H, u64, Placed)> {
    if !enabled {
        return None;
    }
    let out = slabs.lock().unwrap_or_else(|e| e.into_inner()).place_with_gone(size, false, |_| make());
    drop(out.gone);
    out.placed
}

/// Adapted from larpcity/larp#5400. Retain the heap on the resource
/// itself before publishing it, including when it is a staging buffer
/// whose lifetime can extend past the shadow's.
pub(crate) fn shadow_buffer(size: u64, shared: bool) -> Option<(windows::Win32::Graphics::Direct3D12::ID3D12Resource, Placed)> {
    static ON: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
    if size == 0 || size > LARGEST || !crate::perf_flags::env_bool(&ON, "LARP_SHADOW_SLABS", "pool small shadow buffers") {
        return None;
    }
    let (heap, offset, placed) = if shared {
        place_owned(&SHARED, size, true, || make(true, HEAP))?
    } else {
        local(size, 2)?
    };
    let buffer = crate::host::host()?.uav_buffer_from(&heap, offset, size)?;
    if !crate::poolheap::hold(&buffer, &heap) {
        return None;
    }
    crate::host::note_buffer(if shared { "shared" } else { "unordered access" }, &buffer, size);
    Some((buffer, placed))
}

fn properties(shared: bool) -> D3D12_HEAP_PROPERTIES {
    use windows::Win32::Graphics::Direct3D12::{
        D3D12_CPU_PAGE_PROPERTY_WRITE_BACK, D3D12_HEAP_TYPE_CUSTOM, D3D12_MEMORY_POOL_L0,
    };
    if shared {
        D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_CUSTOM,
            CPUPageProperty: D3D12_CPU_PAGE_PROPERTY_WRITE_BACK,
            MemoryPoolPreference: D3D12_MEMORY_POOL_L0,
            ..Default::default()
        }
    } else {
        D3D12_HEAP_PROPERTIES { Type: D3D12_HEAP_TYPE_DEFAULT, ..Default::default() }
    }
}

fn make(shared: bool, capacity: u64) -> Option<ID3D12Heap> {
    let host = crate::host::host()?;
    let counts = if shared { &SHARED_COUNTS } else { &COUNTS };
    let desc = D3D12_HEAP_DESC {
        SizeInBytes: capacity,
        Properties: properties(shared),
        Alignment: 0,
        Flags: D3D12_HEAP_FLAG_ALLOW_ONLY_BUFFERS,
    };
    let mut heap: Option<ID3D12Heap> = None;
    // SAFETY: plain creation.
    let made = unsafe { host.device.CreateHeap(&desc, &mut heap) };
    let Some(heap) = made.as_ref().ok().and(heap) else {
        static SAID: [std::sync::Once; 2] = [const { std::sync::Once::new() }; 2];
        SAID[usize::from(shared)].call_once(|| {
            tracing::warn!(error = ?made.err(), shared, "host copies: no heap to place them in: each is made on its own (said once)")
        });
        return None;
    };
    crate::hostmem::heap(crate::hostmem::Pool::Copies, &heap);
    crate::host::name(&heap, || if shared { "shared buffer copies".to_owned() } else { "GPU buffer copies".to_owned() });
    tracing::debug!(
        shared,
        live_mb = counts.live.load(Relaxed) >> 20,
        kept_mb = (counts.kept.load(Relaxed) + capacity) >> 20,
        "host copies: a heap made for buffer copies"
    );
    Some(heap)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn counts() -> &'static Counts {
        Box::leak(Box::default())
    }

    #[test]
    fn replaced_heap_releases_after_unlock_even_when_growth_fails() {
        use std::sync::Weak;

        struct Probe(Weak<Mutex<Slabs<Arc<Probe>>>>, Arc<AtomicU64>);
        impl Drop for Probe {
            fn drop(&mut self) {
                if let Some(slabs) = self.0.upgrade() {
                    assert!(slabs.try_lock().is_ok(), "heap released under the placement lock");
                    self.1.fetch_add(1, Relaxed);
                }
            }
        }

        for grow in [true, false] {
            let c = counts();
            let slabs = Arc::new(Mutex::new(Slabs { counts: c, now: None }));
            let released = Arc::new(AtomicU64::new(0));
            let make = || Arc::new(Probe(Arc::downgrade(&slabs), released.clone()));
            drop(place_owned(&slabs, ALIGN, true, || Some(make())).unwrap());
            slabs.lock().unwrap().now.as_mut().unwrap().next = HEAP;
            let next = place_owned(&slabs, ALIGN, true, || grow.then(make));
            assert_eq!(released.load(Relaxed), 1);
            assert_eq!(next.is_some(), grow);
            assert_eq!(slabs.lock().unwrap().now.is_some(), grow);
            assert_eq!(c.kept.load(Relaxed), if grow { HEAP } else { 0 });
            assert_eq!(c.live.load(Relaxed), if grow { ALIGN } else { 0 });
        }
    }

    #[test]
    fn failed_growth_preserves_outstanding_placements_and_allows_retry() {
        let c = counts();
        let slabs = Mutex::new(Slabs { counts: c, now: None });
        let old = place_owned(&slabs, ALIGN, true, || Some(1)).unwrap();
        slabs.lock().unwrap().now.as_mut().unwrap().next = HEAP;
        assert!(place_owned(&slabs, ALIGN, true, || None).is_none());
        assert_eq!((c.kept.load(Relaxed), c.live.load(Relaxed)), (HEAP, ALIGN));
        let new = place_owned(&slabs, ALIGN, true, || Some(2)).unwrap();
        assert_eq!((new.0, new.1), (2, 0));
        assert_eq!(c.kept.load(Relaxed), 2 * HEAP);
        drop(old);
        assert_eq!((c.kept.load(Relaxed), c.live.load(Relaxed)), (HEAP, ALIGN));
    }

    #[test]
    fn disabled_copy_slabs_fall_back_without_allocating_or_consuming_a_range() {
        let c = counts();
        let slabs = Mutex::new(Slabs { counts: c, now: None });
        assert!(place_owned(&slabs, ALIGN, false, || unreachable!()).is_none());
        assert!(place_owned(&slabs, ALIGN, true, || None).is_none());
        let a = place_owned(&slabs, ALIGN, true, || Some(1u32)).unwrap();
        assert!(place_owned(&slabs, ALIGN, false, || unreachable!()).is_none());
        let b = place_owned(&slabs, ALIGN, true, || unreachable!()).unwrap();
        assert_eq!((a.0, a.1, b.0, b.1), (1, 0, 1, ALIGN));
        assert_eq!((c.live.load(Relaxed), c.kept.load(Relaxed)), (2 * ALIGN, HEAP));
    }

    #[test]
    fn shared_placements_match_the_committed_buffer_mapping_and_have_their_own_budget() {
        use windows::Win32::Graphics::Direct3D12::*;
        let shared = properties(true);
        assert_eq!(shared.Type, D3D12_HEAP_TYPE_CUSTOM);
        assert_eq!(shared.CPUPageProperty, D3D12_CPU_PAGE_PROPERTY_WRITE_BACK);
        assert_eq!(shared.MemoryPoolPreference, D3D12_MEMORY_POOL_L0);
        assert_eq!(properties(false).Type, D3D12_HEAP_TYPE_DEFAULT);
        assert!(!std::ptr::eq(&COUNTS, &SHARED_COUNTS));
        assert!(shadow_buffer(0, true).is_none());
        assert!(shadow_buffer(LARGEST + 1, false).is_none());
    }

    #[test]
    fn copies_are_placed_one_after_another_on_64_kib() {
        assert_eq!(fit(0, 1, HEAP), Some((0, ALIGN)));
        assert_eq!(fit(ALIGN, 3 * ALIGN, HEAP), Some((ALIGN, 4 * ALIGN)));
        assert_eq!(fit(ALIGN + 1, ALIGN, HEAP), Some((2 * ALIGN, 3 * ALIGN)));
    }

    #[test]
    fn a_copy_that_does_not_fit_asks_for_a_new_heap() {
        assert_eq!(fit(HEAP - ALIGN, ALIGN, HEAP), Some((HEAP - ALIGN, HEAP)));
        assert_eq!(fit(HEAP - ALIGN, ALIGN + 1, HEAP), None);
        assert_eq!(fit(HEAP, 1, HEAP), None);
        assert_eq!(fit(u64::MAX - 1, ALIGN, HEAP), None);
    }

    #[test]
    fn the_largest_copy_fits_a_fresh_heap_many_times() {
        const { assert!(LARGEST <= HEAP / 16) };
        assert_eq!(fit(0, LARGEST, HEAP), Some((0, LARGEST)));
    }

    #[test]
    fn smaller_heaps_keep_their_actual_capacity_and_share_one_growth_limit() {
        let c = counts();
        let mut pool = Slabs { counts: c, now: None };
        let survivor = pool.place(ALIGN, || Some(0)).unwrap();
        pool.now.as_mut().unwrap().next = HEAP;
        let mut other = Slabs { counts: c, now: None };
        let mut leases = Vec::new();
        // Two stranded heaps force compact growth regardless of the edit timer.
        leases.push(other.place(ALIGN, || Some(1)).unwrap());
        for i in 0..5 {
            let item = pool.place_with_gone(LARGEST, true, |cap| {
                assert_eq!(cap, COMPACT);
                Some(i + 2)
            }).placed.unwrap();
            assert_eq!(item.1, (i as u64 % 4) * LARGEST);
            assert_eq!(item.0, if i < 4 { 2 } else { 6 });
            leases.push(item);
        }
        assert_eq!(c.kept.load(Relaxed), 2 * HEAP + 2 * COMPACT);
        drop(leases);
        assert_eq!(c.kept.load(Relaxed), 2 * HEAP + COMPACT);
        drop((pool, other, survivor));
        assert_eq!(c.kept.load(Relaxed), 0);
        assert_eq!(c.live.load(Relaxed), 0);
        assert!(!may_grow(0, SLACK, ALIGN, COMPACT));
    }

    #[test]
    #[ignore = "requires an isolated D3D12 adapter and copy heap worker"]
    fn warm_supply_returns_two_distinct_fresh_heaps() {
        crate::host::host().expect("D3D12 device");
        DEPTH.store(1, Relaxed);
        let wait = || {
            let deadline = std::time::Instant::now() + std::time::Duration::from_secs(5);
            while supply_stats().2 != SMALL {
                assert!(std::time::Instant::now() < deadline);
                std::thread::sleep(std::time::Duration::from_millis(1));
            }
            next_heap(SMALL).unwrap()
        };
        refill(SMALL);
        let first = wait();
        refill(SMALL);
        let second = wait();
        assert_ne!(first, second);
        // SAFETY: the two strong references hold live D3D12 objects.
        unsafe {
            assert_eq!(first.GetDesc().SizeInBytes, SMALL);
            assert_eq!(second.GetDesc().SizeInBytes, SMALL);
        }
        assert_eq!(supply_stats(), (2, 0, 0));
        DEPTH.store(2, Relaxed);
        refill(MEDIUM);
        let end = std::time::Instant::now() + std::time::Duration::from_secs(5);
        while supply_stats().2 != 2 * MEDIUM {
            assert!(std::time::Instant::now() < end);
            std::thread::sleep(std::time::Duration::from_millis(1));
        }
        DEPTH.store(0, Relaxed);
        let a = next_heap(MEDIUM).unwrap();
        let b = next_heap(MEDIUM).unwrap();
        assert_ne!(a, b);
        assert_eq!(supply_stats(), (4, 0, 0));
    }

    #[test]
    fn refill_follows_physical_headroom_with_hysteresis() {
        let mut depth = 0;
        for (room, expected) in [(0u64, 0), (150, 0), (192, 1), (900, 2),
            (650, 2), (630, 1), (820, 1), (115, 1), (95, 0), (190, 0), (200, 1)] {
            depth = depth_for(room << 20, depth);
            assert_eq!(depth, expected);
        }
    }

    #[test]
    fn traffic_snapshot_limits_stranding_without_shrinking_large_allocations() {
        for (live, kept) in [(445u64, 693u64), (510, 736), (442, 568)] {
            let bytes = |size| next_capacity(true, live << 20, kept << 20, size);
            assert_eq!(bytes(ALIGN), if kept - live >= 160 { SMALL } else { MEDIUM });
            assert_eq!(bytes(LARGEST), COMPACT);
            assert_eq!(next_capacity(false, live << 20, kept << 20, ALIGN), HEAP);
        }
    }

    #[test]
    fn pressure_separates_small_and_large_copies_with_one_budget() {
        for p in 0..PRODUCERS {
            assert_eq!(local_lane(ALIGN, p, false, true), (0, HEAP));
            assert_eq!(local_lane(ALIGN, p, true, false), (p, HEAP));
            assert_eq!(local_lane(2 * ALIGN, p, true, true), (PRODUCERS + p, MEDIUM));
            assert_eq!(local_lane(2 * ALIGN + 1, p, true, true), (p, HEAP));
        }
        let c = counts();
        c.kept.store(SLACK, Relaxed);
        let mut pool = Slabs::<usize> { counts: c, now: None };
        let out = pool.place_limited(ALIGN, true, MEDIUM, |_| panic!("must respect aggregate budget"));
        assert!(out.placed.is_none());
    }

    #[test]
    fn pressure_lanes_keep_fresh_offsets_across_pressure_changes() {
        let c = counts();
        let mut pools = [(); 2 * PRODUCERS].map(|_| Slabs { counts: c, now: None });
        let mut ends = Vec::new();
        let mut random = 0x12345678_u32;
        for i in 0..5000 {
            random = random.wrapping_mul(1664525).wrapping_add(1013904223);
            let size = 1 + u64::from(random % (LARGEST as u32));
            let (lane, cap) = local_lane(size, i % PRODUCERS, true, i % 7 < 5);
            let (heap, at, _) = pools[lane].place_limited(size, true, cap, |capacity| {
                assert!(capacity <= cap);
                ends.push((0, capacity));
                Some(ends.len()-1)
            }).placed.unwrap();
            assert!(at >= ends[heap].0 && at.is_multiple_of(ALIGN));
            ends[heap].0 = at + size.next_multiple_of(ALIGN);
            assert!(ends[heap].0 <= ends[heap].1);
        }
        drop(pools);
        assert_eq!(c.live.load(Relaxed), 0);
        assert_eq!(c.kept.load(Relaxed), 0);
    }

    #[test]
    fn pressure_lanes_release_transient_bursts_with_live_small_copies() {
        fn replay(split: bool) -> (u64, u64, usize) {
            let c = counts();
            let base = 440 << 20;
            let retained = 650 << 20;
            c.live.store(base, Relaxed);
            c.kept.store(retained, Relaxed);
            let mut pools = [(); 2 * PRODUCERS].map(|_| Slabs { counts: c, now: None });
            let mut pins = Vec::new();
            let mut heaps = 0;
            for _ in 0..48 {
                let mut short = Vec::new();
                for size in [LARGEST, ALIGN, LARGEST, LARGEST, LARGEST] {
                    let (lane, cap) = local_lane(size, 0, true, split);
                    let out = pools[lane].place_limited(size, true, cap, |_| { heaps += 1; Some(heaps) });
                    let (_, _, lease) = out.placed.unwrap();
                    if size == ALIGN { pins.push(lease); } else { short.push(lease); }
                }
            }
            let snapshot = (c.live.load(Relaxed) - base, c.kept.load(Relaxed) - retained, heaps);
            drop((pools, pins));
            assert_eq!(c.live.load(Relaxed), base);
            assert_eq!(c.kept.load(Relaxed), retained);
            snapshot
        }
        let old = replay(false);
        let new = replay(true);
        eprintln!("size isolation (live, kept, heaps) {old:?} -> {new:?}");
        assert_eq!(new.0, old.0);
        assert!(new.1 < old.1 && new.2 <= old.2);
    }

    #[test]
    fn small_survivors_retain_fewer_bytes_with_the_same_live_payload() {
        let c = counts();
        let base = 400 << 20;
        c.live.store(base, Relaxed);
        c.kept.store(base + (220 << 20), Relaxed);
        let mut pool = Slabs { counts: c, now: None };
        let mut pinned = Vec::new();
        for batch in 0..96 {
            for i in 0..32 {
                let item = pool.place_with_gone(ALIGN, true, |cap| {
                    assert_eq!(spare_index(cap), Some(0));
                    Some(batch)
                }).placed.unwrap();
                if i == 0 { pinned.push(item); }
            }
        }
        let retained = c.kept.load(Relaxed) - base - (220 << 20);
        assert_eq!(c.live.load(Relaxed) - base, 96 * ALIGN);
        assert_eq!(retained, 97 * SMALL);
        assert!(retained < 96 * MEDIUM);
        assert_eq!(spare_index(MEDIUM), Some(1));
        assert_eq!(spare_index(COMPACT), None);
        drop((pool, pinned));
        assert_eq!(c.kept.load(Relaxed), base + (220 << 20));
        assert_eq!(c.live.load(Relaxed), base);
    }

    #[test]
    fn window_survivors_do_not_retain_whole_resource_bursts() {
        fn replay(split: bool) -> (u64, u64, usize, usize) {
            let c = counts();
            let mut pools = [(); 2].map(|_| Slabs { counts: c, now: None });
            let mut pinned = Vec::new();
            let mut fallback = 0;
            let mut heaps = 0;
            for batch in 0..48 {
                let mut transient = Vec::new();
                for i in 0..128 {
                    let window = i % 8 == 0;
                    let result = pools[usize::from(window && split)]
                        .place_with_gone(ALIGN, true, |_| { heaps += 1; Some(batch) });
                    match result.placed {
                        Some((_, _, lease)) if window => pinned.push(lease),
                        Some((_, _, lease)) => transient.push(lease),
                        None => fallback += 1,
                    }
                }
            }
            (c.live.load(Relaxed), c.kept.load(Relaxed), fallback, heaps)
        }
        let mixed = replay(false);
        let split = replay(true);
        eprintln!("window replay (live, kept, fallbacks, heaps) {mixed:?} -> {split:?}");
        assert_eq!(split.0, 48 * 16 * ALIGN);
        assert!(split.1 < mixed.1 && split.2 < mixed.2);
        assert_eq!(next_capacity(true, 400 << 20, 790 << 20, ALIGN), SMALL);
        assert_eq!(next_capacity(true, 400 << 20, 790 << 20, 3 * ALIGN), MEDIUM);
        assert_eq!(next_capacity(true, 400 << 20, 790 << 20, 5 * ALIGN), COMPACT);
        assert_eq!(next_capacity(false, 400 << 20, 790 << 20, ALIGN), HEAP);
    }

    #[test]
    fn mixed_lifetime_replay_releases_upload_heaps() {
        fn replay(separate: bool) -> (u64, u64, u32, usize) {
            let c = counts();
            let mut pools = [(); 2].map(|_| Slabs { counts: c, now: None });
            let mut pinned = Vec::new();
            let mut refused = 0;
            let mut allocations = 0;
            for batch in 0..64 {
                let mut short = Vec::new();
                for i in 0..128 {
                    let upload = i % 16 != 0;
                    let result = pools[usize::from(separate && upload)]
                        .place_with_gone(ALIGN, separate, |_| { allocations += 1; Some(batch) });
                    match result.placed {
                        Some((_, _, lease)) if upload => short.push(lease),
                        Some((_, _, lease)) => pinned.push(lease),
                        None => refused += 1,
                    }
                }
            }
            (c.live.load(Relaxed), c.kept.load(Relaxed), refused, allocations)
        }
        let old = replay(false);
        let new = replay(true);
        eprintln!("copy replay (live, kept, committed fallbacks, heaps) {old:?} -> {new:?}");
        assert!(new.1 < old.1);
        assert!(new.2 < old.2);
        assert_eq!(new.0, 64 * 8 * ALIGN);
    }

    #[test]
    fn copies_and_heaps_are_counted_until_let_go() {
        let c = counts();
        let mut slabs = Slabs::<u32> {
            counts: c,
            now: None,
        };
        let a = slabs.place(1, || Some(1)).unwrap();
        let b = slabs.place(ALIGN + 1, || unreachable!()).unwrap();
        assert_eq!((a.0, a.1, b.0, b.1), (1, 0, 1, ALIGN));
        assert_eq!(
            (c.live.load(Relaxed), c.kept.load(Relaxed)),
            (3 * ALIGN, HEAP)
        );
        assert!(slabs.place(LARGEST + 1, || unreachable!()).is_none());
        drop((a, b));
        assert_eq!(c.live.load(Relaxed), 0);
        // The heap placed in now is still kept.
        assert_eq!(c.kept.load(Relaxed), HEAP);
        slabs.now = None;
        assert_eq!(c.kept.load(Relaxed), 0);
    }

    /// Places 200,000 copies of 64 KiB, the `n`th let go `life(n)` copies
    /// later (never for `None`), and checks after each that the heaps kept
    /// stay within twice the most copies alive so far, the slack and the
    /// heap being filled. Returns the copies placed, those left to commit,
    /// and the bytes of copies alive and of heaps kept at the end.
    fn churn(life: impl Fn(u32) -> Option<u32>) -> (u32, u32, u64, u64) {
        let c = counts();
        let mut slabs = Slabs::<u32> {
            counts: c,
            now: None,
        };
        let mut alive: std::collections::BTreeMap<u32, Vec<Placed>> = Default::default();
        let mut forever = Vec::new();
        let (mut placed, mut committed, mut most) = (0, 0, 0);
        for n in 0..200_000u32 {
            alive.remove(&n);
            match slabs.place(ALIGN, || Some(n)) {
                Some((_, _, p)) => {
                    placed += 1;
                    match life(n) {
                        Some(l) => alive.entry(n + l.max(1)).or_default().push(p),
                        None => forever.push(p),
                    }
                }
                None => committed += 1,
            }
            let (live, kept) = (c.live.load(Relaxed), c.kept.load(Relaxed));
            most = most.max(live);
            assert!(
                kept <= 2 * most + SLACK + HEAP,
                "kept {kept} most alive {most} at {n}"
            );
        }
        (
            placed,
            committed,
            c.live.load(Relaxed),
            c.kept.load(Relaxed),
        )
    }

    /// Copies let go after a few hundred others, as a frame's are: all are
    /// placed.
    #[test]
    fn short_lived_copies_are_all_placed() {
        let (placed, committed, _, kept) = churn(|n| Some(200 + n % 300));
        assert_eq!((placed, committed), (200_000, 0));
        // The copies of about two heaps alive at the end.
        assert!(kept <= 3 * HEAP, "kept {kept}");
    }

    /// Lifetimes from one copy to about 100,000, spread: the heaps kept stay
    /// within the bound, and every copy is placed or committed.
    #[test]
    fn staggered_lifetimes_stay_within_the_bound() {
        let (placed, committed, _, _) = churn(|n| Some(n.wrapping_mul(2_654_435_761) % 100_000));
        assert_eq!(placed + committed, 200_000);
    }

    /// One copy in seven kept for good pins every heap: past the bound the
    /// rest are committed on their own, and the heaps kept stay within it.
    #[test]
    fn copies_kept_for_good_fall_back_to_their_own_buffers() {
        let (placed, committed, _, _) = churn(|n| (n % 7 != 0).then_some(300));
        assert!(
            placed > 0 && committed > 0,
            "placed {placed} committed {committed}"
        );
    }
}
