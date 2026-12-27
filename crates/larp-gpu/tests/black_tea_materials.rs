//! Optional local regression test. Reads the user's existing cache, never
//! publishes translations or includes any game-derived fixtures.
use larp_shader::emit;
use std::collections::{HashMap, HashSet};
use std::path::PathBuf;

fn records(bytes: &[u8], magic: &[u8; 8], mut accept: impl FnMut(&[u8])) {
    let mut input = bytes.strip_prefix(magic).expect("unsupported cache format");
    while !input.is_empty() {
        let (size, rest) = input.split_at(4);
        let (record, rest) = rest.split_at(u32::from_le_bytes(size.try_into().unwrap()) as usize);
        input = rest;
        if !record.is_empty() {
            accept(record);
        }
    }
}

#[test]
#[ignore = "set BLACK_TEA_TEST_PIPELINES to a closed installation's cache/pipelines directory"]
fn translate_material_pipeline_stages() {
    let root = PathBuf::from(std::env::var_os("BLACK_TEA_TEST_PIPELINES").unwrap());
    let allow: HashSet<_> = include_str!("../src/pipeline/nvidia_materials.txt")
        .lines()
        .filter(|s| !s.starts_with('#'))
        .flat_map(str::split_ascii_whitespace)
        .collect();
    // Process-local translation policy only. No device or driver is emulated.
    let profile = std::env::var("BLACK_TEA_TEST_DEVICE").unwrap_or_else(|_| "nvidia".into());
    let amd = match profile.as_str() {
        "nvidia" => false,
        "rdna2" | "rdna3" | "rdna4" => true,
        other => panic!("unknown device profile {other}"),
    };
    emit::set_host_amd(amd);
    emit::set_host_nvidia(!amd);
    emit::set_host_max_wave(if amd { 64 } else { 32 });
    emit::set_host_rdna2(profile == "rdna2");
    emit::set_host_rx_9000(0x1002, if profile == "rdna4" { 0x7550 } else { 0 });
    println!("Offline material translation for {profile}");
    let mut targets = HashSet::new();
    let mut count = 0;
    let mut matches = 0;
    records(
        &std::fs::read(root.join("created-pipelines.bin")).unwrap(),
        b"VICPSOS1",
        |body| {
            let hashes: Vec<_> = body[1..1 + usize::from(body[0]) * 9]
                .chunks_exact(9)
                .filter(|s| s[0] != 5)
                .map(|s| format!("{:016x}", u64::from_le_bytes(s[1..].try_into().unwrap())))
                .collect();
            if hashes.is_empty() {
                return;
            }
            count += 1;
            if hashes.iter().any(|k| allow.contains(k.as_str())) {
                matches += 1;
                targets.extend(hashes);
            }
        },
    );
    let mut found = HashMap::new();
    records(
        &std::fs::read(root.join("created-shaders.bin")).unwrap(),
        b"VICPSHD1",
        |body| {
            let id = blake3::hash(body).to_hex()[..16].to_owned();
            if targets.contains(&id) {
                found.insert(id, body.to_vec());
            }
        },
    );
    let selected = targets
        .iter()
        .filter(|id| allow.contains(id.as_str()))
        .count();
    println!(
        "{matches} of {count} graphics records, {selected} selected IDs, {} of {} stages available",
        found.len(),
        targets.len()
    );
    assert!(!found.is_empty());
    let programs: Vec<_> = found.into_iter().collect();
    let valid = std::thread::scope(|scope| {
        let jobs: Vec<_> = programs
            .chunks(programs.len().div_ceil(4))
            .map(|chunk| {
                std::thread::Builder::new()
                    .stack_size(16 << 20)
                    .spawn_scoped(scope, move || {
                        let mut ok = 0;
                        for (id, program) in chunk {
                            match emit::with_promote_cbvs_disabled(|| emit::translate(program)) {
                                Ok(s) if s.dxil.starts_with(b"DXBC") && !s.has_promotions() => {
                                    ok += 1
                                }
                                Ok(_) => eprintln!("{id} unexpected layout"),
                                Err(e) => eprintln!("{id} {e}"),
                            }
                        }
                        ok
                    })
                    .unwrap()
            })
            .collect();
        jobs.into_iter().map(|j| j.join().unwrap()).sum::<usize>()
    });
    println!("Translated {valid}/{} unpromoted stages", programs.len());
    assert_eq!(valid, programs.len());
}
