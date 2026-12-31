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

#[test]
#[ignore = "Needs the optional local capture and a hardware D3D12 adapter"]
fn traffic_capture_on_hardware() {
    let dir = std::path::PathBuf::from(std::env::var_os("TEA_CAPTURE").expect("TEA_CAPTURE"));
    let input = std::env::var("TEA_TRAFFIC_HASHES").expect("TEA_TRAFFIC_HASHES");
    let targets: HashSet<_> = input.split(',').collect();
    assert!(!targets.contains(""));
    let mut seen = HashSet::new();
    crate::shader_cache::prepare_host_for_cache().unwrap();
    assert!(larp_shader::emit::host_nvidia());
    assert_eq!(larp_shader::emit::host_max_wave(), 32);
    crate::shader_replace::open().unwrap();
    let (list, _) = parse(&std::fs::read(dir.join(FILE)).unwrap());
    let mut store = parse_shaders(BufReader::new(std::fs::File::open(dir.join(SHADERS_FILE)).unwrap()), None).unwrap().0;
    let mut ids = HashSet::new();
    let mut count = 0;
    for item in list {
        if !item.shaders.iter().any(|(_,h)| targets.contains(&h.as_str())) { continue; }
        if !seen.insert(item.shaders.clone()) { continue; }
        let shaders: Vec<_> = item.shaders.iter().map(|(stage,h)| store.get_mut(h).unwrap().resolve(stage)).collect();
        for shader in &shaders {
            if targets.contains(&shader.hash.as_str()) && ids.insert(shader.hash.clone()) {
                let t = shader.translated().expect("missing translation");
                println!("{} {} translated", shader.stage, shader.hash);
                let expected_replacement = matches!(shader.hash.as_str(),
                    "34fb51b8a0312e82" | "940c2635dc1312f4" | "2dc364df5d3278b8");
                assert_eq!(t.replaced, expected_replacement, "unexpected shader path for {}", shader.hash);
            }
        }
        let created = super::super::host::HostPipeline::new(&shaders, item.graphics().as_deref(), false);
        let native = created.as_ref().unwrap().materials.is_some();
        let pso = created.as_ref().unwrap();
        if pso.paired {
            println!("paired {}", pso.stages[1].shader.hash);
            assert!(pso.mesh && !pso.compute);
            assert_eq!(pso.ultra_material, pso.stages[1].shader.hash == "fb93cb23cbe58dc0");
            if pso.ultra_material { println!("eligible under stable SR {}", pso.stages[1].shader.hash); }
            assert_ne!(std::env::var("BLACK_TEA_FULL_RATE").as_deref(), Ok("1"));
        }
        let kind = if pso.mesh { "mesh" } else if pso.compute { "compute" } else { "vertex" };
        println!("native {kind} encoder={native}");
        if let Some(materials) = pso.materials.as_deref() {
            crate::draw::material::check_materials(&pso.stages, materials);
        }
        if std::env::var("BLACK_TEA_NATIVE_MESH").is_err() { assert!(!native); }
        for stage in &created.as_ref().unwrap().stages {
            let count = stage.translated().host.user_data.len();
            if std::env::var_os("TEA_INSPECT_LAYOUT").is_some() {
                let s = stage;
                println!("T {} roots={:?}/{:?}/{} pro={}/{}/{}/{}/{}/{}+{} lists={} mem={} rt={} writes={} quad={} data={:?}",
                    s.shader.hash, s.root_cbvs, s.root_srvs, s.root_uavs.len(), s.promoted_cbvs.len(),
                    s.promoted_srvs.len(), s.promoted_table_srvs.len(), s.promoted_samplers.len(),
                    s.promoted_table_uavs.len(), s.promoted_bundle.is_some(), s.promoted_uav_bundle.is_some(),
                    s.plan.lists, s.plan.memory, s.plan.structures, s.translated().stores, s.quad, s.plan.program);
            }
            crate::draw::check_captured_bindings(stage);
            let planned = stage.plan.program.as_deref().map(|ops| ops.len());
            println!("layout {} data={} ops={:?}", stage.shader.hash, count, planned);
            if std::env::var("BLACK_TEA_BIND_PLAN").is_err() {
                assert!(planned.is_none());
            }
        }
        assert!(created.is_some(), "D3D12 rejected {:?}", item.shaders);
        count += 1;
    }
    println!("Built {count} captured D3D12 pipelines for {} target shaders",ids.len());
    assert_eq!(ids.len(), targets.len());
}

#[test]
#[ignore = "Needs the optional local capture, pipeline keys and a D3D12 adapter"]
fn replay_exact_pipeline_keys_on_hardware() {
    let dir = std::path::PathBuf::from(std::env::var_os("TEA_CAPTURE").expect("TEA_CAPTURE"));
    let input = std::env::var("TEA_TRAFFIC_KEYS").expect("TEA_TRAFFIC_KEYS");
    let mut keys: HashSet<_> = input.split(',').collect();
    assert!(!keys.contains(""));
    crate::shader_cache::prepare_host_for_cache().unwrap();
    crate::shader_replace::open().unwrap();
    let (list, _) = parse(&std::fs::read(dir.join(FILE)).unwrap());
    let mut store = parse_shaders(BufReader::new(std::fs::File::open(dir.join(SHADERS_FILE)).unwrap()), None).unwrap().0;
    for item in list {
        let graphics = item.graphics();
        let key = record_key(&item.shaders, graphics.as_deref());
        if !keys.remove(key.as_str()) { continue; }
        println!("Captured {key} {:?}", item.shaders);
        let shaders: Vec<_> = item.shaders.iter().map(|(stage,h)| store.get_mut(h).unwrap().resolve(stage)).collect();
        let pso = super::super::host::HostPipeline::new(&shaders, graphics.as_deref(), false)
            .expect("captured PSO creation");
        println!("D3D12 accepted {key} paired={} native={}", pso.paired, pso.materials.is_some());
        if std::env::var_os("TEA_CHECK_BIND_AHEAD").is_some() {
            super::super::make::check_bind_ahead(super::super::make::Pending::new(shaders,graphics));
        }
        if keys.is_empty() { break; }
    }
    assert!(keys.is_empty(), "pipeline keys missing {keys:?}");
}

// Run each family in its own test process. Exercise translation only, without
// creating adapter-specific PSOs or saving results to the user's cache.
#[test]
#[ignore = "Needs a local pipeline capture and a dedicated translator process"]
fn radeon_capture_translation() {
    use larp_shader::emit;
    let dir = std::path::PathBuf::from(std::env::var_os("TEA_CAPTURE").expect("TEA_CAPTURE"));
    let input = std::env::var("TEA_TRAFFIC_HASHES").expect("TEA_TRAFFIC_HASHES");
    let family = std::env::var("TEA_RDNA").expect("TEA_RDNA");
    assert!(matches!(family.as_str(), "2" | "3"));
    let targets: HashSet<_> = input.split(',').collect();
    emit::set_host_nvidia(false);
    emit::set_host_amd(true);
    emit::set_host_rdna2(family == "2");
    emit::set_host_max_wave(64);
    crate::shader_replace::open().unwrap();
    let (list, _) = parse(&std::fs::read(dir.join(FILE)).unwrap());
    let mut store = parse_shaders(BufReader::new(std::fs::File::open(dir.join(SHADERS_FILE)).unwrap()), None).unwrap().0;
    let mut seen = HashSet::new();
    let mut replaced = 0;
    for item in list {
        for (stage, hash) in &item.shaders {
            if !targets.contains(hash.as_str()) || !seen.insert(hash.clone()) { continue; }
            let shader = store.get_mut(hash).unwrap().resolve(stage);
            let translated = shader.translated().unwrap_or_else(|| panic!("translation failed: {hash}"));
            replaced += usize::from(translated.replaced);
        }
    }
    assert_eq!(seen.len(), targets.len());
    println!("RDNA{family} translator checked {} shaders including {replaced} replacements", seen.len());
}
