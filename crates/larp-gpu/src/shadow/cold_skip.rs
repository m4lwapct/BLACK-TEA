//! Refreshes of host copies that pass over title memory nothing was written in
//! (`LARP_COLD_SKIP=0` disables, `LARP_COLD_SKIP=alt` alternates; on by default).
//!
//! A refresh walks every 64 KiB page of its range and compares the asking the
//! copy last took the page at with the asking that last found it written
//! (`crate::shadow::Shadow::copy_stale`). A large copy that many submissions
//! refresh is walked whole each time, mostly to find nothing.
//!
//! Each journal shard keeps, per 2 MiB chunk (`CHUNK_PAGES` 64 KiB pages,
//! aligned inside each 64 MiB shard), a monotonic mark of its last write note.
//! A copy keeps per chunk the mark seen when a walk of the whole chunk left
//! every page [`fresh`]. While that mark has not moved, no page of the chunk
//! can be stale, so the chunk is skipped in O(1).

use std::collections::BTreeMap;
use std::ops::Range;

/// Pages of a chunk: 2 MiB of 64 KiB pages.
pub(crate) const CHUNK_PAGES: usize = 32;

/// `LARP_COLD_SKIP`: 0 off, 1 on (default), 2 alternating (`alt`).
pub(crate) fn mode() -> u8 {
    static MODE: std::sync::OnceLock<u8> = std::sync::OnceLock::new();
    *MODE.get_or_init(|| {
        let val = std::env::var("LARP_COLD_SKIP").ok();
        match val.as_deref().map(str::trim).map(str::to_ascii_lowercase).as_deref() {
            Some("0" | "false" | "off" | "no") => 0,
            Some("alt") => 2,
            _ => 1,
        }
    })
}

/// Whether a page taken at asking `taken` (0: never) holds its last write,
/// found at asking `write` (0: none).
pub(crate) fn fresh(taken: u64, write: u64) -> bool {
    taken != 0 && write <= taken
}

// One ordered lookup covers the dirty bits, epochs and cold-skip mark of
// an entire 2 MiB region. The key stays sparse even on a large address space.
#[derive(Default)]
struct Block {
    mask: u32,
    asks: [u64; CHUNK_PAGES],
    mark: u64,
    high: u64,
    sub: Option<Box<Subpages>>,
}

// Only kernel-tracked regions need the extra 4 KiB history. Publish it
// under the same shard guard as the 64 KiB epoch, never a second tree.
#[derive(Default)]
struct Subpages {
    mask: u32,
    prior: [u64; CHUNK_PAGES],
    bits: [u16; CHUNK_PAGES],
}

impl Block {
    #[inline]
    fn selected(&self, base: usize, first: usize, last: usize) -> u32 {
        let lo = first.saturating_sub(base);
        let hi = (last - base).min(CHUNK_PAGES);
        self.mask & (u32::MAX << lo) & (u32::MAX >> (CHUNK_PAGES - hi))
    }
}

pub(crate) struct Written {
    blocks: BTreeMap<usize, Box<Block>>,
    notes: u64,
}

impl Written {
    pub(crate) const fn new() -> Self {
        Self { blocks: BTreeMap::new(), notes: 0 }
    }

    #[cfg(test)]
    pub(crate) fn insert(&mut self, page: usize, asking: u64) -> Option<u64> {
        self.note(page, asking, mode() != 0)
    }

    #[cfg(test)]
    pub(crate) fn clear_range(&mut self, first: usize, last: usize) {
        if first >= last { return }
        self.blocks.retain(|&chunk, b| {
            let base = chunk * CHUNK_PAGES;
            if base < last && first < base + CHUNK_PAGES {
                b.mask &= !b.selected(base, first, last);
                if let Some(sub) = &mut b.sub { sub.mask &= b.mask; }
                b.mark = 0;
            }
            b.mask != 0
        });
    }

    #[cfg(test)]
    fn note(&mut self, page: usize, asking: u64, mark: bool) -> Option<u64> {
        self.record(page, asking, mark, None)
    }

    #[inline]
    pub(crate) fn publish(&mut self, page: usize, asking: u64, kernel_mask: Option<u16>) -> Option<u64> {
        self.record(page, asking, mode() != 0, kernel_mask)
    }

    fn record(&mut self, page: usize, asking: u64, mark: bool, kernel_mask: Option<u16>) -> Option<u64> {
        let block = self.blocks.entry(page / CHUNK_PAGES).or_default();
        if mark {
            self.notes += 1;
            block.mark = self.notes;
        }
        let offset = page % CHUNK_PAGES;
        let bit = 1u32 << offset;
        let prev = (block.mask & bit != 0).then_some(block.asks[offset]);
        let before = prev.unwrap_or(0);
        if let Some(bits) = kernel_mask {
            let sub = block.sub.get_or_insert_with(Default::default);
            if before != asking {
                sub.mask |= bit;
                sub.prior[offset] = before;
                sub.bits[offset] = bits;
            } else if sub.mask & bit != 0 {
                sub.bits[offset] |= bits;
            }
        } else if let Some(sub) = &mut block.sub && sub.mask & bit != 0 {
            // A whole-page write in this epoch dominates all partial ones.
            if before != asking { sub.prior[offset] = before; }
            sub.bits[offset] = u16::MAX;
        }
        block.mask |= bit;
        block.asks[offset] = asking;
        // Never use this upper bound as proof of a write. Epochs may arrive
        // out of order and an overwritten maximum can be stale.
        block.high = block.high.max(asking);
        prev
    }

    #[inline]
    fn scan(&self, first: usize, last: usize, mut visit: impl FnMut(usize, &Block) -> bool) -> bool {
        if first >= last { return false }
        let start = first / CHUNK_PAGES;
        let end = (last - 1) / CHUNK_PAGES;
        if start == end {
            return self.blocks.get(&start).is_some_and(|b| visit(start, b));
        }
        self.blocks.range(start..=end).any(|(&c,b)| visit(c,b))
    }

    #[inline]
    pub(crate) fn newer(&self, first: usize, last: usize, since: u64) -> bool {
        self.any_matching(first, last, since, |_, w| w > since)
    }

    #[inline]
    pub(crate) fn any_matching(&self, first: usize, last: usize, floor: u64, mut pred: impl FnMut(usize, u64) -> bool) -> bool {
        self.scan(first, last, |chunk, block| {
            if floor != 0 && block.high <= floor { return false }
            let base = chunk * CHUNK_PAGES;
            let mut mask = block.selected(base, first, last);
            while mask != 0 {
                let i = mask.trailing_zeros() as usize;
                if pred(base + i, block.asks[i]) { return true }
                mask &= mask - 1;
            }
            false
        })
    }

    pub(crate) fn extend_subpages(&self, first: usize, last: usize, out: &mut Vec<(usize, u64, u64, u16)>) {
        self.scan(first, last, |chunk, b| {
            let Some(sub) = &b.sub else { return false };
            let base = chunk * CHUNK_PAGES;
            let mut mask = b.selected(base, first, last) & sub.mask;
            out.reserve(mask.count_ones() as usize);
            while mask != 0 {
                let i = mask.trailing_zeros() as usize;
                out.push((base + i, b.asks[i], sub.prior[i], sub.bits[i]));
                mask &= mask - 1;
            }
            false
        });
    }

    pub(crate) fn extend_noted(
        &self,
        first: usize,
        last: usize,
        mut marks: Option<&mut Vec<(usize, u64)>>,
        out: &mut Vec<(usize, u64)>,
    ) {
        self.scan(first, last, |chunk, b| {
            if b.mark != 0 && let Some(m) = marks.as_mut() {
                m.push((chunk, b.mark));
            }
            let base = chunk * CHUNK_PAGES;
            let mut mask = b.selected(base, first, last);
            out.reserve(mask.count_ones() as usize);
            while mask != 0 {
                let i = mask.trailing_zeros() as usize;
                out.push((base + i, b.asks[i]));
                mask &= mask - 1;
            }
            false
        });
    }
}

#[test]
fn journal_matches_page_tree_across_sparse_overlapping_and_reordered_writes() {
    let mut actual = Written::new();
    let mut plain = BTreeMap::new();
    let mut marks = BTreeMap::new();
    let mut seed = 97u64;
    let mut count = 0;
    for n in 0..10000 {
        seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1);
        let p = ((seed >> 28) % 512) as usize + if n % 7 == 0 { 1 << 20 } else { 0 };
        let epoch = seed % 173;
        let mark = n % 4 != 0;
        assert_eq!(actual.note(p, epoch, mark), plain.insert(p,epoch));
        if mark { count += 1; marks.insert(p/32, count); }
        if n % 53 == 0 {
            actual.clear_range(p,p+13);
            plain.retain(|&k,_| !(p..p+13).contains(&k));
            marks.retain(|&k,_| !(p/32..(p+13).div_ceil(32)).contains(&k));
        }
        let hi = p + n % 82;
        let (mut entries,mut hits) = (Vec::new(), Vec::new());
        actual.extend_noted(p, hi, Some(&mut hits), &mut entries);
        assert!(entries.into_iter().eq(plain.range(p..hi).map(|(&a,&b)| (a,b))));
        if p < hi {
            assert!(hits.into_iter().eq(marks.range(p/32..hi.div_ceil(32)).map(|(&a,&b)| (a,b))));
        }
        assert_eq!(actual.newer(p,hi,epoch),plain.range(p..hi).any(|(_, &v)| v > epoch));
        assert_eq!(actual.any_matching(p,hi,0,|_,v| v==0), plain.range(p..hi).any(|(_, &v)| v==0));
    }
}

#[test]
fn subpage_history_matches_separate_map_across_whole_writes_and_sparse_gaps() {
    let mut actual = Written::new();
    let mut pages = BTreeMap::new();
    let mut masks = BTreeMap::new();
    let mut seed = 7u64;
    for n in 1..16000 {
        seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1);
        let page = ((seed >> 30) % 2048) as usize;
        let now = seed % 29 + 1;
        let before = pages.insert(page, now).unwrap_or(0);
        let bits = (n % 3 != 0).then_some((seed >> 16) as u16);
        actual.publish(page, now, bits);
        if let Some(b) = bits {
            if before != now {
                masks.insert(page, (now,before,b));
            } else if let Some((at,_,mask)) = masks.get_mut(&page) && *at == now {
                *mask |= b;
            }
        } else if let Some(entry) = masks.get_mut(&page) {
            *entry = (now,if entry.0 == now { entry.1 } else { before },u16::MAX);
        }
        if n%23==0 {
            let mut out = Vec::new();
            actual.extend_subpages(page, page+128, &mut out);
            assert!(out.into_iter().eq(masks.range(page..page+128).map(|(&p,&(a,b,m))| (p,a,b,m))));
        }
    }
}

/// Pages `[first, last]` split at 2 MiB chunk boundaries.
pub(crate) fn spans(first: usize, last: usize) -> impl Iterator<Item = Range<usize>> {
    (first / CHUNK_PAGES..=last / CHUNK_PAGES).map(move |chunk| {
        (chunk * CHUNK_PAGES).max(first)..((chunk + 1) * CHUNK_PAGES).min(last + 1)
    })
}

/// Per-chunk verification cursor for a single `copy_stale` pass.
pub(crate) struct Chunks<'a> {
    pages: Range<usize>,
    verified: &'a mut Vec<u64>,
    marks: &'a [(usize, u64)],
}

impl<'a> Chunks<'a> {
    /// Initializes a chunk cursor over `pages` using `verified` and journal `marks`.
    pub(crate) fn new(
        verified: &'a mut Vec<u64>,
        pages: Range<usize>,
        marks: &'a [(usize, u64)],
    ) -> Self {
        let count = pages
            .end
            .div_ceil(CHUNK_PAGES)
            .saturating_sub(pages.start / CHUNK_PAGES);
        verified.resize(count, 0);
        Chunks {
            pages,
            verified,
            marks,
        }
    }

    fn of(&self, page: usize) -> (usize, u64) {
        let chunk = page / CHUNK_PAGES;
        let mark = self
            .marks
            .binary_search_by_key(&chunk, |m| m.0)
            .map_or(0, |i| self.marks[i].1);
        (chunk.saturating_sub(self.pages.start / CHUNK_PAGES), mark)
    }

    /// True if every page of `span` was verified fresh and its chunk mark has
    /// not advanced since.
    pub(crate) fn unchanged(&self, span: &Range<usize>) -> bool {
        let (at, mark) = self.of(span.start);
        self.verified.get(at).is_some_and(|&v| v != 0 && mark < v)
    }

    /// Records completion of `span`: stores `mark + 1` if all pages in the
    /// copy's slice of this chunk were walked and left fresh.
    pub(crate) fn walked(&mut self, span: &Range<usize>, all_fresh: bool) {
        let chunk = span.start / CHUNK_PAGES;
        let whole = span.start <= (chunk * CHUNK_PAGES).max(self.pages.start)
            && span.end >= ((chunk + 1) * CHUNK_PAGES).min(self.pages.end);
        if all_fresh && whole {
            let (at, mark) = self.of(span.start);
            if let Some(slot) = self.verified.get_mut(at) {
                *slot = mark + 1;
            }
        }
    }
}

#[cfg(test)]
#[allow(clippy::single_range_in_vec_init)]
mod tests {
    use super::*;

    struct Rig {
        pages: Range<usize>,
        copied: Vec<u64>,
        verified: Vec<u64>,
        written: Written,
        asked: u64,
    }

    type Walk = (Vec<Range<usize>>, usize);

    impl Rig {
        fn new(base: usize, pages: usize) -> Self {
            Rig {
                pages: base..base + pages,
                copied: vec![0; pages],
                verified: Vec::new(),
                written: Written::new(),
                asked: 0,
            }
        }

        fn ask(&mut self) -> u64 {
            self.asked += 1;
            self.asked
        }

        fn write(&mut self, page: usize) {
            let asking = self.ask();
            self.written.note(page, asking, true);
        }

        fn refresh(&mut self, first: usize, last: usize, skip: bool) -> Walk {
            let now = self.ask();
            self.refresh_at(now, first, last, skip, |_| true)
        }

        fn refresh_at(
            &mut self,
            now: u64,
            first: usize,
            last: usize,
            skip: bool,
            whole: impl Fn(usize) -> bool,
        ) -> Walk {
            let mut marks = Vec::new();
            let mut noted = Vec::new();
            self.written
                .extend_noted(first, last + 1, skip.then_some(&mut marks), &mut noted);
            let written: BTreeMap<_, _> = noted.into_iter().collect();
            let mut chunks =
                skip.then(|| Chunks::new(&mut self.verified, self.pages.clone(), &marks));
            let (mut runs, mut run, mut passed) = (Vec::new(), None, 0);
            for span in spans(first, last) {
                if chunks.as_ref().is_some_and(|c| c.unchanged(&span)) {
                    runs.extend(run.take().map(|a| a..span.start));
                    passed += span.len();
                    continue;
                }
                let mut all_fresh = true;
                for page in span.clone() {
                    let write = written.get(&page).copied().unwrap_or(0);
                    let at = &mut self.copied[page - self.pages.start];
                    if !fresh(*at, write) {
                        if whole(page) {
                            *at = now;
                        }
                        all_fresh &= fresh(*at, write);
                        run.get_or_insert(page);
                    } else {
                        runs.extend(run.take().map(|a| a..page));
                    }
                }
                if let Some(chunks) = chunks.as_mut() {
                    chunks.walked(&span, all_fresh);
                }
            }
            runs.extend(run.map(|a| a..last + 1));
            (runs, passed)
        }
    }

    #[test]
    fn spans_are_cut_where_chunks_begin() {
        assert_eq!(spans(5, 5).collect::<Vec<_>>(), [5..6]);
        assert_eq!(
            spans(31, 64).collect::<Vec<_>>(),
            [31..32, 32..64, 64..65]
        );
    }

    #[test]
    fn the_first_walk_takes_all_and_the_next_passes_over_all() {
        let mut r = Rig::new(40, 100);
        assert_eq!(r.refresh(40, 139, true), (vec![40..140], 0));
        assert_eq!(r.refresh(40, 139, true), (vec![], 100));
    }

    #[test]
    fn a_write_has_its_chunk_walked_and_no_other() {
        let mut r = Rig::new(0, 128);
        r.refresh(0, 127, true);
        r.write(70);
        assert_eq!(r.refresh(0, 127, true), (vec![70..71], 96));
        assert_eq!(r.refresh(0, 127, true), (vec![], 128));
    }

    #[test]
    fn a_chunk_walked_in_part_is_not_remembered() {
        let mut r = Rig::new(0, 64);
        r.refresh(0, 39, true);
        assert_eq!(r.refresh(0, 63, true), (vec![40..64], 32));
    }

    #[test]
    fn a_page_taken_in_part_keeps_its_chunk_walked() {
        let mut r = Rig::new(0, 32);
        let now = r.ask();
        r.refresh_at(now, 0, 31, true, |p| p != 5);
        assert_eq!(r.refresh(0, 31, true), (vec![5..6], 0));
    }

    #[test]
    fn a_write_numbered_after_the_standing_asking_keeps_its_chunk_walked() {
        let mut r = Rig::new(0, 32);
        r.refresh(0, 31, true);
        let standing = r.ask();
        r.write(3);
        for _ in 0..2 {
            assert_eq!(
                r.refresh_at(standing, 0, 31, true, |_| true),
                (vec![3..4], 0)
            );
        }
        assert_eq!(r.refresh(0, 31, true), (vec![3..4], 0));
        assert_eq!(r.refresh(0, 31, true), (vec![], 32));
    }

    #[test]
    fn a_passed_over_chunk_ends_a_run_where_it_starts() {
        let mut r = Rig::new(0, 96);
        r.refresh(32, 63, true);
        assert_eq!(r.refresh(0, 95, true), (vec![0..32, 64..96], 32));
    }

    #[test]
    fn the_same_runs_with_and_without_the_skip() {
        let (mut on, mut off) = (Rig::new(17, 300), Rig::new(17, 300));
        let mut x: u64 = 0x2545_f491_4f6c_dd1d;
        let mut next = move |n: usize| {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            (x % n as u64) as usize
        };
        let (mut standing, mut passed) = (None, 0);
        for _ in 0..20_000 {
            match next(8) {
                0 | 1 => {
                    let p = 17 + next(300);
                    on.write(p);
                    off.write(p);
                }
                2 => {
                    let asking = on.ask();
                    assert_eq!(asking, off.ask());
                    standing = Some(asking);
                }
                3 => standing = None,
                _ => {
                    let a = 17 + next(300);
                    let b = (a + next(200)).min(316);
                    let new = on.ask();
                    assert_eq!(new, off.ask());
                    let now = standing.unwrap_or(new);
                    let (head, tail) = (next(2) == 0, next(2) == 0);
                    let whole = move |p| !(p == a && head || p == b && tail);
                    let (runs_on, skipped) = on.refresh_at(now, a, b, true, whole);
                    let (runs_off, none) = off.refresh_at(now, a, b, false, whole);
                    assert_eq!(runs_on, runs_off);
                    assert_eq!(on.copied, off.copied);
                    assert_eq!(none, 0);
                    passed += skipped;
                }
            }
        }
        assert!(passed > 0);
    }

    #[test]
    fn every_note_moves_its_chunks_mark_and_none_while_off() {
        let mut w = Written::new();
        w.note(3, 9, false);
        let mut marks = Vec::new();
        let mut noted = Vec::new();
        w.extend_noted(0, 64, Some(&mut marks), &mut noted);
        assert_eq!(noted, [(3, 9)]);
        assert!(marks.is_empty());
        w.note(3, 9, true);
        w.note(33, 9, true);
        noted.clear();
        w.extend_noted(0, 64, Some(&mut marks), &mut noted);
        assert_eq!(marks, [(0, 1), (1, 2)]);
        w.note(3, 9, true);
        marks.clear();
        noted.clear();
        w.extend_noted(0, 32, Some(&mut marks), &mut noted);
        assert_eq!(marks, [(0, 3)]);
        assert!(w.any_matching(33, 34, 0, |p, w| (p, w) == (33, 9)));
    }
}
