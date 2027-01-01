//! Compiles D3D12 Memory Allocator and the layer's two C functions over it (`d3d12ma/`), for
//! `src/texheap.rs`. Only a Windows target has D3D12.

fn main() {
    println!("cargo:rerun-if-changed=d3d12ma");
    if std::env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows") {
        return;
    }
    compile_native_hdr();
    compile_reflections();
    let mut build = cc::Build::new();
    build
        .cpp(true)
        .std("c++17")
        // Avoid MSVC 17.10+ constexpr std::mutex ABI break (0xc0000005 in MSVCP140.dll!_Mtx_lock
        // on machines with Visual C++ Redistributable < 14.40).
        .define("_DISABLE_CONSTEXPR_MUTEX_CONSTRUCTOR", None)
        .include("d3d12ma")
        .file("d3d12ma/D3D12MemAlloc.cpp")
        .file("d3d12ma/shim.cpp")
        .warnings(false);
    // The shim catches what its counts throw (`d3d12ma/shim.cpp`); without
    // `/EHsc` MSVC catches it but runs no destructor on the way, so a lock
    // taken by a guard stays taken. GCC and Clang unwind by default.
    // (LarpCity PR #5691.)
    if build.get_compiler().is_like_msvc() {
        build.flag("/EHsc");
    }
    build.compile("larp_d3d12ma");
    // Keep MSVC's SEH in plain C, separate from the C++ shim's /EHsc.
    if std::env::var("CARGO_CFG_TARGET_ENV").as_deref() == Ok("msvc")
        && std::env::var("CARGO_CFG_TARGET_ARCH").as_deref() == Ok("x86_64")
    {
        cc::Build::new().file("d3d12ma/seh_guard.c").compile("larp_seh_guard");
    }
    // MinGW needs libuuid.a for D3D12MA's IID_IUnknown (PR #356).
    if std::env::var("CARGO_CFG_TARGET_ENV").as_deref() == Ok("gnu") {
        println!("cargo:rustc-link-lib=uuid");
    }
}

/// Ship the native HDR kernel with the binary. Never require DXC at game
/// startup or load loose bytecode from a user's game directory.
fn compile_native_hdr() {
    use std::{env, path::PathBuf, process::Command};
    const SOURCE: &str = "src/sharpen/native.hlsl";
    println!("cargo:rerun-if-changed={SOURCE}");
    println!("cargo:rerun-if-env-changed=DXC");
    for (name, define, original) in [
        ("native-hdr.dxil", "-DSCALED_SR=0", "-DORIGINAL_RC4=0"),
        ("scaled-hdr.dxil", "-DSCALED_SR=1", "-DORIGINAL_RC4=0"),
        ("original-native.dxil", "-DSCALED_SR=0", "-DORIGINAL_RC4=1"),
        ("original-scaled.dxil", "-DSCALED_SR=1", "-DORIGINAL_RC4=1"),
    ] {
        let file = PathBuf::from(env::var_os("OUT_DIR").unwrap()).join(name);
        let compiler = env::var_os("DXC").unwrap_or_else(|| "dxc.exe".into());
        let result = Command::new(compiler)
            .args(["-E", "main", "-T", "cs_6_0", "-O3", "-Qstrip_debug", "-Qstrip_reflect", "-Fo"])
            .arg(&file).arg(define).arg(original).arg(SOURCE).status();
        match result {
            Ok(status) => assert!(status.success(), "native HDR compilation failed"),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound && env::var_os("DXC").is_none() => {
                println!("cargo:warning=DXC missing, using the existing HDR shader");
                std::fs::write(&file, []).unwrap();
            }
            Err(e) => panic!("DXC could not start: {e}"),
        }
    }
}

/// Precompile both reflection profiles. No runtime DXC or extra render passes.
fn compile_reflections() {
    use std::{env, path::PathBuf, process::Command};
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let dxc = env::var_os("DXC").unwrap_or_else(|| "dxc.exe".into());
    for hash in ["2dc364df5d3278b8", "940c2635dc1312f4", "34fb51b8a0312e82", "f0c91b4d2578f5bf"] {
        let src = format!("../../shaders/replace/{hash}.compute.hlsl");
        println!("cargo:rerun-if-changed={src}");
        for mode in 0..=2 {
            let target = out.join(format!("{hash}-{mode}.dxil"));
            let result = Command::new(&dxc)
                .args(["-nologo", "-E", "main", "-T", "cs_6_6", "-HV", "2021", "-O3", "-Qstrip_reflect"])
                .arg(format!("-DBLACK_TEA_REFLECTIONS={mode}"))
                .arg(&src).arg("-Fo").arg(&target).status();
            match result {
                Ok(status) => assert!(status.success(), "reflection shader {hash}-{mode} failed"),
                Err(e) if e.kind() == std::io::ErrorKind::NotFound && env::var_os("DXC").is_none() => {
                    std::fs::write(&target, []).unwrap();
                }
                Err(e) => panic!("DXC could not start: {e}"),
            }
        }
    }
}
