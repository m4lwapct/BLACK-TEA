//! Bounded per-thread lookup adapted from Bud-Open (LarpCity #1279,
//! 1b3a83d589b9) via ka1qux/clancy-larp 072268e50d1a. Opt in with
//! `LARP_TEXTURE_AT_CACHE=1`.
//!
//! Only [`super::PLACED_TEXTURES`] qualifies. Its first reference stays in
//! the append-only table for the run. We borrow that same identity, without
//! keeping a host texture, a view, an alias decision or a new reference.
//! If the table ever evicts entries this cache must be invalidated too.

use std::cell::RefCell;
use std::sync::OnceLock;

use super::This;
use crate::host::FastMap;

fn requested(raw: Option<&str>) -> bool {
    raw.is_some_and(|raw| {
        let s = raw.trim();
        s == "1" || s.eq_ignore_ascii_case("on") || s.eq_ignore_ascii_case("true")
    })
}

pub(super) fn enabled() -> bool {
    static ON: OnceLock<bool> = OnceLock::new();
    *ON.get_or_init(|| requested(std::env::var("LARP_TEXTURE_AT_CACHE").ok().as_deref()))
}

// KeyHasher::write mixes one byte at a time for slices. Mix the descriptor
// in seven pairs instead. Equality still compares all canonical words.
#[derive(Clone, Copy, PartialEq, Eq)]
struct TextureKey(u64, [u32; 14]);

impl std::hash::Hash for TextureKey {
    #[inline]
    fn hash<H: std::hash::Hasher>(&self, state: &mut H) {
        state.write_u64(self.0);
        for pair in self.1.chunks_exact(2) {
            state.write_u64(u64::from(pair[0]) | (u64::from(pair[1]) << 32));
        }
    }
}

type Entries = FastMap<TextureKey, This>;
const LIMIT: usize = 16_384;

// Keep collisions local. Previously inserting one cold texture could flush
// all 16K entries and send a whole scene back through the shared table.
const SHARDS: usize = 64;
const PER_SHARD: usize = LIMIT / SHARDS;
#[derive(Clone, Copy)]
struct Front {
    address: u64,
    desc: [u32; 14],
    identity: This,
}
struct Local {
    recent: [Front; SHARDS],
    shards: [Entries; SHARDS],
    sequence: u32,
}

#[inline]
fn shard(address: u64) -> usize {
    // Fold aligned addresses before taking the high bits.
    ((address ^ (address >> 29)).wrapping_mul(0x9e3779b97f4a7c15) >> 58) as usize
}

thread_local! {
    static LOCAL: RefCell<Local> = RefCell::new(Local {
        recent: [Front { address: 0, desc: [0; 14], identity: std::ptr::null() }; SHARDS],
        sequence: 0x7bda91e1, shards: std::array::from_fn(|_| Entries::default()),
    });
}

#[inline]
pub(super) fn lookup(
    address: u64,
    key: &[u32; 14],
    table: impl FnOnce(u64, &[u32; 14]) -> Option<This>,
) -> Option<This> {
    // Colliding addresses fall through to the shard. Only exact hits qualify.
    let index = shard(address);
    let hit = LOCAL.try_with(|local| {
        let mut local = local.borrow_mut();
        let last = &local.recent[index];
        if last.address == address && last.desc == *key && !last.identity.is_null() {
            return Some(last.identity);
        }
        let identity = *local.shards[index].get(&TextureKey(address, *key))?;
        local.recent[index] = Front { address, desc: *key, identity };
        Some(identity)
    });
    if let Ok(Some(found)) = hit {
        return Some(found);
    }
    // Never call a creation callback while borrowing TLS. Don't cache failures.
    let found = table(address, key)?;
    if !found.is_null() {
        let _ = LOCAL.try_with(|local| {
            let mut local = local.borrow_mut();
            let Local { shards, sequence, .. } = &mut *local;
            let map = &mut shards[index];
            if map.len() >= PER_SHARD {
                // A sequential scene slightly larger than the cache can evict
                // itself every pass. Retain seven eighths of this shard, with
                // a rotating sample independent of the address alignment.
                let mut left = PER_SHARD / 8;
                let mut total = PER_SHARD;
                map.retain(|_, _| {
                    *sequence ^= *sequence << 13;
                    *sequence ^= *sequence >> 17;
                    *sequence ^= *sequence << 5;
                    let discard = (u64::from(*sequence) * total as u64 >> 32) < left as u64;
                    total -= 1;
                    left -= usize::from(discard);
                    !discard
                });
            }
            map.insert(TextureKey(address, *key), found);
            local.recent[index] = Front { address, desc: *key, identity: found };
        });
    }
    Some(found)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resource::placed_desc_key;

    #[test]
    fn explicit_opt_in_only() {
        for off in [
            None,
            Some(""),
            Some("off"),
            Some("0"),
            Some("false"),
            Some("typo"),
        ] {
            assert!(!requested(off));
        }
        for on in [" 1 ", "ON", "True"] {
            assert!(requested(Some(on)));
        }
    }

    #[test]
    fn canonical_hits_retry_failures_and_distinguish_address_and_description() {
        // Use a fresh TLS lifetime for synthetic identities that must never
        // escape into another test. No pointer in these tests is dereferenced.
        std::thread::spawn(|| {
            let first: This = std::ptr::without_provenance(0x1000);
            let other: This = std::ptr::without_provenance(0x2000);
            let mut desc = [3; 14];
            let key = placed_desc_key(&desc);
            assert_eq!(lookup(7, &key, |_, _| None), None);
            assert_eq!(
                lookup(7, &key, |_, _| Some(std::ptr::null())),
                Some(std::ptr::null())
            );
            assert_eq!(lookup(7, &key, |_, _| Some(first)), Some(first));
            desc[1] = 8;
            desc[13] = 9;
            assert_eq!(
                lookup(7, &placed_desc_key(&desc), |_, _| unreachable!()),
                Some(first)
            );
            assert_eq!(lookup(8, &key, |_, _| Some(other)), Some(other));
            desc[2] += 1;
            assert_eq!(
                lookup(7, &placed_desc_key(&desc), |_, _| Some(other)),
                Some(other)
            );
        })
        .join()
        .unwrap();
    }

    #[test]
    fn misses_allow_nested_lookup_and_remain_bounded() {
        std::thread::spawn(|| {
            let key = [0; 14];
            let id: This = std::ptr::without_provenance(0x1000);
            let nested = lookup(1, &key, |_, _| lookup(2, &key, |_, _| Some(id)));
            assert_eq!(nested, Some(id));
            // Saturate one shard while keeping a neighbouring entry hot.
            assert_ne!(shard(1), shard(2));
            for addr in (3u64..).filter(|v| shard(*v) == shard(1)).take(PER_SHARD) {
                assert_eq!(lookup(addr, &key, |_, _| Some(id)), Some(id));
            }
            LOCAL.with(|local| {
                let local = local.borrow();
                assert_eq!(local.shards[shard(1)].len(), PER_SHARD - PER_SHARD / 8 + 1);
                assert!(local.shards.iter().all(|m| m.len() <= PER_SHARD));
            });
            assert_eq!(lookup(2, &key, |_, _| unreachable!()), Some(id));
        })
        .join()
        .unwrap();
    }

    #[test]
    fn alternating_hits_and_collisions_preserve_the_full_key() {
        std::thread::spawn(|| {
            assert_eq!(lookup(0, &[0; 14], |_, _| None), None);
            let a = 1u64 << 16;
            let b = (2u64..).map(|v| v << 16).find(|v| shard(*v) == shard(a)).unwrap();
            let id: This = std::ptr::without_provenance(1);
            let other: This = std::ptr::without_provenance(2);
            let key = [0; 14];
            assert_eq!(lookup(a, &key, |_, _| Some(id)), Some(id));
            for i in 0..14 {
                let mut changed = key;
                changed[i] = 1;
                assert_eq!(lookup(a, &changed, |_, _| Some(other)), Some(other));
                assert_eq!(lookup(a, &key, |_, _| unreachable!()), Some(id));
            }
            assert_eq!(lookup(b, &key, |_, _| Some(other)), Some(other));
            for _ in 0..10 {
                assert_eq!(lookup(a, &key, |_, _| unreachable!()), Some(id));
                assert_eq!(lookup(b, &key, |_, _| unreachable!()), Some(other));
            }
        }).join().unwrap();
    }

    #[test]
    fn large_streaming_loop_keeps_a_working_set() {
        std::thread::spawn(|| {
            let count = LIMIT + LIMIT / 8;
            let mut reads = 0;
            for _ in 0..5 {
                for n in 1..=count {
                    let id: This = std::ptr::without_provenance(n);
                    let mut key = [0; 14];
                    key[2] = n as u32;
                    let value = lookup((n as u64) << 16, &key, |_, _| { reads += 1; Some(id) });
                    assert_eq!(value, Some(id));
                }
            }
            eprintln!("{reads} shared table reads for {} lookups", count * 5);
            assert!(reads < count * 4);
        }).join().unwrap();
    }
}
