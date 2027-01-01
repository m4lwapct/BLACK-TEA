//! Optional ANR Windows SDK 0.2.1. The launcher verifies the runtime and all
//! model packs before passing an absolute library path. No NGX ABI substitution.
use super::*;
use std::ffi::c_void;
use std::mem::{offset_of, size_of};
use std::sync::atomic::AtomicBool;
use windows_sys::Win32::System::LibraryLoader::{
    GetProcAddress, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR, LOAD_LIBRARY_SEARCH_SYSTEM32, LoadLibraryExW,
};

type Ptr = *mut c_void;
const ABI: u32 = 1 << 22;
const SR: u32 = 1;
const RR: u32 = 2;
type Mat = [[f32; 4]; 4];

// Exact C11 layout, including unused fields. All reserved members are zero.
#[repr(C)]
#[derive(Default)]
struct Init {
    size: u32,
    next: usize,
    version: u32,
    backend: u32,
    app_id: u64,
    name: usize,
    paths: [usize; 8],
    level: u32,
    log: usize,
    user: usize,
    device: usize,
    vk: [usize; 6],
    instance_count: u32,
    device_extensions: usize,
    device_count: u32,
    vk_flags: u32,
    flags: u32,
}
#[repr(C)]
struct Caps {
    size: u32,
    next: usize,
    feature: u32,
    supported: u32,
    rest: [u8; 544],
}
#[repr(C)]
#[derive(Default)]
struct Create {
    size: u32,
    next: usize,
    kind: u32,
    cmd: usize,
    render: [u32; 2],
    output: [u32; 2],
    mode: u32,
    flags: u32,
    paths: [usize; 3],
    near: f32,
    far: f32,
    fg: [u32; 8],
}
#[derive(Clone, Copy, Default)]
#[repr(C)]
struct Resource {
    kind: u32,
    format: u32,
    handle: usize,
    vk: [u64; 2],
    subresource: [u32; 4],
    state: u32,
    aspect: u32,
    bytes: u64,
}
fn tex(p: Ptr) -> Resource {
    if p.is_null() {
        return Resource::default();
    }
    Resource {
        kind: 1,
        handle: p as usize,
        state: u32::MAX,
        ..Default::default()
    }
}
#[derive(Default)]
#[repr(C)]
struct Sr {
    size: u32,
    next: usize,
    color: Resource,
    depth: Resource,
    motion: Resource,
    out: Resource,
    exposure: Resource,
    reactive: Resource,
    transparent: Resource,
    offsets: [u32; 8],
    render: [u32; 2],
    jitter: [f32; 2],
    scale: [f32; 2],
    pre_exposure: f32,
    exposure_scale: f32,
    near: f32,
    far: f32,
    has_clip: u32,
    clip: Mat,
    reset: u32,
    override_flags: u32,
    flags: u32,
}
#[derive(Default)]
#[repr(C)]
struct Rr {
    size: u32,
    next: usize,
    base: Sr,
    diffuse: Resource,
    specular: Resource,
    normals: Resource,
    roughness: Resource,
    hit: Resource,
    specular_mv: Resource,
    offsets: [u32; 10],
    packed: u32,
    has_view: u32,
    view: Mat,
    has_clip: u32,
    clip: Mat,
}
const _: () = {
    assert!(
        size_of::<Init>() == 216 && offset_of!(Init, device) == 128 && size_of::<Caps>() == 568
    );
    assert!(
        size_of::<Create>() == 120
            && offset_of!(Create, flags) == 52
            && size_of::<Resource>() == 64
    );
    assert!(
        size_of::<Sr>() == 616 && offset_of!(Sr, render) == 496 && offset_of!(Sr, reset) == 604
    );
    assert!(size_of::<Rr>() == 1200 && offset_of!(Rr, packed) == 1056);
};
type Version = unsafe extern "C" fn() -> u32;
type Start = unsafe extern "C" fn(&Init, &mut usize) -> i32;
type Query = unsafe extern "C" fn(usize, u32, &mut Caps) -> i32;
type Stop = unsafe extern "C" fn(usize) -> i32;
type Make = unsafe extern "C" fn(usize, &Create, &mut usize) -> i32;
type Destroy = unsafe extern "C" fn(usize, usize) -> i32;
type EvalSr = unsafe extern "C" fn(usize, usize, Ptr, &Sr) -> i32;
type EvalRr = unsafe extern "C" fn(usize, usize, Ptr, &Rr) -> i32;

struct Api {
    fg: bool,
    fg_eval: EvalFg,
    ctx: usize,
    rr: bool,
    make: Make,
    destroy: Destroy,
    sr: EvalSr,
    rr_eval: EvalRr,
    shutdown: Stop,
}
static API: OnceLock<Result<Api, String>> = OnceLock::new();
static SERIAL: Mutex<()> = Mutex::new(());
static RR_FAILED: AtomicBool = AtomicBool::new(false);
static FAILURES: AtomicU32 = AtomicU32::new(0);
static DISABLED: AtomicBool = AtomicBool::new(false);

fn load(path: &std::path::Path, device: Ptr, want_rr: bool) -> Result<Api, String> {
    use std::os::windows::ffi::OsStrExt;
    if !path.is_absolute() || path.file_name() != Some(std::ffi::OsStr::new("anr.dll")) {
        return Err("Expected full path to the ANR SDK anr.dll".into());
    }
    let wide: Vec<_> = path.as_os_str().encode_wide().chain([0]).collect();
    // SAFETY: absolute NUL-terminated path. SDK exports stay resident for the
    // lifetime of the D3D device and its outstanding command lists.
    let module = unsafe {
        LoadLibraryExW(
            wide.as_ptr(),
            std::ptr::null_mut(),
            LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32,
        )
    };
    if module.is_null() {
        return Err(format!(
            "ANR load failed: {}",
            std::io::Error::last_os_error()
        ));
    }
    macro_rules! symbol {
        ($name:literal,$ty:ty) => {{
            // SAFETY: names and function types from the versioned ANR C11 API.
            let address = unsafe { GetProcAddress(module, concat!($name, "\0").as_ptr()) }
                .ok_or(concat!("ANR export missing: ", $name))?;
            unsafe { std::mem::transmute::<unsafe extern "system" fn() -> isize, $ty>(address) }
        }};
    }
    let version = symbol!("anrGetApiVersion", Version);
    if unsafe { version() } != ABI {
        return Err("ANR API version mismatch".into());
    }
    let start = symbol!("anrInit", Start);
    let query = symbol!("anrQueryCapabilities", Query);
    let mut api = Api {
        fg: false,
        fg_eval: symbol!("anrEvaluateFg", EvalFg),
        ctx: 0,
        rr: false,
        make: symbol!("anrCreateFeature", Make),
        destroy: symbol!("anrDestroyFeature", Destroy),
        sr: symbol!("anrEvaluateSr", EvalSr),
        rr_eval: symbol!("anrEvaluateRr", EvalRr),
        shutdown: symbol!("anrShutdown", Stop),
    };
    let init = Init {
        size: size_of::<Init>() as u32,
        version: ABI,
        backend: 1,
        device: device as usize,
        name: c"BLACK-TEA".as_ptr() as usize,
        level: 2,
        ..Default::default()
    };
    // SAFETY: caller supplies a live D3D12 device, storage matches the SDK.
    let code = unsafe { start(&init, &mut api.ctx) };
    if code != 0 || api.ctx == 0 {
        api.ctx = 0;
        return Err(format!("ANR init failed ({code})"));
    }
    let supported = |kind| {
        let mut caps = Caps {
            size: size_of::<Caps>() as u32,
            next: 0,
            feature: kind,
            supported: 0,
            rest: [0; 544],
        };
        unsafe { query(api.ctx, kind, &mut caps) == 0 && caps.supported != 0 }
    };
    if !supported(SR) {
        return Err("No ANR SR model for this device".into());
    }
    api.rr = want_rr && supported(RR);
    api.fg = wants_fg() && supported(FG);
    Ok(api)
}
impl Drop for Api {
    fn drop(&mut self) {
        if self.ctx != 0 {
            unsafe {
                (self.shutdown)(self.ctx);
            }
        }
    }
}
// Registration makes a verified SDK selectable in F10. Keep the DLL unloaded
// until the first ANR selection, even when the launcher supplied its path.
static REGISTERED: AtomicBool = AtomicBool::new(false);

pub(super) fn register() -> Result<String, String> {
    if std::env::var_os("BLACK_TEA_ANR_DLL").is_none() {
        return Err("ANR SDK is not installed or Recovery is active".into());
    }
    REGISTERED.store(true, std::sync::atomic::Ordering::Release);
    if super::is_anr(super::ASKED_UPSCALER.load(Relaxed)) || wants_fg() {
        prepare()
    } else {
        Ok("available in F10 (Beta)".into())
    }
}

pub(super) fn registered() -> bool {
    REGISTERED.load(std::sync::atomic::Ordering::Acquire)
}

pub(super) fn prepare() -> Result<String, String> {
    let path = std::env::var_os("BLACK_TEA_ANR_DLL").ok_or("ANR SDK unavailable")?;
    let host = crate::host::host().ok_or("no D3D12 device")?;
    // Query both modes once, including when the initial request is SR.
    let api = API
        .get_or_init(|| load(std::path::Path::new(&path), host.device.as_raw(), true))
        .as_ref()
        .map_err(Clone::clone)?;
    Ok(if api.rr { "ANR 0.2.1 RR + SR" } else { "ANR 0.2.1 SR" }.into())
}

pub(super) fn available() -> bool {
    matches!(API.get(), Some(Ok(_))) && !DISABLED.load(Relaxed)
}

pub(super) fn active() -> bool {
    available() && super::is_anr(super::upscaler())
}

pub(super) fn rr_capable() -> bool {
    matches!(API.get(), Some(Ok(api)) if api.rr) && !RR_FAILED.load(Relaxed)
        && !reduced_rt()
}

fn reduced_rt() -> bool {
    static REDUCED: OnceLock<bool> = OnceLock::new();
    *REDUCED.get_or_init(|| std::env::var("BLACK_TEA_RT_DISTANT_LIGHTS").as_deref() == Ok("off"))
}

pub(super) fn rr() -> bool {
    available() && super::upscaler() == super::ANR_RR && rr_capable()
}

#[derive(Clone, Copy, PartialEq)]
struct Key {
    kind: u32,
    render: [u32; 2],
    output: [u32; 2],
    flags: u32,
}
struct Feature {
    key: Key,
    handle: usize,
    ctx: usize,
    destroy: Destroy,
}
impl Drop for Feature {
    fn drop(&mut self) {
        let _lock = SERIAL.lock().unwrap_or_else(|e| e.into_inner());
        // SAFETY: last GPU-list reference to this feature is gone.
        unsafe {
            (self.destroy)(self.ctx, self.handle);
        }
    }
}
#[derive(Default)]
pub(super) struct Slots {
    sr: Option<Arc<Feature>>,
    rr: Option<Arc<Feature>>,
    previous: Option<Key>,
    last: u64,
}
fn quality(render: u32, out: u32) -> u32 {
    match render.saturating_mul(100) / out.max(1) {
        0..=40 => 0,
        41..=54 => 1,
        55..=62 => 2,
        63..=71 => 3,
        72..=90 => 4,
        _ => 5,
    }
}
fn flags(ffx: u32, auto: bool) -> u32 {
    (ffx & (FFX_HDR | FFX_MV_JITTERED | FFX_DEPTH_INVERTED | 16))
        | (if ffx & FFX_DISPLAY_RESOLUTION_MV == 0 {
            2
        } else {
            0
        })
        | (if auto { 64 } else { 0 })
}
impl Slots {
    fn obtain(&mut self, api: &Api, key: Key, raw: Ptr) -> Result<Arc<Feature>, i32> {
        let slot = if key.kind == RR {
            &mut self.rr
        } else {
            &mut self.sr
        };
        if let Some(old) = slot.as_ref().filter(|f| f.key == key) {
            return Ok(old.clone());
        }
        let desc = Create {
            size: size_of::<Create>() as u32,
            kind: key.kind,
            cmd: raw as usize,
            render: key.render,
            output: key.output,
            mode: quality(key.render[0], key.output[0]),
            flags: key.flags,
            near: 0.1,
            far: 10000.,
            ..Default::default()
        };
        let mut handle = 0;
        let code = {
            let _lock = SERIAL.lock().unwrap_or_else(|e| e.into_inner());
            // SAFETY: list is open on the device used at initialization.
            unsafe { (api.make)(api.ctx, &desc, &mut handle) }
        };
        if code != 0 || handle == 0 {
            return Err(code);
        }
        let made = Arc::new(Feature {
            key,
            handle,
            ctx: api.ctx,
            destroy: api.destroy,
        });
        *slot = Some(made.clone());
        Ok(made)
    }
}
pub(super) struct Frame {
    pub color: Ptr,
    pub depth: Ptr,
    pub vectors: Ptr,
    pub out: Ptr,
    pub exposure: Option<Ptr>,
    pub reactive: Option<Ptr>,
    pub jitter: [f32; 2],
    pub scale: [f32; 2],
    pub render: [u32; 2],
    pub output: [u32; 2],
    pub pre_exposure: f32,
    pub planes: [f32; 2],
    pub clip: Option<Mat>,
    pub reset: bool,
    pub flags: u32,
    pub index: u64,
}
impl Frame {
    fn descriptor(&self, reset: bool) -> Sr {
        let [a, b] = self.planes;
        Sr {
            size: size_of::<Sr>() as u32,
            color: tex(self.color),
            depth: tex(self.depth),
            motion: tex(self.vectors),
            out: tex(self.out),
            exposure: self.exposure.map(tex).unwrap_or_default(),
            reactive: self.reactive.map(tex).unwrap_or_default(),
            render: self.render,
            jitter: self.jitter,
            scale: self
                .scale
                .map(|v| if v == 0. || !v.is_finite() { 1. } else { v }),
            pre_exposure: sanitize_pre_exposure(self.pre_exposure),
            exposure_scale: 1.,
            near: if a.min(b) > 0. { a.min(b) } else { 0. },
            far: if a.max(b).is_finite() { a.max(b) } else { 0. },
            has_clip: self.clip.is_some() as u32,
            clip: self.clip.unwrap_or_default(),
            reset: reset as u32,
            ..Default::default()
        }
    }
}

pub(super) fn record(
    slots: &Mutex<Slots>,
    list: &crate::host::HostList,
    f: &Frame,
    guides: Option<&crate::rr::Guides>,
) -> Option<(bool, bool)> {
    let api = API.get()?.as_ref().ok()?;
    let mut slots = slots.lock().unwrap_or_else(|e| e.into_inner());
    let raw = list.list.as_raw();
    let common = flags(
        f.flags,
        f.exposure.is_none() || f.flags & FFX_AUTO_EXPOSURE != 0,
    );
    let evaluate = |slots: &mut Slots, g: Option<&crate::rr::Guides>| -> Result<bool, i32> {
        let key = Key {
            kind: if g.is_some() { RR } else { SR },
            render: f.render,
            output: f.output,
            flags: common
                | if g.is_some_and(|g| g.converted) {
                    1 << 13
                } else {
                    0
                },
        };
        let reset = f.reset || slots.previous != Some(key) || slots.last.wrapping_add(1) != f.index;
        let feature = slots.obtain(api, key, raw)?;
        // Both initialization and evaluation can enqueue uploads. Retain on
        // failures too, and across output changes until the GPU retires this list.
        list.hold(Box::new(feature.clone()));
        let mut base = f.descriptor(reset);
        let code = {
            let _guard = SERIAL.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(g) = g {
                let resource = |o: &Option<ID3D12Resource>| {
                    o.as_ref().map(|r| tex(r.as_raw())).unwrap_or_default()
                };
                if let Some(mask) = &g.reactive {
                    base.reactive = tex(mask.as_raw());
                }
                let rr = Rr {
                    size: size_of::<Rr>() as u32,
                    has_clip: base.has_clip,
                    clip: base.clip,
                    base,
                    diffuse: tex(g.albedo.as_raw()),
                    specular: tex(g.specular.as_raw()),
                    normals: tex(g.normals.as_raw()),
                    roughness: resource(&g.roughness),
                    hit: resource(&g.hit),
                    specular_mv: resource(&g.specular_mv),
                    packed: g.packed as u32,
                    has_view: g.view.is_some() as u32,
                    view: g.view.map(|v| v.world_to_view).unwrap_or_default(),
                    ..Default::default()
                };
                // SAFETY: the live list holds every resource until completion.
                unsafe { (api.rr_eval)(api.ctx, feature.handle, raw, &rr) }
            } else {
                // SAFETY: same resource lifetime and command list contract.
                unsafe { (api.sr)(api.ctx, feature.handle, raw, &base) }
            }
        };
        if code != 0 {
            return Err(code);
        }
        if slots.previous != Some(key) {
            tracing::info!(feature=key.kind,render=?key.render,output=?key.output,"ANR: evaluated")
        }
        slots.previous = Some(key);
        slots.last = f.index;
        Ok(reset)
    };
    if let Some(g) = guides.filter(|_| rr()) {
        match evaluate(&mut slots, Some(g)) {
            Ok(reset) => {
                crate::rr::eval_succeeded();
                return Some((reset, true));
            }
            Err(code) => {
                RR_FAILED.store(true, Relaxed);
                slots.previous = None;
                slots.rr = None;
                tracing::warn!(code, "ANR RR unavailable, reverting to ANR SR");
            }
        }
    }
    match evaluate(&mut slots, None) {
        Ok(reset) => {
            FAILURES.store(0, Relaxed);
            Some((reset, false))
        }
        Err(code) => {
            slots.previous = None;
            if FAILURES.fetch_add(1, Relaxed) < 3 {
                tracing::warn!(code, "ANR SR failed")
            }
            if !DISABLED.swap(true, Relaxed) {
                transition::edit(true);
            }
            None
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn anr_flags_and_scale() {
        assert_eq!(
            flags(FFX_HDR | FFX_DEPTH_INVERTED | FFX_MV_JITTERED, true),
            79
        );
        assert_eq!(flags(FFX_DISPLAY_RESOLUTION_MV, false), 0);
        assert_eq!(
            [640, 960, 1129, 1280, 1477, 1920].map(|w| quality(w, 1920)),
            [0, 1, 2, 3, 4, 5]
        );
    }
    #[test]
    fn anr_resources_and_reset() {
        let f = Frame {
            color: 1usize as Ptr,
            depth: 2usize as Ptr,
            vectors: 3usize as Ptr,
            out: 4usize as Ptr,
            exposure: None,
            reactive: None,
            jitter: [0.25, -0.25],
            scale: [0., 0.],
            render: [1280, 720],
            output: [1920, 1080],
            pre_exposure: f32::NAN,
            planes: [2000.0, 0.05],
            clip: None,
            reset: false,
            flags: 0,
            index: 0,
        };
        let sr = f.descriptor(true);
        assert_eq!(sr.color.handle, 1);
        assert_eq!(sr.out.handle, 4);
        assert_eq!(sr.exposure.kind, 0);
        assert_eq!(sr.motion.state, u32::MAX);
        assert_eq!(sr.reset, 1);
        assert_eq!(sr.pre_exposure, 1.0);
        assert_eq!(sr.scale, [1.0; 2]);
        assert_eq!(sr.near, 0.05);
    }
}

const FG: u32 = 3;
type EvalFg = unsafe extern "C" fn(usize, usize, Ptr, &FgFrame) -> i32;
#[repr(C)]
#[derive(Default)]
struct FgFrame {
    size: u32,
    next: usize,
    picture: Resource,
    depth: Resource,
    vectors: Resource,
    output: Resource,
    optional: [Resource; 4],
    offsets: [u32; 4],
    depth_rect: [u32; 4],
    motion_rect: [u32; 4],
    count: u32,
    index: u32,
    t: f32,
    id: u64,
    scale: [f32; 2],
    jitter: [f32; 2],
    near: f32,
    far: f32,
    transfer: u32,
    hdr: u32,
    inverted: u32,
    infinite: u32,
    jittered: u32,
    invert_x: u32,
    invert_y: u32,
    reset: u32,
    hud: u32,
    has_clip: u32,
    clip_prev: Mat,
    prev_clip: Mat,
    has_basis: u32,
    right: [f32; 3],
    up: [f32; 3],
    forward: [f32; 3],
    disabled: usize,
}
const _: () = assert!(size_of::<FgFrame>() == 840);
pub(crate) fn wants_fg() -> bool {
    static WANT: OnceLock<bool> = OnceLock::new();
    *WANT.get_or_init(|| std::env::var("BLACK_TEA_ANR_FG").as_deref() == Ok("1"))
}
pub(crate) fn supports_fg() -> bool {
    matches!(API.get(),Some(Ok(api)) if api.fg)
}
pub(crate) struct Generator {
    feature: Feature,
    flags: u32,
}
impl Generator {
    pub(crate) fn make(
        output: [u32; 2],
        format: u32,
        render: [u32; 2],
        input: u32,
    ) -> Result<Self, String> {
        let api = API
            .get()
            .and_then(|r| r.as_ref().ok())
            .filter(|a| a.fg)
            .ok_or("ANR FG unavailable")?;
        // This slot uses BLACK-TEA's existing two-frame presenter. No SDK
        // swap chain replacement, second presentation thread or MFG.
        let hdr = input & 32 != 0;
        let bits = flags((input & 14) | (hdr as u32), false);
        let c = Create {
            size: size_of::<Create>() as u32,
            kind: FG,
            output,
            render,
            mode: quality(render[0], output[0]),
            flags: bits,
            fg: [
                format,
                if hdr { 3 } else { 1 },
                80f32.to_bits(),
                1,
                0,
                45f32.to_bits(),
                0,
                0,
            ],
            near: 0.1,
            far: 10000.,
            ..Default::default()
        };
        let mut handle = 0;
        let _lock = SERIAL.lock().unwrap_or_else(|e| e.into_inner());
        let code = unsafe { (api.make)(api.ctx, &c, &mut handle) };
        if code != 0 || handle == 0 {
            return Err(format!("ANR FG creation failed ({code})"));
        }
        Ok(Self {
            flags: input,
            feature: Feature {
                key: Key {
                    kind: FG,
                    output,
                    render,
                    flags: bits,
                },
                handle,
                ctx: api.ctx,
                destroy: api.destroy,
            },
        })
    }
    pub(crate) fn generate(
        &self,
        list: Ptr,
        f: &crate::fsrfg::Frame<'_>,
        id: u64,
    ) -> Result<bool, String> {
        let api = API
            .get()
            .and_then(|r| r.as_ref().ok())
            .ok_or("ANR FG unavailable")?;
        let mut disabled = 0u32;
        let [a, b] = f.planes;
        let mv = if self.flags & 2 != 0 {
            f.size
        } else {
            f.render
        };
        let desc = FgFrame {
            size: size_of::<FgFrame>() as u32,
            picture: tex(f.picture.as_raw()),
            depth: tex(f.depth.as_raw()),
            vectors: tex(f.vectors.as_raw()),
            output: tex(f.output.as_raw()),
            depth_rect: [0, 0, f.render[0], f.render[1]],
            motion_rect: [0, 0, mv[0], mv[1]],
            count: 1,
            index: 1,
            t: 0.5,
            id,
            scale: f.vectors_scale,
            jitter: f.jitter,
            near: a.min(b),
            far: a.max(b),
            transfer: if self.flags & 32 != 0 { 3 } else { 1 },
            hdr: ((self.flags & 32) != 0) as u32,
            inverted: ((self.flags & 8) != 0) as u32,
            jittered: ((self.flags & 4) != 0) as u32,
            reset: f.reset as u32,
            hud: 1,
            has_basis: 1,
            right: f.right,
            up: f.up,
            forward: f.forward,
            disabled: std::ptr::addr_of_mut!(disabled) as usize,
            ..Default::default()
        };
        let _lock = SERIAL.lock().unwrap_or_else(|e| e.into_inner());
        // SAFETY: the presenter retains input and output textures, the command
        // list and the feature through its fence. Cut feedback is synchronous.
        let code = unsafe { (api.fg_eval)(api.ctx, self.feature.handle, list, &desc) };
        if code == 0 {
            Ok(disabled == 0)
        } else {
            Err(format!("ANR FG evaluation failed ({code})"))
        }
    }
}

#[cfg(test)]
#[test]
#[ignore = "requires D3D12 and verified ANR 0.2.1 SDK"]
fn anr_device() {
    use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_12_0;
    use windows::Win32::Graphics::Direct3D12::*;
    let mut d: Option<ID3D12Device> = None;
    unsafe { D3D12CreateDevice(None, D3D_FEATURE_LEVEL_12_0, &mut d) }.unwrap();
    let device = d.unwrap();
    let path = std::env::var_os("BLACK_TEA_ANR_DLL").unwrap();
    let api = load(std::path::Path::new(&path), device.as_raw(), true).unwrap();
    println!("ANR device: SR ready, RR {}, FG {}", api.rr, api.fg);
    assert!(api.rr && api.fg);
    assert!(API.set(Ok(api)).is_ok());
    let api = API.get().unwrap().as_ref().unwrap();
    let mut slots = Slots::default();
    let output = if std::env::var_os("ANR_TEST_1440P").is_some() {
        [2560, 1440]
    } else {
        [1920, 1080]
    };
    let (w, h) = super::scaled_size(output[0] as i32, output[1] as i32, super::QUALITY, super::ANR);
    let render = [w as u32, h as u32];
    println!("ANR quality {render:?} -> {output:?}");
    for kind in [SR, RR] {
        let f = slots
            .obtain(
                api,
                Key {
                    kind,
                    render,
                    output,
                    flags: 1 | 2 | 8 | 64,
                },
                std::ptr::null_mut(),
            )
            .unwrap();
        println!("ANR {kind} created");
        assert!(Arc::ptr_eq(
            &f,
            &slots.obtain(api, f.key, std::ptr::null_mut()).unwrap()
        ));
    }
    let _fg = Generator::make(output, 28, render, 8).unwrap();
    println!("ANR 2x created");
    // The SDK stays resident when F10 switches away. This must never pin
    // the selected provider or keep the RR guides active on other providers.
    assert!(available());
    for (pick, active_now, rr_now) in [
        (super::ANR, true, false), (super::ANR_RR, true, true),
        (super::OWN, false, false), (super::ANR, true, false),
    ] {
        let before = super::upscaler_of(super::taken());
        super::ask_upscaler(Some(pick));
        assert_eq!(super::upscaler(), before, "provider changed before reset");
        super::resetting();
        assert_eq!(super::upscaler(), pick);
        assert_eq!(active(), active_now);
        assert_eq!(rr(), rr_now);
    }

    use windows::Win32::Graphics::Dxgi::Common::*;
    // SAFETY: all lists, features and committed textures stay alive until their fence.
    unsafe {
        let queue: ID3D12CommandQueue = device
            .CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
                Type: D3D12_COMMAND_LIST_TYPE_DIRECT,
                ..Default::default()
            })
            .unwrap();
        let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap();
        let texture = |[w, h]: [u32; 2], format: DXGI_FORMAT, write: bool| -> ID3D12Resource {
            let mut r = None;
            device
                .CreateCommittedResource(
                    &D3D12_HEAP_PROPERTIES {
                        Type: D3D12_HEAP_TYPE_DEFAULT,
                        ..Default::default()
                    },
                    D3D12_HEAP_FLAG_NONE,
                    &D3D12_RESOURCE_DESC {
                        Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
                        Width: w as u64,
                        Height: h,
                        DepthOrArraySize: 1,
                        MipLevels: 1,
                        Format: format,
                        SampleDesc: DXGI_SAMPLE_DESC {
                            Count: 1,
                            Quality: 0,
                        },
                        Flags: if write {
                            D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS
                        } else {
                            D3D12_RESOURCE_FLAG_NONE
                        },
                        ..Default::default()
                    },
                    if write {
                        D3D12_RESOURCE_STATE_UNORDERED_ACCESS
                    } else {
                        D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE
                    },
                    None,
                    &mut r,
                )
                .unwrap();
            r.unwrap()
        };
        let rgb = DXGI_FORMAT_R16G16B16A16_FLOAT;
        let rgba = DXGI_FORMAT_R8G8B8A8_UNORM;
        let color = texture(render, rgb, false);
        let depth = texture(render, DXGI_FORMAT_R32_FLOAT, false);
        let mv = texture(render, DXGI_FORMAT_R16G16_FLOAT, false);
        let dst = texture(output, rgb, true);
        let albedo = texture(render, rgba, false);
        let normals = texture(render, rgb, false);
        let hit = texture(render, DXGI_FORMAT_R16_FLOAT, false);
        let picture = texture(output, rgba, false);
        let generated = texture(output, rgba, true);
        let mut seq = 0;
        for kind in [SR, RR, FG] {
            for id in 1..=2 {
                let alloc: ID3D12CommandAllocator = device
                    .CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT)
                    .unwrap();
                let list: ID3D12GraphicsCommandList = device
                    .CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, &alloc, None)
                    .unwrap();
                let cmd = list.as_raw();
                let base = Frame {
                    color: color.as_raw(),
                    depth: depth.as_raw(),
                    vectors: mv.as_raw(),
                    out: dst.as_raw(),
                    exposure: None,
                    reactive: None,
                    render,
                    output,
                    jitter: [0.; 2],
                    scale: [w as f32, h as f32],
                    pre_exposure: 1.,
                    planes: [0.1, 10000.],
                    clip: None,
                    reset: id == 1,
                    flags: 9,
                    index: id,
                }
                .descriptor(id == 1);
                if kind == SR {
                    assert_eq!(
                        (api.sr)(api.ctx, slots.sr.as_ref().unwrap().handle, cmd, &base),
                        0
                    );
                } else if kind == RR {
                    let desc = Rr {
                        size: size_of::<Rr>() as u32,
                        base,
                        diffuse: tex(albedo.as_raw()),
                        specular: tex(albedo.as_raw()),
                        normals: tex(normals.as_raw()),
                        hit: tex(hit.as_raw()),
                        packed: 1,
                        ..Default::default()
                    };
                    assert_eq!(
                        (api.rr_eval)(api.ctx, slots.rr.as_ref().unwrap().handle, cmd, &desc),
                        0
                    );
                } else {
                    let frame = crate::fsrfg::Frame {
                        swap_chain: std::ptr::null_mut(),
                        depth: &depth,
                        vectors: &mv,
                        picture: &picture,
                        output: &generated,
                        size: output,
                        format: rgba,
                        render,
                        jitter: [0.; 2],
                        vectors_scale: [w as f32, h as f32],
                        planes: [0.1, 10000.],
                        fov: 1.,
                        frame_ms: 16.,
                        reset: id == 1,
                        position: [0.; 3],
                        right: [1., 0., 0.],
                        up: [0., 1., 0.],
                        forward: [0., 0., 1.],
                    };
                    let show = _fg.generate(cmd, &frame, id).unwrap();
                    println!("ANR FG interpolated={show}");
                    assert_eq!(show, id == 2);
                }
                list.Close().unwrap();
                queue.ExecuteCommandLists(&[Some(list.cast().unwrap())]);
                seq += 1;
                queue.Signal(&fence, seq).unwrap();
                let start = std::time::Instant::now();
                while fence.GetCompletedValue() < seq {
                    assert!(start.elapsed().as_secs() < 45);
                    std::thread::sleep(std::time::Duration::from_millis(1));
                }
                device.GetDeviceRemovedReason().unwrap();
                println!("ANR feature {kind} frame {id} completed");
            }
        }
    }
}
