//! D3D12 encoder for graphics and compute root layouts. Lower the root
//! layout once when the PSO is built. Keep only indices: the current list
//! still owns descriptor residency, buffer refreshes and resource lifetimes.
use super::*;
use crate::pipeline::host::Stage;
use larp_shader::emit::{SLOT_MEMORY, SLOT_SHIFTS, SLOT_STRIDES, SLOT_TABLES};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Source {
    List,
    Strides,
    Shifts,
    Constant(u8),
    Buffer { slot: u8, biased: bool },
}

#[derive(Debug)]
pub(crate) struct Material {
    views: Box<[(Source, u32)]>,
    pub(super) writes: bool,
    pub(super) promoted_views: bool,
    // Preserve root order, including repeated slots separated by other roots.
    sampler_runs: Box<[(u8, usize)]>,
    pub(super) promoted_slots: Option<Slots>,
    data: Option<(u32, usize)>,
    compact: Option<Compact>,
    short: Option<ShortRoots>,

}

fn source(slot: u8, biased: bool) -> Option<Source> {
    Some(match slot {
        SLOT_TABLES => Source::List,
        SLOT_STRIDES => Source::Strides,
        SLOT_SHIFTS => Source::Shifts,
        SLOT_MEMORY => return None,
        s if larp_shader::emit::sites::is_rtas_slot(s) => return None,
        _ => Source::Buffer { slot, biased },
    })
}

// A stage can touch a table dozens of times. Deduplicate parameters at
// PSO creation, but take the actual addresses and versions on this draw.
#[derive(Debug, Default, PartialEq, Eq)]
pub(super) struct Slots {
    indices: [u8; PROMOTED_STAGE_MAX_TABLES],
    // Largest inclusive byte offset across all resources of this stage.
    last_byte: u64,
    count: u8,
}

impl Slots {
    fn new(slots: impl Iterator<Item = (u8, u32)>) -> Option<Self> {
        let mut out = Self::default();
        for (slot, entry) in slots {
            out.last_byte = out.last_byte.max(u64::from(entry) * 32 + 31);
            let n = usize::from(out.count);
            if !out.indices[..n].contains(&slot) {
                *out.indices.get_mut(n)? = slot;
                out.count += 1;
            }
        }
        Some(out)
    }

    #[inline]
    pub(super) fn last_read(&self, tables: &[PromotedTableSnapshot]) -> u64 {
        // A single conservative bound also covers sparse bundles. Unknown
        // layouts or address overflow force the ordinary invalidation path.
        if tables.is_empty() || tables.len() != usize::from(self.count) {
            return u64::MAX;
        }
        let base = tables.iter().map(|t| t.table_addr).max().unwrap_or(u64::MAX);
        base.saturating_add(self.last_byte)
    }

    #[inline]
    pub(super) fn snapshot(
        &self,
        roots: &[Root],
        tables: &[SlotTable],
    ) -> Option<([PromotedTableSnapshot; PROMOTED_STAGE_MAX_TABLES], u8)> {
        let mut out = [PromotedTableSnapshot::default(); PROMOTED_STAGE_MAX_TABLES];
        for (i, &slot) in self.indices[..usize::from(self.count)].iter().enumerate() {
            out[i] = snapshot_table_slot(roots, tables, slot)?;
        }
        Some((out, self.count))
    }
}

fn promoted_slots(s: &Stage) -> Option<Slots> {
    let n = s.promoted_srvs.len()
        + s.promoted_table_srvs.len()
        + usize::from(s.promoted_bundle.is_some())
        + s.promoted_cbvs.len();
    if n == 0
        || n > PROMOTED_STAGE_MAX_ARGS
        || !s.promoted_table_uavs.is_empty()
        || s.promoted_uav_bundle.is_some()
    {
        return None;
    }
    Slots::new(
        s.promoted_srvs
            .iter()
            .map(|t| (t.1, t.2))
            .chain(s.promoted_table_srvs.iter().map(|t| (t.1, t.2)))
            .chain(
                s.promoted_bundle
                    .iter()
                    .flat_map(|b| b.entries.iter().map(|t| (t.2, t.3))),
            )
            .chain(s.promoted_cbvs.iter().map(|t| (t.0, t.1))),
    )
}

fn runs(slots: impl Iterator<Item = u8>) -> Box<[(u8, usize)]> {
    let mut groups = Vec::new();
    for (i, slot) in slots.enumerate() {
        match groups.last_mut() {
            Some((prior, end)) if *prior == slot => *end = i + 1,
            _ => groups.push((slot, i + 1)),
        }
    }
    groups.into_boxed_slice()
}

// Captured traffic stages usually take two or three list offsets and
// one optional constant. Decode this shape once per stage. Never cache
// a descriptor address, the constant value or a list placement here.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) struct Compact {
    tables: u8,
    constant: Option<(u8, u8)>,
}

impl Compact {
    pub(super) fn decode(n: usize, lists: bool, ops: &[crate::bind_plan::Op]) -> Option<Self> {
        use crate::bind_plan::Op;
        if !lists || !matches!(n, 16 | 20) {
            return None;
        }
        let (tables, constant) = match ops {
            [tables @ .., Op::Copy { dst, slot: 4, first, count: 1 }]
                if usize::from(*dst) < n && *dst >= 11 && *first <= 1 =>
                    (tables, Some((*dst, *first as u8))),
            _ => (ops, None),
        };
        if !(2..=3).contains(&tables.len()) { return None; }
        for (i, &op) in tables.iter().enumerate() {
            let slot = i as u8;
            if op != (Op::Table { dst: 8 + slot, slot, hint: slot }) { return None; }
        }
        Some(Self { tables: tables.len() as u8, constant })
    }

    #[inline]
    pub(super) fn words(self, state: &State, compute: bool) -> [u32; 20] {
        let placed = state.scratch.tables.as_deref().map_or(&[][..], |s| s.starts.as_slice());
        let offset = |slot| placed_word(placed, slot, slot)
            .unwrap_or_else(|| state.user_value(compute, slot, RootType::Table, 0));
        let mut words = [0; 20];
        // The common case has contiguous table placements in parameter
        // order. Keep the full resolver for gaps and rebinding.
        match placed {
            [a,b,c,..] if self.tables == 3 && (a.slot,b.slot,c.slot)==(0,1,2) => {
                words[8] = (a.offset * 8) as u32;
                words[9] = (b.offset * 8) as u32;
                words[10] = (c.offset * 8) as u32;
            }
            [a,b,..] if self.tables == 2 && (a.slot,b.slot)==(0,1) => {
                words[8] = (a.offset * 8) as u32;
                words[9] = (b.offset * 8) as u32;
            }
            _ => {
                words[8] = offset(0);
                words[9] = offset(1);
                if self.tables == 3 { words[10] = offset(2); }
            }
        }
        if let Some((dst, first)) = self.constant {
            words[usize::from(dst)] = state.user_value(compute, 4, RootType::Constants, u32::from(first));
        }
        words
    }
}

// Short graphics and compute layouts carry up to three table starts,
// followed by an optional packed shift or a pair of constants. Only the
// instructions are cached. All table addresses and data remain per draw.
#[derive(Debug, Clone, Copy)]
struct ShortRoots {
    tables: [(u8,u8,u8); 3],
    count: u8,
    lists: bool,
    tail: Option<crate::bind_plan::Op>,
}

impl ShortRoots {
    fn decode(n: usize, lists: bool, ops: &[crate::bind_plan::Op]) -> Option<Self> {
        use crate::bind_plan::Op;
        if !(1..=32).contains(&n) { return None; }
        let (tables, tail) = match ops.split_last()? {
            (&op @ Op::Shifts{dst}, rest) if usize::from(dst) < n => (rest, Some(op)),
            (&op @ Op::Copy{dst, count:1..=2, ..}, rest)
                if usize::from(dst)+2 <= n => (rest, Some(op)),
            _ => (ops, None),
        };
        if !(1..=3).contains(&tables.len()) { return None; }
        let mut out = Self {tables:[(0,0,0);3], count:tables.len() as u8, lists, tail};
        for (i,&op) in tables.iter().enumerate() {
            let Op::Table{dst,slot,hint} = op else { return None };
            if usize::from(dst) >= n { return None; }
            out.tables[i]=(dst,slot,hint);
        }
        Some(out)
    }

    #[inline]
    fn words(&self,state:&State,compute:bool,shifts:u32) -> [u32;32] {
        use crate::bind_plan::{Op,copy_words};
        let placed=if self.lists { state.scratch.tables.as_deref() } else { None };
        let mut out=[0;32];
        for &(dst,slot,hint) in &self.tables[..usize::from(self.count)] {
            out[dst as usize]=placed.and_then(|p| placed_word(&p.starts,slot,hint))
                .unwrap_or_else(||state.user_value(compute,slot,RootType::Table,0));
        }
        match self.tail {
            Some(Op::Shifts{dst})=>out[dst as usize]=shifts,
            Some(Op::Copy{dst,slot,first,count})=>{
                let words=&mut out[dst as usize..][..count as usize];
                match state.roots_ref(compute).get(slot as usize) {
                    Some(Root::Constants(c))=>copy_words(words,c,first),
                    _=>words[0]=state.user_value(compute,slot,RootType::Constants,first),
                }
            }
            _=>{}
        }
        out
    }
}

fn lower_stage(s: &Stage) -> Option<Material> {
    let plan = &s.plan;
    // Leave ray structures, memory address translation and quad variants
    // on the general interpreter. Other writers retain normal UAV handling.
    if plan.memory
        || plan.structures
        || s.walks_listed
        || s.heap_structures
        || s.quad
        || s.root_uavs
            .iter()
            .any(|&(slot, _)| crate::rt::is_positions_slot(slot))
    {
        return None;
    }
    let data = match s.user_data {
        None => None,
        Some((param, n)) if n <= 64 && plan.program.is_some() => Some((param, n as usize)),
        _ => return None,
    };
    let views = s
        .root_cbvs
        .iter()
        .map(|&(slot, param)| Some((Source::Constant(slot), param)))
        .chain(
            s.root_srvs
                .iter()
                .map(|&(slot, param)| Some((source(slot, plan.biased(slot))?, param))),
        )
        .collect::<Option<Box<[_]>>>()?;
    let promoted_views = !s.promoted_table_srvs.is_empty()
        || s.promoted_bundle.is_some()
        || !s.promoted_table_uavs.is_empty()
        || s.promoted_uav_bundle.is_some();
    let compact = data.and_then(|(_, n)| Compact::decode(n, plan.lists, plan.program.as_deref()?));
    let short = if compact.is_none() {
        data.and_then(|(_, n)| ShortRoots::decode(n, plan.lists, plan.program.as_deref()?))
    } else { None };
    Some(Material {
        views,
        data,
        compact, short,
        writes: s.translated().stores,
        promoted_views,
        promoted_slots: promoted_slots(s),
        sampler_runs: if plan.lists {
            Box::new([])
        } else {
            runs(plan.table_used.iter().map(|u| u.slot))
        },
    })
}

pub(crate) fn lower(stages: &[Stage]) -> Option<Box<[Material]>> {
    static ENABLE: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
    if cfg!(feature = "diagnostics")
        || stages.is_empty()
        || !*ENABLE.get_or_init(|| std::env::var("BLACK_TEA_NATIVE_MESH").as_deref() == Ok("1"))
    {
        return None;
    }
    stages.iter().map(lower_stage).collect()
}

impl State {
    /// Resolve the heap once per consecutive root, instead of asking for
    /// the same owner of each SRV/CBV/UAV that cannot name a sampler.
    /// Slots remain live reads and retain the original order and bounds.
    #[inline]
    pub(super) fn native_samplers(&self, m: &Material, used: &[UsedResource], compute: bool) {
        let roots = self.roots_ref(compute);
        let mut start = 0;
        for &(slot, end) in &m.sampler_runs {
            let from = start;
            start = end;
            let Some(&Root::Table(table)) = roots.get(usize::from(slot)) else {
                continue;
            };
            let Some(heap) = self.heap_of(table) else {
                continue;
            };
            if !heap.samplers() {
                continue;
            }
            let Some(host) = heap.host() else { continue };
            for u in &used[from..end] {
                let handle = table + u64::from(u.table_offset_dwords) * 4;
                if let Some(i) = heap.index(handle)
                    && i < host.count()
                {
                    host.mirror_sampler_fast(i, handle);
                }
            }
        }
    }

    /// Set the prepared root parameters in declaration order. The
    /// acquisition logic is shared with the general path, including null SRVs.
    #[inline]
    pub(super) fn emit_material(
        &mut self,
        list: &HostList,
        m: &Material,
        stage: &Stage,
        list_view: Option<D3D12_GPU_DESCRIPTOR_HANDLE>,
        shifts: u32,
        compute: bool,
    ) -> bool {
        if let Some((param, n)) = m.data {
            if let Some(layout) = m.compact {
                let words = layout.words(self, compute);
                // SAFETY: decode only accepts the original 16 and 20 word layouts.
                unsafe { self.sent.constants(list, compute, param, &words[..n]) };
            } else if let Some(layout) = &m.short {
                let words = layout.words(self, compute, shifts);
                // SAFETY: ShortRoots checked the original parameter length and all writes.
                unsafe { self.sent.constants(list, compute, param, &words[..n]) };
            } else {
                let mut values = [0u32; 64];
                let out = &mut values[..n];
                let program = stage
                    .plan
                    .program
                    .as_deref()
                    .expect("validated native root program");
                if !self.planned_words(program, out, compute, stage.plan.lists, shifts, None) {
                    return false;
                }
                // SAFETY: n is the original root parameter length.
                unsafe { self.sent.constants(list, compute, param, out) };
            }
        }
        for &(src, param) in &m.views {
            let (kind, addr) = match src {
                Source::List => (Arg::Table, list_view.map(|v| v.ptr)),
                Source::Strides => (Arg::Srv, self.heap_buffers(list)),
                Source::Shifts => (Arg::Srv, self.view_shifts(list)),
                Source::Constant(slot) => {
                    let Some(&Root::View(a, n)) = self.roots_ref(compute).get(usize::from(slot))
                    else {
                        continue;
                    };
                    let address = match self.constant_address(list, a, n) {
                        Ok(Some(gpu)) => gpu,
                        Ok(None) => continue,
                        Err(_) => return false,
                    };
                    (Arg::Cbv, Some(address))
                }
                Source::Buffer { slot, biased } => {
                    let gpu = match self.roots_ref(compute).get(usize::from(slot)) {
                        Some(&Root::View(a, n)) => {
                            let Ok(gpu) = self.root_srv(list, a, n, biased) else {
                                return false;
                            };
                            gpu
                        }
                        _ => None,
                    };
                    if !root_srv_at(&mut self.sent, list, gpu, param, compute) {
                        return false;
                    }
                    continue;
                }
            };
            if let Some(value) = addr {
                // SAFETY: the list holds the heap or scratch chunk used above.
                unsafe { self.sent.set(list, compute, param, kind, value) };
            } else {
                static MISSING: std::sync::Once = std::sync::Once::new();
                MISSING.call_once(|| tracing::warn!("native encoder: missing view heap"));
            }
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn short_roots_match_general_encoding_after_changes_in_order_and_constants() {
        use crate::bind_plan::Op::*;
        let a=Table{dst:4,slot:0,hint:0};
        let b=Table{dst:5,slot:1,hint:1};
        let mut state=Box::<State>::default();
        for compute in [true,false] {
            for bias in [12u64,98] {
                state.set_constants(compute,4,&[bias as u32,42],0);
                let tables=state.scratch.tables.get_or_insert_with(Default::default);
                tables.starts.clear();
                for slot in [1,0] {
                    tables.starts.push(Placed{slot,source:super::super::Source::Own(0),len:1,
                        chunk:0,offset:bias+u64::from(slot)});
                }
                for ops in [[a,b,Shifts{dst:7}],[a,b,Copy{dst:10,slot:4,first:0,count:2}]] {
                    let mut expected = [0;16];
                    assert!(state.planned_words(&ops,&mut expected,compute,true,456,None));
                    let layout=ShortRoots::decode(16,true,&ops).unwrap();
                    assert_eq!(&layout.words(&state,compute,456)[..16],&expected);
                }
            }
        }
        assert!(ShortRoots::decode(16,true,&[a,Bias{dst:9,slot:4}]).is_none());
        assert!(ShortRoots::decode(7,false,&[a,Shifts{dst:7}]).is_none());
    }
    #[test]
    fn native_mesh_compact_requires_exact_tables_and_bounded_constants() {
        use crate::bind_plan::Op::*;
        let ops = [
            Table { dst: 8, slot: 0, hint: 0 },
            Table { dst: 9, slot: 1, hint: 1 },
            Table { dst: 10, slot: 2, hint: 2 },
            Copy { dst: 14, slot: 4, first: 1, count: 1 },
        ];
        for n in [16,20] {
            for len in 2..=4 {
                assert!(Compact::decode(n, true, &ops[..len]).is_some());
            }
        }
        assert!(Compact::decode(16, false, &ops).is_none());
        for len in [0,8,12,17,21,64] { assert!(Compact::decode(len,true,&ops).is_none()); }
        for other in [
            Copy { dst: 16, slot: 4, first: 0, count: 1 },
            Copy { dst: 10, slot: 4, first: 0, count: 1 },
            Copy { dst: 14, slot: 4, first: 0, count: 2 },
            Copy { dst: 14, slot: 3, first: 0, count: 1 },
            Shifts { dst: 14 }, Bias { dst: 14, slot: 4 },
        ] {
            let mut changed = ops;
            changed[3] = other;
            assert!(Compact::decode(16,true,&changed).is_none());
        }
        let mut changed = ops;
        changed.swap(0,1);
        assert!(Compact::decode(20,true,&changed).is_none());
    }
    #[test]
    fn native_mesh_sampler_runs_preserve_interleaved_slots_and_empty_tables() {
        assert_eq!(
            &*runs([0, 0, 1, 1, 3, 0, 0, 2].into_iter()),
            &[(0, 2), (1, 4), (3, 5), (0, 7), (2, 8)]
        );
        assert!(runs(std::iter::empty()).is_empty());
    }
    #[test]
    fn native_mesh_slots_are_unique_ordered_and_bounded() {
        let plan = Slots::new([(2, 0), (2, 79), (0, 3), (3, 4), (0, 0), (7, 3), (7, 1)].into_iter()).unwrap();
        assert_eq!(plan.indices, [2, 0, 3, 7]);
        assert_eq!(plan.count, 4);
        assert!(Slots::new((0..5).map(|i| (i, 1))).is_none());
        let mut snaps = [PromotedTableSnapshot::default(); 4];
        snaps[1].table_addr = 0x1000;
        assert_eq!(plan.last_read(&snaps), 0x1000 + 80 * 32 - 1);
        assert_eq!(plan.last_read(&snaps[..3]), u64::MAX);
        snaps[2].table_addr = u64::MAX - 127;
        assert_eq!(plan.last_read(&snaps), u64::MAX);
        assert!(plan.snapshot(&[], &[]).is_none());
    }
    #[test]
    fn native_mesh_excludes_memory_and_structure_bindings() {
        assert_eq!(source(SLOT_MEMORY, false), None);
        assert_eq!(source(larp_shader::emit::sites::SLOT_RTAS, false), None);
        assert_eq!(source(SLOT_TABLES, true), Some(Source::List));
        assert_eq!(source(SLOT_SHIFTS, false), Some(Source::Shifts));
        assert_eq!(source(SLOT_STRIDES, false), Some(Source::Strides));
        assert_eq!(
            source(3, true),
            Some(Source::Buffer {
                slot: 3,
                biased: true
            })
        );
    }
}

#[cfg(test)]
pub(crate) fn check_materials(stages: &[Stage], materials: &[Material]) {
    assert_eq!(stages.len(), materials.len());
    for (s, m) in stages.iter().zip(materials) {
        assert_eq!(s.translated().stores, m.writes);
        if std::env::var_os("TEA_BENCH_VIEW_ROOTS").is_some() {
            bench_layout(s, m);
        }
        if !s.plan.lists {
            let mut start = 0;
            for &(slot, end) in &m.sampler_runs {
                assert!(s.plan.table_used[start..end].iter().all(|u| u.slot == slot));
                start = end;
            }
            assert_eq!(start, s.plan.table_used.len());
            println!(
                "sampler owner lookups {} -> {}",
                start,
                m.sampler_runs.len()
            );
        }
        assert_eq!(s.user_data, m.data.map(|(p, n)| (p, n as u32)));
        assert_eq!(s.root_cbvs.len() + s.root_srvs.len(), m.views.len());
        let mut original = s
            .root_cbvs
            .iter()
            .map(|&(slot, p)| (Source::Constant(slot), p))
            .chain(
                s.root_srvs
                    .iter()
                    .map(|&(slot, p)| (source(slot, s.plan.biased(slot)).unwrap(), p)),
            );
        assert!(original.by_ref().eq(m.views.iter().copied()));
        let Some(slots) = m.promoted_slots.as_ref() else {
            continue;
        };
        assert!(s.promoted_table_uavs.is_empty() && s.promoted_uav_bundle.is_none());
        let mut roots = vec![Root::None; 256];
        let mut tables: Vec<SlotTable> = (0..256).map(|_| SlotTable::default()).collect();
        for version in 1..=16u64 {
            for i in 0..256 {
                let handle = 8192 * version + i as u64 * 32;
                roots[i] = Root::Table(handle);
                tables[i].table = handle;
                tables[i].described = Described::Transient(0);
            }
            let (old, n) = collect_promoted_table_slots(s, &roots, &tables).unwrap();
            let (new, k) = slots.snapshot(&roots, &tables).unwrap();
            assert_eq!(n, k);
            for (a, b) in old.iter().zip(new.iter()).take(n as usize) {
                assert_eq!((a.slot, a.table_addr), (b.slot, b.table_addr));
            }
            roots[slots.indices[0] as usize] = Root::None;
            assert!(slots.snapshot(&roots, &tables).is_none());
        }
    }
}

// Opt-in CPU timing for the captured layout test. Model view roots, with no
// sampler uploads. Measure the cold dependency walk and owner check only.
#[cfg(test)]
fn bench_layout(s: &Stage, m: &Material) {
    use std::hint::black_box;
    use std::time::Instant;

    let views = !s.plan.lists && !m.sampler_runs.is_empty();
    if !views && m.promoted_slots.is_none() {
        return;
    }
    let list = crate::host::host().unwrap().new_list().unwrap();
    let heap = crate::descriptor::test_view_heap();
    let mut state = Box::<State>::default();
    state.set_heaps(&[std::ptr::from_ref(heap.as_ref()).cast()]);
    let mut tables: Vec<SlotTable> = (0..256).map(|_| SlotTable::default()).collect();
    for (i, t) in tables.iter_mut().enumerate() {
        t.table = (i as u64 % 7 + 1) * 32;
        state.set_table(false, i as u32, t.table);
        t.described = Described::Transient(0);
        assert!(state.heap_of(t.table).is_some());
    }
    if let Some(slots) = m.promoted_slots.as_ref() {
        let roots = state.roots_ref(false);
        assert!(collect_promoted_table_slots(s, roots, &tables).is_some());
        assert!(slots.snapshot(roots, &tables).is_some());
    }
    const N: usize = 8192;
    let mut times = [Vec::new(), Vec::new()];
    for group in 0..7 {
        let a = group % 2;
        for side in [a, a ^ 1, a ^ 1, a] {
            let start = Instant::now();
            if side == 0 {
                for _ in 0..N {
                    let st = black_box(&*state);
                    let stage = black_box(s);
                    if views {
                        st.sampler_tables(&list, &stage.plan.table_used, false);
                    }
                    if m.promoted_slots.is_some() {
                        let _ = black_box(collect_promoted_table_slots(stage, st.roots_ref(false), &tables));
                    }
                }
            } else {
                for _ in 0..N {
                    let st = black_box(&*state);
                    let stage = black_box(s);
                    if views {
                        st.native_samplers(m, &stage.plan.table_used, false);
                    }
                    if let Some(slots) = m.promoted_slots.as_ref() {
                        let _ = black_box(slots.snapshot(st.roots_ref(false), &tables));
                    }
                }
            }
            let elapsed = start.elapsed().as_nanos();
            if group > 0 {
                times[side].push(elapsed);
            }
        }
    }
    let [old, new] = times.map(|mut v| {
        v.sort_unstable();
        (v[5] + v[6]) as f64 / (N * 2) as f64
    });
    println!("view fixture {} {:.3} {:.3} ns", s.shader.hash, old, new);
    list.close();
    list.release();
}
