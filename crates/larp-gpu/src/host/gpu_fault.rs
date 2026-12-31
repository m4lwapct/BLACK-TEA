//! Crash-only lookup for submissions no longer reachable through LINE.
//! A list may fault while another thread is still opening a helper list.
//! Keep weak handles to notes, never graphics resources or a COM reference.
use super::{FastMap, Note};
use std::sync::{Arc, LazyLock, Mutex, Weak};

pub(super) type Notes = Arc<Mutex<Vec<Note>>>;
type Registry = FastMap<usize, Weak<Mutex<Vec<Note>>>>;
static REGISTRY: LazyLock<Mutex<Registry>> = LazyLock::new(Mutex::default);

pub(super) fn register(key: usize) -> Notes {
    let notes = Notes::default();
    if super::dred_on() {
        REGISTRY.lock().unwrap_or_else(|e| e.into_inner()).insert(key, Arc::downgrade(&notes));
    }
    notes
}

pub(super) fn unregister(key: usize) {
    if super::dred_on() {
        REGISTRY.lock().unwrap_or_else(|e| e.into_inner()).remove(&key);
    }
}

pub(super) fn lookup(key: usize) -> Option<Notes> {
    REGISTRY.try_lock().ok()?.get(&key)?.upgrade()
}

// A foreign SDK may emit markers of its own. Never assign one of our
// shader names by ordinal if marker and note counts disagree.
pub(super) fn correlate(
    history: &[super::D3D12_AUTO_BREADCRUMB_OP], notes: &[Note], fault: Option<u64>,
) -> Option<Vec<(u32, String)>> {
    let markers = history.iter().enumerate()
        .filter(|(_, op)| **op == super::D3D12_AUTO_BREADCRUMB_OP_SETMARKER);
    if markers.clone().count() != notes.len() { return None; }
    Some(markers.zip(notes).map(|((at, _), (name, range))| {
        let place = fault.zip(*range).map(|(va, r)| super::fault_in(va, r));
        (at as u32, format!("{name}{}", place.unwrap_or_default()))
    }).collect())
}

// Keep only command list identities. This ring survives retirement of
// the submission and never needs the submission or flight locks. The CPU
// record describes an attempted send, not proof the GPU reached it.
#[derive(Clone, Copy)]
struct Attempt {
    key: usize,
    submission: u64,
    queue: usize,
    ordinal: usize,
}

const LIMIT: usize = 512;
static ATTEMPTS: Mutex<std::collections::VecDeque<Attempt>> =
    Mutex::new(std::collections::VecDeque::new());

pub(super) fn sending(submission: u64, queue: usize, keys: impl Iterator<Item = usize>) {
    let mut ring = ATTEMPTS.lock().unwrap_or_else(|e| e.into_inner());
    for (ordinal, key) in keys.enumerate() {
        if ring.len() == LIMIT { ring.pop_front(); }
        ring.push_back(Attempt { key, submission, queue, ordinal });
    }
}

#[derive(Default)]
pub(super) struct Progress {
    complete: usize,
    partial: usize,
    zero: usize,
    missing: usize,
    by_key: std::collections::HashMap<usize, Option<(u32, u32)>>,
}

impl Progress {
    pub(super) fn add(&mut self, key: usize, done: Option<u32>, count: u32) {
        let value = done.filter(|&n| n <= count && count != 0);
        match value {
            None => self.missing += 1,
            Some(n) if n == count => self.complete += 1,
            Some(0) => self.zero += 1,
            _ => self.partial += 1,
        }
        // A reused pointer in two DRED nodes is ambiguous.
        if key != 0 {
            self.by_key.entry(key).and_modify(|v| *v = None)
                .or_insert(value.map(|n| (n, count)));
        }
    }

    pub(super) fn summary(&self) -> String {
        let mut s = format!("; lists complete={} partial={} zero={} unknown={}",
            self.complete, self.partial, self.zero, self.missing);
        if self.partial == 0 && self.zero != 0 {
            s.push_str("; no operation localized inside a list");
        }
        if let Ok(ring) = ATTEMPTS.try_lock() {
            self.boundary(&mut s, &ring);
        }
        s
    }

    fn boundary(&self, out: &mut String, ring: &std::collections::VecDeque<Attempt>) {
        use std::fmt::Write;
        let mut seen = std::collections::HashSet::new();
        let mut tail = Vec::new();
        let (mut finished, mut pending) = (0, 0);
        for &a in ring.iter().rev() {
            if !seen.insert(a.key) { continue; }
            let Some(&Some((n, count))) = self.by_key.get(&a.key) else { continue };
            let complete = n == count;
            if complete {
                if finished >= 5 { continue; }
                finished += 1;
            } else {
                if pending >= 16 { continue; }
                pending += 1;
            }
            tail.push((a, n, count));
        }
        if tail.is_empty() { return; }
        out.push_str("; recent CPU sends in order (recorded labels only, not attribution)");
        for (a, n, count) in tail.into_iter().rev() {
            let _ = write!(out, " | submission={} q={} slot={} list={:#x} {n}/{count}",
                a.submission, a.queue, a.ordinal, a.key);
            let Some(notes) = lookup(a.key) else { continue };
            let Ok(notes) = notes.try_lock() else { continue };
            if notes.is_empty() { continue; }
            let _ = write!(out, " labels={}", notes.len());
            for (i, (name, _)) in notes.iter().enumerate() {
                if i < 2 || i + 2 >= notes.len() {
                    let _ = write!(out, " [{i}] {:.144}", name);
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::Graphics::Direct3D12::*;

    #[test]
    fn zero_progress_is_not_an_executing_shader() {
        let mut progress = Progress::default();
        progress.add(10, Some(4), 4);
        progress.add(11, Some(0), 661);
        progress.add(12, None, 2);
        let text = progress.summary();
        assert!(text.contains("complete=1 partial=0 zero=1 unknown=1"));
        assert!(text.contains("no operation localized"));
        let ring = [(10, 4), (11, 5), (12, 6)].into_iter().map(|(key, submission)|
            Attempt { key, submission, queue: 0, ordinal: 0 }).collect();
        let mut out = String::new();
        progress.boundary(&mut out, &ring);
        assert!(out.contains("submission=4") && out.contains("submission=5"));
        assert!(!out.contains("submission=6"));
        progress.add(11, Some(3), 10);
        let mut out = String::new();
        progress.boundary(&mut out, &ring);
        assert!(!out.contains("submission=5"));
        assert!(!progress.summary().contains("no operation localized"));
    }

    #[test]
    fn foreign_markers_are_never_attributed_to_a_shader() {
        let ops = [D3D12_AUTO_BREADCRUMB_OP_SETMARKER, D3D12_AUTO_BREADCRUMB_OP_DISPATCH,
            D3D12_AUTO_BREADCRUMB_OP_SETMARKER, D3D12_AUTO_BREADCRUMB_OP_BUILDRAYTRACINGACCELERATIONSTRUCTURE];
        let notes = [("dispatch test".to_string(), None), ("DXR TLAS".to_string(), None)];
        assert!(correlate(&ops, &notes[..1], None).is_none());
        let matched = correlate(&ops, &notes, None).unwrap();
        assert_eq!(matched[1].0, 2);
        let text = super::super::in_flight(&ops, &matched, 3);
        assert!(text.contains("DXR TLAS") && text.contains("BuildRaytracingAccelerationStructure"));
    }

    #[test]
    fn removed_list_can_be_found_without_the_submission_lock() {
        let id = usize::MAX;
        let notes = Notes::default();
        REGISTRY.lock().unwrap().insert(id, Arc::downgrade(&notes));
        assert!(Arc::ptr_eq(&notes, &lookup(id).unwrap()));
        drop(notes);
        assert!(lookup(id).is_none());
        REGISTRY.lock().unwrap().remove(&id);
    }
}
