//! Validate an isolated import using the actual runtime's manifest reader.
#![allow(dead_code)]
#[path = "../crates/larp-hle/src/modules/xgamesave/layout.rs"]
mod layout;

fn main() {
    let path = std::env::args_os().nth(1).expect("path to the service directory");
    let mut verified = 0;
    for slot in std::fs::read_dir(path).unwrap() {
        for v in std::fs::read_dir(slot.unwrap().path()).unwrap() {
            let path = v.unwrap().path();
            assert!(layout::version_number(path.file_name().unwrap().to_str().unwrap()).is_some());
            let record = layout::complete_manifest(&path).unwrap().expect("incomplete version");
            assert!(record.blob_sizes.iter().all(|n| *n > 0));
            verified += 1;
        }
    }
    assert!(verified > 0);
    println!("Native VODKA save reader accepted {verified} versions");
}
