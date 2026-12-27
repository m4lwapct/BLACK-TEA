//! Immutable binding instructions built alongside a translated pipeline.
//! Only the layout is cached. Addresses, descriptor offsets and root constants
//! always come from the current draw, including after a root signature change.
use larp_shader::RootType;
use larp_shader::emit::{
    USER_GROUP_BASE, USER_PROMOTED_SRV_SHIFTS, USER_VIEW_BIAS, USER_ZERO, UserData, sites,
};

#[derive(Debug, Copy, Clone, PartialEq, Eq)]
pub(crate) enum Op {
    Copy {
        dst: u8,
        slot: u8,
        first: u32,
        count: u8,
    },
    Table {
        dst: u8,
        slot: u8,
        hint: u8,
    },
    Shifts {
        dst: u8,
    },
    Bias {
        dst: u8,
        slot: u8,
    },
    Host {
        dst: u8,
        slot: u8,
        kind: u32,
        dword: u32,
    },
}

pub(crate) fn build(data: &[UserData], slots: &[u8]) -> Option<Box<[Op]>> {
    static ENABLED: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
    if data.is_empty()
        || !*ENABLED.get_or_init(|| std::env::var("BLACK_TEA_BIND_PLAN").as_deref() == Ok("1"))
    {
        return None;
    }
    compile(data, slots)
}

fn compile(data: &[UserData], slots: &[u8]) -> Option<Box<[Op]>> {
    let mut ops = Vec::with_capacity(data.len());
    let mut written = 0u64;
    for &UserData {
        index,
        slot,
        root,
        dword,
    } in data
    {
        // Unusual or overlapping layouts retain the scalar interpreter.
        let mask = 1u64.checked_shl(index)?;
        if written & mask != 0 {
            return None;
        }
        written |= mask;
        let dst = index as u8;
        let op = match root {
            RootType::Constants => {
                if let Some(Op::Copy {
                    dst: base,
                    slot: prev,
                    first,
                    count,
                }) = ops.last_mut()
                {
                    if *prev == slot
                        && *base + *count == dst
                        && first.checked_add(u32::from(*count)) == Some(dword)
                    {
                        *count += 1;
                        continue;
                    }
                }
                Op::Copy {
                    dst,
                    slot,
                    first: dword,
                    count: 1,
                }
            }
            RootType::Table => Op::Table {
                dst,
                slot,
                hint: slots.binary_search(&slot).ok()? as u8,
            },
            RootType::Other(USER_PROMOTED_SRV_SHIFTS) => Op::Shifts { dst },
            RootType::Other(USER_VIEW_BIAS) => Op::Bias { dst, slot },
            // The destination is zeroed for every stage, including dispatch bases.
            RootType::Other(USER_ZERO | USER_GROUP_BASE) => continue,
            RootType::Other(k)
                if k.wrapping_sub(sites::USER_RTAS) < u32::from(sites::RTAS_VIEWS) =>
            {
                continue;
            }
            RootType::Other(kind) => Op::Host {
                dst,
                slot,
                kind,
                dword,
            },
            _ => return None,
        };
        ops.push(op);
    }
    Some(ops.into_boxed_slice())
}

#[inline]
pub(crate) fn copy_words(dst: &mut [u32], src: &[u32], first: u32) {
    if dst.len() == 1 {
        dst[0] = src.get(first as usize).copied().unwrap_or_default();
    } else if let Some(tail) = src.get(first as usize..) {
        let n = tail.len().min(dst.len());
        dst[..n].copy_from_slice(&tail[..n]);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn word(index: u32, root: RootType, slot: u8, dword: u32) -> UserData {
        UserData {
            index,
            root,
            slot,
            dword,
        }
    }
    #[test]
    fn short_and_rebound_constants_match_scalar() {
        let data = (0..64)
            .map(|i| word(i, RootType::Constants, (i / 8) as u8, i % 8 + 1))
            .collect::<Vec<_>>();
        let ops = compile(&data, &[]).unwrap();
        assert_eq!(ops.len(), 8);
        for size in 0..=12 {
            let sources: Vec<Vec<_>> = (0..8)
                .map(|slot| (0..size).map(|x| slot * 100 + x + 1).collect())
                .collect();
            let mut out = [0; 64];
            for &op in &ops {
                let Op::Copy {
                    dst,
                    slot,
                    first,
                    count,
                } = op
                else {
                    panic!()
                };
                copy_words(
                    &mut out[dst as usize..][..count as usize],
                    &sources[slot as usize],
                    first,
                );
            }
            for w in &data {
                assert_eq!(
                    out[w.index as usize],
                    sources[w.slot as usize]
                        .get(w.dword as usize)
                        .copied()
                        .unwrap_or(0)
                );
            }
        }
    }
    #[test]
    fn unsupported_duplicate_and_unlisted_fall_back() {
        let x = word(0, RootType::Constants, 0, 0);
        assert!(compile(&[x, x], &[]).is_none());
        assert!(compile(&[word(64, RootType::Constants, 1, 0)], &[]).is_none());
        assert!(compile(&[word(1, RootType::Descriptor, 1, 0)], &[]).is_none());
        assert!(compile(&[word(1, RootType::Table, 3, 0)], &[4]).is_none());
    }
    #[test]
    fn zeroes_and_dynamic_values_are_distinct() {
        let data = [
            word(0, RootType::Other(USER_GROUP_BASE), 0, 0),
            word(1, RootType::Other(USER_ZERO), 0, 0),
            word(2, RootType::Other(USER_PROMOTED_SRV_SHIFTS), 0, 0),
            word(3, RootType::Other(USER_VIEW_BIAS), 9, 0),
            word(4, RootType::Table, 7, 0),
            word(5, RootType::Other(sites::USER_RTAS), 0, 0),
            word(
                6,
                RootType::Other(larp_shader::emit::USER_MEMORY_BASE),
                2,
                8,
            ),
        ];
        assert_eq!(
            &*compile(&data, &[4, 7]).unwrap(),
            &[
                Op::Shifts { dst: 2 },
                Op::Bias { dst: 3, slot: 9 },
                Op::Table {
                    dst: 4,
                    slot: 7,
                    hint: 1
                },
                Op::Host {
                    dst: 6,
                    slot: 2,
                    kind: larp_shader::emit::USER_MEMORY_BASE,
                    dword: 8
                },
            ]
        );
    }
}
