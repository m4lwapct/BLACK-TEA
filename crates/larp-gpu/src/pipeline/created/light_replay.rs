//! Offline reproduction of the lighting PSOs in the local pipeline capture.
//! Read only the recorded pipeline descriptors, never start the game.
use super::*;

#[test]
#[ignore = "Needs the optional local capture and a hardware D3D12 adapter"]
fn lighting_capture_on_hardware() {
    let dir = std::path::PathBuf::from(std::env::var_os("TEA_CAPTURE").expect("TEA_CAPTURE"));
    const TARGETS: [&str; 15] = [
        "55e52a40b5d79b20",
        "a885ba5d98ce46bf",
        "5d4389902b7a1230",
        "84d690628d0f4d29",
        "3418d12baef02f3c",
        "9ef4880c6edb2123",
        "0a5ecfee6b79e13b",
        "bc76c37f9fa3672b",
        "12b0005a30bc18a9",
        "52a86f2c41d1882b",
        "2f03a2df10503cef",
        "9991e29feaa26e3e",
        "a53a7977fe762268",
        "6f225b641c5b0708",
        "be14e72d86362031",
    ];
    crate::shader_cache::prepare_host_for_cache().unwrap();
    assert!(larp_shader::emit::host_nvidia());
    assert_eq!(larp_shader::emit::host_max_wave(), 32);
    crate::shader_replace::open().unwrap();
    let (list, _) = parse(&std::fs::read(dir.join(FILE)).unwrap());
    let mut store = parse_shaders(BufReader::new(std::fs::File::open(dir.join(SHADERS_FILE)).unwrap()), None).unwrap().0;
    let mut ids = HashSet::new();
    let mut count = 0;
    for item in list {
        if !item.shaders.iter().any(|(_,h)| TARGETS.contains(&h.as_str())) { continue; }
        let shaders: Vec<_> = item.shaders.iter().map(|(stage,h)| store.get_mut(h).unwrap().resolve(stage)).collect();
        for shader in &shaders {
            if TARGETS.contains(&shader.hash.as_str()) && ids.insert(shader.hash.clone()) {
                let t = shader.translated().expect("missing translation");
                let cube_count = t.host.promoted_table_srvs.iter().filter(|v| v.3 & 0x7f == 9).count();
                if TARGETS[..6].contains(&shader.hash.as_str()) {
                    assert_eq!(cube_count, 1, "wrong cube descriptor count for {}", shader.hash);
                }
                println!("{} {} cube table slots = {cube_count}, replacement = {}",shader.stage,shader.hash,t.replaced);
                assert!(!t.replaced);
            }
        }
        let created = super::super::host::HostPipeline::new(&shaders, item.graphics().as_deref(), false);
        assert!(created.is_some(), "D3D12 rejected {:?}", item.shaders);
        count += 1;
    }
    println!("Built {count} captured D3D12 pipelines for {} target shaders",ids.len());
    assert_eq!(ids.len(), TARGETS.len());
}

/// Check that offline preparation and the actual pipeline use the same
/// executable, including the interface and the structure sidecars.
#[test]
#[ignore = "Needs the optional local capture, replacements and a DXR adapter"]
fn spectrum_compute_replay() {
    let dir = std::path::PathBuf::from(std::env::var_os("TEA_CAPTURE").expect("TEA_CAPTURE"));
    const TARGETS: [&str; 6] = [
        "96ccb14ef981fd85", "0e64f14fae060d04", "002e93a6cc2aa355",
        "07c93bfb77fecebb", "dbdbf36298727135", "e4a9f58e3acfcf7b",
    ];
    crate::shader_cache::prepare_host_for_cache().unwrap();
    crate::shader_replace::open().unwrap();
    let (list, _) = parse(&std::fs::read(dir.join(FILE)).unwrap());
    let needed = TARGETS.into_iter().collect();
    let mut store = parse_shaders(BufReader::new(std::fs::File::open(dir.join(SHADERS_FILE)).unwrap()), Some(&needed)).unwrap().0;
    for id in TARGETS {
        let item = list.iter().find(|r| r.shaders.iter().any(|(s,h)| *s=="compute" && h==id)).unwrap();
        let entry = store.get_mut(id).unwrap();
        let StoredShader::Bytes(_, bytes) = entry else { panic!("duplicate") };
        let raw = crate::shader_cache::warm_container(bytes);
        let fallback = raw.is_err();
        let prepared = super::super::shader_for_preparation(bytes, id, raw).unwrap();
        assert_eq!(prepared.stage, larp_shader::HwStage::Cs);
        let live = entry.resolve("compute");
        let t = live.translated().expect("Missing live program");
        assert!(t.replaced);
        assert_eq!(prepared.dxil.as_slice(), &*live.dxil_bytes(false, false).unwrap());
        let created = super::super::host::HostPipeline::new(&[live], item.graphics().as_deref(), false);
        assert!(created.is_some(), "D3D12 rejected {id}");
        println!("D3D12 accepted {id}, translation fallback={fallback}");
    }
}

#[test]
#[ignore = "Needs local mesh pipeline history and hardware D3D12"]
fn focus_mesh_replay() {
    let dir = std::path::PathBuf::from(std::env::var_os("TEA_CAPTURE").expect("TEA_CAPTURE"));
    crate::shader_cache::prepare_host_for_cache().unwrap();
    crate::shader_replace::open().unwrap();
    let (list, _) = parse(&std::fs::read(dir.join(FILE)).unwrap());
    let old = std::path::PathBuf::from(std::env::var_os("TEA_HISTORY").expect("TEA_HISTORY"));
    let drawn = read_keys(&old.join(DRAWN_FILE));
    let later = read_keys(&dir.join(DRAWN_FILE));
    let (prior, _) = parse(&std::fs::read(old.join(FILE)).unwrap());
    assert!(list.len() >= prior.len());
    let mut store = parse_shaders(BufReader::new(std::fs::File::open(old.join(SHADERS_FILE)).unwrap()), None).unwrap().0;
    let mut pending = Vec::new();
    for item in prior {
        if !item.shaders.iter().any(|(s,_)| *s=="mesh") { continue; }
        let Some(g) = item.graphics().filter(|g| g.is_depth_tested_geometry()) else { continue };
        let shaders: Vec<_> = item.shaders.iter().map(|(stage,h)| store.get_mut(h).unwrap().resolve(stage)).collect();
        pending.push(Arc::new(super::super::make::Pending::new(shaders, Some(g))));
    }
    super::super::make::focus_replay(&pending, &drawn, &later);
    assert!(crate::draw::host_signature_cloned(10,12).is_some());
}
