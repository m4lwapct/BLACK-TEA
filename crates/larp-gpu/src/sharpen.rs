//! Sharpening of the upscaled picture, one strength for whichever upscaler
//! answers the title's (the layer's settings, [`ask`]): FSR sharpens with
//! its own RCAS, given the strength in its dispatch (`crate::fsr`); DLSS
//! has no sharpening of its own, so a compute pass of ours runs directly on
//! DLSS's output using either **AMD FidelityFX RCAS** (default, with
//! anti-ringing + denoise) or **AMD FidelityFX CAS** (contrast-adaptive
//! micro-contrast), selectable live via [`ask_mode`]. With the title's own
//! upscaler nothing is sharpened.
//!
//! # HDR-safe math (`SHARPEN_HDR`)
//!
//! When the upscaler runs pre-tonemap on linear, scene-referred HDR
//! (`FFX_HDR`), naive sharpening creates dark halos around bright edges and
//! spikes specular highlights into bloom blowups. Both RCAS and CAS wrap
//! their taps in a hue-preserving logarithmic transform
//! (`tm = sqrt(log2(1 + m) / 16)`), run in `[0, 1)`, and invert back to linear
//! HDR with a local neighborhood radiance ceiling so highlights stay crisp
//! without fireflies or halo rings.
//!
//! # Zero-copy dispatch ([`prepare_dlss_target`], [`record_from`])
//!
//! DLSS writes directly into our scratch UAV texture (`src`), then this pass
//! reads `src` (`SRV`) and writes the sharpened image straight into the
//! title's `output` (`UAV`) with zero full-frame copy.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::Relaxed};
use std::sync::{Mutex, OnceLock};

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Interface;

use crate::barriers::{ACCESS_SHADER_RESOURCE, LAYOUT_UNORDERED_ACCESS};
use crate::host::HostList;

#[cfg(feature = "replay")]
pub mod replay;

/// Which sharpening filter runs on DLSS's output ([`ask_mode`]).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum Mode {
    /// AMD FidelityFX RCAS: analytical anti-ringing lobe bounds + single-pixel
    /// noise damping (best default for DLSS + ray tracing).
    Rcas = 0,
    /// AMD FidelityFX CAS: 3x3 contrast-adaptive micro-contrast sharpening.
    Cas = 1,
}

impl Mode {
    fn from_u32(v: u32) -> Self {
        match v {
            1 => Self::Cas,
            _ => Self::Rcas,
        }
    }

    pub(crate) fn label(self) -> &'static str {
        match self {
            Self::Rcas => "AMD RCAS",
            Self::Cas => "AMD CAS",
        }
    }

    fn index(self, hdr: bool) -> usize {
        (self as usize) * 2 + usize::from(hdr)
    }
}

/// The strength asked for, 0 (off) to 1, as an `f32`'s bits.
static ASKED: AtomicU32 = AtomicU32::new(0);

/// Which DLSS sharpening filter is selected (`Mode::Rcas` by default).
static MODE: AtomicU32 = AtomicU32::new(Mode::Rcas as u32);

/// Asks for a strength, 0 (off) to 1; taken at the next dispatch.
pub fn ask(strength: f64) {
    let s = if strength.is_finite() { strength.clamp(0.0, 1.0) as f32 } else { 0.0 };
    ASKED.store(s.to_bits(), Relaxed);
}

/// The strength asked for, 0 (off) to 1.
pub fn strength() -> f32 {
    f32::from_bits(ASKED.load(Relaxed))
}

/// Selects the sharpening filter used on DLSS output (`0` = RCAS, `1` = CAS);
/// taken at the next dispatch.
pub fn ask_mode(mode: u32) {
    MODE.store(Mode::from_u32(mode) as u32, Relaxed);
}

/// The currently selected DLSS sharpening filter.
pub fn mode() -> Mode {
    Mode::from_u32(MODE.load(Relaxed))
}

const GROUP_DIM: u32 = 8;
const NATIVE_DIM: u32 = 16;

/// Whether `LARP_SHARPEN_RCAS_TILE` enables the groupshared 10x10-tile linear
/// HDR RCAS prototype. Default is off (`false`) until benchmarked; only
/// explicit `1`, `on`, or `true` (case-insensitive, trimmed) opt in.
fn rcas_tile_flag_on(value: Option<&std::ffi::OsStr>) -> bool {
    value
        .and_then(|v| v.to_str())
        .map(str::trim)
        .is_some_and(|v| v == "1" || v.eq_ignore_ascii_case("on") || v.eq_ignore_ascii_case("true"))
}

/// Process-wide opt-in switch for the shared HDR RCAS and 14x14 luma tile
/// shader (`LARP_SHARPEN_RCAS_TILE`, default off). Evaluated lazily only when
/// linear HDR RCAS compiles its pipeline.
fn rcas_tile_enabled() -> bool {
    static ON: OnceLock<bool> = OnceLock::new();
    *ON.get_or_init(|| {
        let on = rcas_tile_flag_on(std::env::var_os("LARP_SHARPEN_RCAS_TILE").as_deref());
        tracing::info!(on, "perf: shared HDR RCAS and 14x14 luma tile (LARP_SHARPEN_RCAS_TILE)");
        on
    })
}

/// Whether `(mode, hdr)` uses the groupshared 10x10 tile when `tile_opt_in` is
/// requested: strictly linear HDR RCAS only; SDR RCAS and CAS always stay on
/// the direct path.
fn uses_rcas_tile(mode: Mode, hdr: bool, tile_opt_in: bool) -> bool {
    tile_opt_in && mode == Mode::Rcas && hdr
}

/// Views in our heap, used as a ring: a pass writes two (our scratch texture's
/// SRV, the title output's UAV), which last until its list has run.
const VIEWS: u32 = 64;

/// The first subresource, as a barrier's range.
const FIRST: [u32; 6] = [0; 6];

/// Why the pass was given up for the run.
static GIVEN_UP: OnceLock<String> = OnceLock::new();
/// The frame of the last DLSS evaluation ([`prepare_dlss_target`]; 0: none yet)
/// and whether it was linear HDR.
static LAST_DLSS: AtomicU64 = AtomicU64::new(0);
static HDR: AtomicBool = AtomicBool::new(false);
/// Passes recorded since the last report; scratch textures made since start.
static PASSES: AtomicU64 = AtomicU64::new(0);
static MADE: AtomicU64 = AtomicU64::new(0);

fn give_up(why: String) {
    if GIVEN_UP.set(why.clone()).is_ok() {
        tracing::warn!("sharpening: DLSS sharpening given up for the run; DLSS's picture is not sharpened: {why}");
    }
}

#[repr(C)]
#[derive(Clone, Copy)]
struct Params {
    width: u32,
    height: u32,
    strength: f32,
    _pad: u32,
}

const CONSTANTS: u32 = (size_of::<Params>() / 4) as u32;
const _: () = assert!(CONSTANTS == 4);

// The shader uses 0 for balanced, 1 for the rc.4 response and 2 for strong.
fn noise_mode() -> u32 {
    static MODE: OnceLock<u32> = OnceLock::new();
    *MODE.get_or_init(|| match std::env::var("BLACK_TEA_NOISE").as_deref() {
        Ok("1") => 0,
        Ok("2") => 2,
        _ => 1,
    })
}

fn fsr_filter() -> bool {
    static FSR_FILTER: OnceLock<bool> = OnceLock::new();
    *FSR_FILTER.get_or_init(|| std::env::var("BLACK_TEA_FSR_DENOISE").as_deref() == Ok("1") && noise_mode() != 1)
}

static NATIVE_ACTIVE: AtomicBool = AtomicBool::new(false);
static NATIVE_DISPATCHES: AtomicU64 = AtomicU64::new(0);
pub(crate) fn native_dispatches() -> u64 { NATIVE_DISPATCHES.load(Relaxed) }
const SCALED_HDR: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/scaled-hdr.dxil"));
const NATIVE_HDR: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/native-hdr.dxil"));
const ORIGINAL_NATIVE: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/original-native.dxil"));
const ORIGINAL_SCALED: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/original-scaled.dxil"));

fn kernels(noise: u32) -> (&'static [u8], &'static [u8]) {
    match noise {
        1 => (ORIGINAL_NATIVE, ORIGINAL_SCALED),
        _ => (NATIVE_HDR, SCALED_HDR),
    }
}

const SHADER_BODY: &str = r#"
cbuffer Params : register(b0) {
    uint g_width;
    uint g_height;
    float g_strength;
    uint g_pad;
};

Texture2D<float4> g_src : register(t0);
RWTexture2D<float4> g_dst : register(u0);

float3 sanitize(float3 c) {
    return float3(
        (c.r > 0.0) ? min(c.r, 65504.0) : 0.0,
        (c.g > 0.0) ? min(c.g, 65504.0) : 0.0,
        (c.b > 0.0) ? min(c.b, 65504.0) : 0.0
    );
}

float max3(float3 v) {
    return max(v.r, max(v.g, v.b));
}

float4 load_clamped(int2 p) {
    int2 max_coord = max(int2((int)g_width - 1, (int)g_height - 1), int2(0, 0));
    int2 q = clamp(p, int2(0, 0), max_coord);
    return g_src.Load(int3(q, 0));
}

#if SHARPEN_HDR
#if !SHARPEN_CAS

// Antisymmetric contrast transfer in scene-linear luminance. The
// [1,1,-1,-1] derivative has zero response at Nyquist for any phase.
// Use the outer taps to discriminate an isolated step from two-pixel
// repeating stripes where the two inner gradients may both be zero.
float pair_flux(float farL, float left, float a, float b, float right, float farR) {
    float diff = a - b;
    float span = abs(diff);
    float base = min(a, b);
    float relative = span * rcp(max(a + b, 0.0001));
    float inverse = rcp(max(span, 1e-6));
    float slope = 0.5 * (diff + (left - right));
    float outer = abs(left-a) + abs(right-b) + abs(farL-left) + abs(farR-right);
    float support = smoothstep(0.06, 0.40, outer * inverse);
    // The ramps do not overlap. Apply their common cubic once.
    float gate = saturate(min((relative - 0.002) * 100.0, (0.44 - relative) * (1.0 / 0.30)));
    float band = gate * gate * (3.0 - 2.0 * gate);
    // The local gradient estimates the attenuation of a symmetric
    // low-pass kernel. Recover more of the middle frequencies where
    // the outer gradient weakens, preserving zeros at the Nyquist limit.
    float response = abs(slope) * inverse;
    float recovery = 1.0 + 0.395 * saturate(1.60 - response);

    float limit = min(span * recovery, 0.197 * base);
    float flux = clamp(1.65 * slope * recovery, -limit, limit);
    return diff * slope > 0.0 ? flux * support * band : 0.0;
}

#if SHARPEN_RCAS_TILE
// Each lane contributes its center. The cross-shaped halo adds 96
// texels per group, shared by every radius-1/2/3 lookup.
groupshared float g_luma[14][14];
float detail_luma(int2 p) {
    return g_luma[p.y][p.x];
}
#else
float detail_luma(int2 p) {
    return dot(sanitize(load_clamped(p).rgb), float3(0.2126, 0.7152, 0.0722));
}

#endif
float3 resolve_detail(int2 p, float3 centerRGB, float3 filtered, float strength, float4 crossLuma) {
    float e = dot(centerRGB, float3(0.2126, 0.7152, 0.0722));
    float l = crossLuma.x, r = crossLuma.y, t = crossLuma.z, b = crossLuma.w;
    float ll = detail_luma(p - int2(2,0)), rr = detail_luma(p + int2(2,0));
    float tt = detail_luma(p - int2(0,2)), bb = detail_luma(p + int2(0,2));
    float flux = pair_flux(rr, r, e, l, ll, detail_luma(p - int2(3,0)))
               + pair_flux(ll, l, e, r, rr, detail_luma(p + int2(3,0)))
               + pair_flux(bb, b, e, t, tt, detail_luma(p - int2(0,3)))
               + pair_flux(tt, t, e, b, bb, detail_luma(p + int2(0,3)));
    // Keep the original chromaticity. Avoid expanding bright specular
    // peaks into bloom or deepening the blacks on a dark silhouette.
    float low = min(e, min(min(l,r), min(t,b)));
    float high = max(e, max(max(l,r), max(t,b)));
    float y = dot(filtered, float3(0.2126, 0.7152, 0.0722));
    float bounded = clamp(y, max(low, e * 0.94), min(high, e * 1.06));
    float soft = 1.0 - smoothstep(0.35, 0.78, (high - low) / max(high + low, 1e-5));
    float delta = (bounded - e) * soft + flux * (0.26 * strength / (strength + 0.10));
    float gain = 1.0 + clamp(delta / max(e, 1e-5), -0.12, 0.12);
    return min(centerRGB * gain, 65504.0);
}

#endif
// Map the full finite FP16 range into [0, 1) without losing highlight
// headroom to an inverse asymptote. Return hue-preserving work-space RGB along
// with `m = max3(c)` so tiled linear HDR RCAS reuses both across neighbors.
float4 to_work_hdr_and_max(float3 raw_rgb) {
    float3 c = sanitize(raw_rgb);
    float m = max3(c);
    // A series near zero preserves the smallest FP16 steps even when
    // 1 + m rounds to 1 in float. Above the join, use the hardware log.
    float logPeak = m < 0.00390625
        ? m * (1.0 - m * (0.5 - m / 3.0)) * 1.44269504
        : log2(1.0 + m);
    float tm = sqrt(logPeak * (1.0 / 16.0));
    float3 w = (m > 0.0) ? c * (tm / m) : float3(0.0, 0.0, 0.0);
    return float4(w, m);
}
#endif

float3 to_work(float3 c) {
#if SHARPEN_HDR
    return to_work_hdr_and_max(c).rgb;
#else
    return saturate(sanitize(c));
#endif
}

float3 from_work(float3 t, float max_linear) {
#if SHARPEN_HDR
    t = max(t, 0.0);
    float tm = max(t.r, max(t.g, t.b));
    if (tm <= 1e-7) {
        return float3(0.0, 0.0, 0.0);
    }
    float u = min(tm, 1.0);
    float stops = u * u * 16.0;
    float x = stops * 0.69314718;
    float m = x < 0.00390625 ? x * (1.0 + x * (0.5 + x / 6.0)) : exp2(stops) - 1.0;
    // Limit overshoot both locally and at the FP16 storage boundary.
    m = min(m, max_linear * 1.25 + 0.25);
    m = min(m, 65504.0);
    return t * (m / tm);
#else
    return saturate(t);
#endif
}

float fast_luma(float3 c) {
    return 0.25 * c.r + 0.5 * c.g + 0.25 * c.b;
}

#if !SHARPEN_CAS
float3 rcas_filter(float3 b, float3 d, float3 e, float3 f, float3 h, float s) {
    // AMD FidelityFX RCAS (Robust Contrast Adaptive Sharpening) with single-
    // pixel denoise damping and analytical anti-ringing lobe bounds.
    float bL = fast_luma(b);
    float dL = fast_luma(d);
    float eL = fast_luma(e);
    float fL = fast_luma(f);
    float hL = fast_luma(h);

    float nz = 0.25 * (bL + dL + fL + hL) - eL;
    float maxL = max(max(max(bL, dL), max(fL, hL)), eL);
    float minL = min(min(min(bL, dL), min(fL, hL)), eL);
    nz = saturate(abs(nz) * rcp(max(maxL - minL, 1e-5)));
    nz = -0.5 * nz + 1.0;

    float3 mn4 = min(min(b, d), min(f, h));
    float3 mx4 = max(max(b, d), max(f, h));

    float3 hitMin = min(mn4, e) * rcp(max(4.0 * mx4, 1e-5));
    float3 hitMax = (1.0 - max(mx4, e)) * rcp(min(4.0 * mn4 - 4.0, -1e-5));
    float3 lobeRGB = max(-hitMin, hitMax);

    // RCAS limit: 0.25 - 1/16 = 0.1875.
    float lobe = max(-0.1875, min(max3(lobeRGB), 0.0)) * s * nz;
    return (lobe * (b + d + f + h) + e) * rcp(4.0 * lobe + 1.0);
}
#endif

#if SHARPEN_RCAS_TILE && SHARPEN_HDR && !SHARPEN_CAS
// 10x10 work-space tile for an 8x8 threadgroup plus its 1-pixel cross halo.
// Each cell stores full-precision float4(to_work(rgb), max3(sanitize(rgb))).
// The 4 diagonal corners (0,0), (9,0), (0,9), (9,9) are never read by RCAS.
groupshared float4 g_tile[10][10];

[numthreads(8, 8, 1)]
void main(
    uint3 tid : SV_DispatchThreadID,
    uint3 gid : SV_GroupID,
    uint3 gtid : SV_GroupThreadID,
    uint gi : SV_GroupIndex
) {
    int2 group_origin = int2(gid.xy * 8u);
    int2 pos = int2(tid.xy);

    // Every thread in the 8x8 group (including out-of-bounds edge threads)
    // loads its clamped interior pixel so neighboring in-bounds edge threads
    // observe the exact same clamped boundary values and all 64 threads reach
    // GroupMemoryBarrierWithGroupSync() unconditionally.
    float4 center = load_clamped(pos);
    float4 e_tap = to_work_hdr_and_max(center.rgb);
    g_tile[gtid.y + 1u][gtid.x + 1u] = e_tap;

    int2 local = int2(gtid.xy) + 3;
    g_luma[local.y][local.x] = dot(sanitize(center.rgb), float3(0.2126, 0.7152, 0.0722));
    // The first ring feeds both RCAS and the luminance filter. Corners
    // are never sampled. All lanes participate before the group barrier.
    uint side = (gi >> 3u) & 3u;
    int2 normal = side < 2u ? int2(0, 1) : int2(1, 0);
    int2 edge = normal.yx * int(gi & 7u) + normal * int((side & 1u) * 7u);
    int2 delta = (side & 1u) != 0u ? normal : -normal;
    int2 outer = edge + delta * int(2u + (gi >> 5u));
    float3 far_rgb = load_clamped(group_origin + outer).rgb;
    if (gi < 32u) {
        int2 inner = edge + delta;
        float3 rgb = load_clamped(group_origin + inner).rgb;
        g_tile[inner.y + 1][inner.x + 1] = to_work_hdr_and_max(rgb);
        g_luma[inner.y + 3][inner.x + 3] = dot(sanitize(rgb), float3(0.2126, 0.7152, 0.0722));
    }
    g_luma[outer.y + 3][outer.x + 3] = dot(sanitize(far_rgb), float3(0.2126, 0.7152, 0.0722));

    GroupMemoryBarrierWithGroupSync();

    if (tid.x >= g_width || tid.y >= g_height) {
        return;
    }

    float4 b_tap = g_tile[gtid.y     ][gtid.x + 1u];
    float4 d_tap = g_tile[gtid.y + 1u][gtid.x     ];
    float4 f_tap = g_tile[gtid.y + 1u][gtid.x + 2u];
    float4 h_tap = g_tile[gtid.y + 2u][gtid.x + 1u];

    float max_lin = max(max(max(b_tap.w, d_tap.w), max(f_tap.w, h_tap.w)), e_tap.w);
    float s = saturate(g_strength);
    float3 outRGB = rcas_filter(b_tap.rgb, d_tap.rgb, e_tap.rgb, f_tap.rgb, h_tap.rgb, s);

    float4 crossLuma = float4(detail_luma(local-int2(1,0)), detail_luma(local+int2(1,0)),
                              detail_luma(local-int2(0,1)), detail_luma(local+int2(0,1)));
    g_dst[pos] = float4(resolve_detail(local, sanitize(center.rgb), from_work(outRGB, max_lin), s, crossLuma), center.a);
}
#else
[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID) {
    if (tid.x >= g_width || tid.y >= g_height) {
        return;
    }
    int2 pos = int2(tid.xy);
    float4 center = load_clamped(pos);
    float3 b_lin = sanitize(load_clamped(pos + int2( 0, -1)).rgb);
    float3 d_lin = sanitize(load_clamped(pos + int2(-1,  0)).rgb);
    float3 e_lin = sanitize(center.rgb);
    float3 f_lin = sanitize(load_clamped(pos + int2( 1,  0)).rgb);
    float3 h_lin = sanitize(load_clamped(pos + int2( 0,  1)).rgb);

    float3 b = to_work(b_lin);
    float3 d = to_work(d_lin);
    float3 e = to_work(e_lin);
    float3 f = to_work(f_lin);
    float3 h = to_work(h_lin);

    float max_lin = max(max(max(max3(b_lin), max3(d_lin)), max(max3(f_lin), max3(h_lin))), max3(e_lin));
    float s = saturate(g_strength);

#if SHARPEN_CAS
    // AMD FidelityFX CAS (Contrast Adaptive Sharpening) with 3x3 soft min/max.
    float3 a_lin = sanitize(load_clamped(pos + int2(-1, -1)).rgb);
    float3 c_lin = sanitize(load_clamped(pos + int2( 1, -1)).rgb);
    float3 g_lin = sanitize(load_clamped(pos + int2(-1,  1)).rgb);
    float3 i_lin = sanitize(load_clamped(pos + int2( 1,  1)).rgb);
    float3 a = to_work(a_lin);
    float3 c = to_work(c_lin);
    float3 g = to_work(g_lin);
    float3 i = to_work(i_lin);
    max_lin = max(max_lin, max(max(max3(a_lin), max3(c_lin)), max(max3(g_lin), max3(i_lin))));

    float3 mnRGB = min(min(min(d, e), min(f, b)), h);
    float3 mnRGB2 = min(mnRGB, min(min(a, c), min(g, i)));
    mnRGB += mnRGB2;

    float3 mxRGB = max(max(max(d, e), max(f, b)), h);
    float3 mxRGB2 = max(mxRGB, max(max(a, c), max(g, i)));
    mxRGB += mxRGB2;

    float3 rcpMRGB = rcp(max(mxRGB, 1e-5));
    float3 ampRGB = sqrt(saturate(min(mnRGB, 2.0 - mxRGB) * rcpMRGB));

    // Scale linearly from 0.0 (off) to 1.0 (full official CAS peak -1/5) so
    // low values (0.1..0.3) are genuinely subtle instead of jumping straight
    // to -1/8.
    float3 wRGB = ampRGB * (-0.2 * s);
    float3 rcpWeightRGB = rcp(1.0 + 4.0 * wRGB);
    float3 outRGB = (b * wRGB + d * wRGB + f * wRGB + h * wRGB + e) * rcpWeightRGB;
#else
    float3 outRGB = rcas_filter(b, d, e, f, h, s);
#endif

#if SHARPEN_HDR && !SHARPEN_CAS
    const float3 lum = float3(0.2126, 0.7152, 0.0722);
    float4 crossLuma = float4(dot(d_lin,lum), dot(f_lin,lum), dot(b_lin,lum), dot(h_lin,lum));
    g_dst[pos] = float4(resolve_detail(pos, e_lin, from_work(outRGB, max_lin), s, crossLuma), center.a);
#else
    g_dst[pos] = float4(from_work(outRGB, max_lin), center.a);
#endif
}
#endif
"#;

/// The HLSL compute shader source for `mode` (RCAS or CAS), `hdr` (linear HDR
/// or SDR), and optional shared HDR RCAS and 14x14 luma tile (`tile_opt_in`).
/// Only `(Mode::Rcas, true)` enables the tiled path; SDR RCAS and CAS always
/// emit the direct shader unchanged.
fn source(mode: Mode, hdr: bool, tile_opt_in: bool) -> String {
    format!(
        "#define SHARPEN_HDR {}\n#define SHARPEN_CAS {}\n#define SHARPEN_RCAS_TILE {}\n{SHADER_BODY}",
        u8::from(hdr),
        u8::from(mode == Mode::Cas),
        u8::from(uses_rcas_tile(mode, hdr, tile_opt_in)),
    )
}

/// What the pass records with: the heap of its views, the root signature,
/// pipelines for `(RCAS|CAS) x (SDR|HDR)`, and our scratch texture.
struct Pass {
    #[cfg(feature = "replay")]
    signature: Vec<u8>,
    views: ID3D12DescriptorHeap,
    cpu: usize,
    gpu: u64,
    step: u32,
    next: AtomicU32,
    root: ID3D12RootSignature,
    pipelines: [OnceLock<Option<ID3D12PipelineState>>; 4],
    scaled: OnceLock<Option<ID3D12PipelineState>>,
    copy: Mutex<Option<ID3D12Resource>>,
}

// SAFETY: D3D12 objects are free-threaded.
unsafe impl Send for Pass {}
// SAFETY: as above.
unsafe impl Sync for Pass {}

fn pass(device: &ID3D12Device) -> Option<&'static Pass> {
    static PASS: OnceLock<Option<Pass>> = OnceLock::new();
    PASS.get_or_init(|| Pass::new(device).map_err(|e| give_up(format!("its heap or root signature ({e})"))).ok())
        .as_ref()
}

impl Pass {
    fn new(device: &ID3D12Device) -> windows::core::Result<Pass> {
        let kind = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
        let range = |kind, at| D3D12_DESCRIPTOR_RANGE {
            RangeType: kind,
            NumDescriptors: 1,
            BaseShaderRegister: 0,
            RegisterSpace: 0,
            OffsetInDescriptorsFromTableStart: at,
        };
        // t0, then u0.
        let ranges = [range(D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 0), range(D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 1)];
        let params = [
            crate::host::root_param_constants(0, CONSTANTS),
            D3D12_ROOT_PARAMETER {
                ParameterType: D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                Anonymous: D3D12_ROOT_PARAMETER_0 {
                    DescriptorTable: D3D12_ROOT_DESCRIPTOR_TABLE {
                        NumDescriptorRanges: ranges.len() as u32,
                        pDescriptorRanges: ranges.as_ptr(),
                    },
                },
                ShaderVisibility: D3D12_SHADER_VISIBILITY_ALL,
            },
        ];
        let desc = D3D12_ROOT_SIGNATURE_DESC {
            NumParameters: params.len() as u32,
            pParameters: params.as_ptr(),
            NumStaticSamplers: 0,
            pStaticSamplers: std::ptr::null(),
            Flags: D3D12_ROOT_SIGNATURE_FLAG_NONE,
        };
        // SAFETY: the description points at the live parameters and ranges;
        // the blob's bytes are used before it is dropped; plain heap creation.
        unsafe {
            let mut blob: Option<windows::Win32::Graphics::Direct3D::ID3DBlob> = None;
            D3D12SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION_1, &mut blob, None)?;
            let blob = blob.ok_or_else(windows::core::Error::empty)?;
            let bytes = std::slice::from_raw_parts(blob.GetBufferPointer().cast::<u8>(), blob.GetBufferSize());
            let root: ID3D12RootSignature = device.CreateRootSignature(0, bytes)?;
            let views: ID3D12DescriptorHeap = device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                Type: kind,
                NumDescriptors: VIEWS,
                Flags: D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                NodeMask: 0,
            })?;
            Ok(Pass {
                #[cfg(feature = "replay")]
                signature: bytes.to_vec(),
                cpu: views.GetCPUDescriptorHandleForHeapStart().ptr,
                gpu: views.GetGPUDescriptorHandleForHeapStart().ptr,
                step: device.GetDescriptorHandleIncrementSize(kind),
                views,
                next: AtomicU32::new(0),
                root,
                scaled: OnceLock::new(),
                pipelines: [OnceLock::new(), OnceLock::new(), OnceLock::new(), OnceLock::new()],
                copy: Mutex::new(None),
            })
        }
    }

    /// The pipeline for `(mode, hdr)`.
    fn pipeline(&self, device: &ID3D12Device, mode: Mode, hdr: bool) -> Option<&ID3D12PipelineState> {
        self.pipelines[mode.index(hdr)]
            .get_or_init(|| {
                let made = self.make(device, mode, hdr);
                made.map_err(|e| give_up(format!("{} pipeline, HDR {hdr} ({e})", mode.label()))).ok()
            })
            .as_ref()
    }

    fn make(&self, device: &ID3D12Device, mode: Mode, hdr: bool) -> windows::core::Result<ID3D12PipelineState> {
        let tile = mode == Mode::Rcas && hdr && rcas_tile_enabled();
        if (tile && std::env::var("BLACK_TEA_NATIVE_HDR").as_deref() == Ok("1"))
            || (fsr_filter() && mode == Mode::Rcas && hdr)
        {
            let (native, scaled) = kernels(noise_mode());
            if !native.is_empty() {
                match self.pipeline_from_code(device, native) {
                    Ok(pso) => {
                        // Compile both variants once so the first mode switch
                        // does not stall the host on a new compute PSO.
                        self.scaled.get_or_init(|| {
                            if scaled.is_empty() { return None; }
                            self.pipeline_from_code(device, scaled).map_err(|e| {
                                tracing::warn!(error = %e, "scaled HDR detail unavailable, using native detail");
                            }).ok()
                        });
                        NATIVE_ACTIVE.store(true, Relaxed);
                        tracing::info!(bytes = native.len(), noise = noise_mode(),
                            "BLACK-TEA HDR detail pipeline ready");
                        return Ok(pso);
                    }
                    Err(e) => tracing::warn!(error = %e, "native HDR pipeline refused, falling back to tiled RCAS"),
                }
            } else {
                tracing::warn!("native HDR absent from this build, falling back to tiled RCAS");
            }
        }
        self.make_with(device, mode, hdr, tile)
    }

    fn make_with(
        &self,
        device: &ID3D12Device,
        mode: Mode,
        hdr: bool,
        tile_opt_in: bool,
    ) -> windows::core::Result<ID3D12PipelineState> {
        use windows::core::s;
        let code = crate::host::compile(&source(mode, hdr, tile_opt_in), s!("main"), s!("cs_5_1"))?;
        let pipeline = self.pipeline_from_code(device, &code)?;
        #[cfg(feature = "replay")]
        if mode == Mode::Rcas && hdr && !tile_opt_in {
            replay::remember_pipeline(&self.signature, &code);
        }
        Ok(pipeline)
    }

    #[inline]
    fn pipeline_from_code(
        &self,
        device: &ID3D12Device,
        code: &[u8],
    ) -> windows::core::Result<ID3D12PipelineState> {
        // SAFETY: the description points at the live code and root signature.
        unsafe {
            device.CreateComputePipelineState(&D3D12_COMPUTE_PIPELINE_STATE_DESC {
                pRootSignature: std::mem::transmute_copy(&self.root),
                CS: D3D12_SHADER_BYTECODE { pShaderBytecode: code.as_ptr().cast(), BytecodeLength: code.len() },
                ..Default::default()
            })
        }
    }

    /// Our scratch UAV texture matching `desc`'s size and format.
    fn copy(&self, device: &ID3D12Device, desc: &D3D12_RESOURCE_DESC, mode: Mode, hdr: bool) -> Option<ID3D12Resource> {
        let mut copy = self.copy.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(c) = copy.as_ref() {
            // SAFETY: a live resource.
            let d = unsafe { c.GetDesc() };
            if (d.Width, d.Height, d.Format) == (desc.Width, desc.Height, desc.Format) {
                return Some(c.clone());
            }
        }
        if desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || desc.DepthOrArraySize != 1 || desc.SampleDesc.Count != 1 {
            give_up(format!("the output is no plain 2D texture ({desc:?})"));
            return None;
        }
        if !usable(device, desc.Format) {
            give_up(format!("the output's format {} cannot be loaded and stored by shaders on this host", desc.Format.0));
            return None;
        }
        let made_desc = D3D12_RESOURCE_DESC {
            MipLevels: 1,
            Alignment: 0,
            Layout: D3D12_TEXTURE_LAYOUT_UNKNOWN,
            Flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
            ..*desc
        };
        let heap = D3D12_HEAP_PROPERTIES { Type: D3D12_HEAP_TYPE_DEFAULT, ..Default::default() };
        let mut made: Option<ID3D12Resource> = None;
        // SAFETY: plain creation of a texture; starts in UAV layout so DLSS can
        // write directly into it before RCAS/CAS sharpens into the title's output.
        let result = unsafe {
            device.CreateCommittedResource(
                &heap,
                D3D12_HEAP_FLAG_NONE,
                &made_desc,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                None,
                &mut made,
            )
        };
        let made = match (result, made) {
            (Ok(()), Some(t)) => t,
            (result, _) => {
                give_up(format!("a scratch target ({}x{}, format {}: {result:?})", desc.Width, desc.Height, desc.Format.0));
                return None;
            }
        };
        crate::hostmem::committed(crate::hostmem::Pool::Sharpen, &heap, &made);
        MADE.fetch_add(1, Relaxed);
        let filter = if hdr && mode == Mode::Rcas && NATIVE_ACTIVE.load(Relaxed) {
            "BLACK-TEA Native Detail"
        } else {
            mode.label()
        };
        tracing::info!(
            size = format_args!("{}x{}", desc.Width, desc.Height),
            format = desc.Format.0,
            filter,
            space = if hdr { "linear HDR" } else { "SDR" },
            strength = strength(),
            "sharpening: {} on the upscaled picture; scratch target made",
            filter,
        );
        *copy = Some(made.clone());
        Some(made)
    }
}

/// Whether shaders on the host can load from `format` and store to it through
/// a typed unordered access view.
fn usable(device: &ID3D12Device, format: DXGI_FORMAT) -> bool {
    let mut support = D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format: format, ..Default::default() };
    // SAFETY: a plain query into a struct of its size.
    let asked = unsafe {
        device.CheckFeatureSupport(D3D12_FEATURE_FORMAT_SUPPORT, (&raw mut support).cast(), size_of_val(&support) as u32)
    };
    asked.is_ok()
        && support.Support1.0 & D3D12_FORMAT_SUPPORT1_SHADER_LOAD.0 != 0
        && support.Support1.0 & D3D12_FORMAT_SUPPORT1_TYPED_UNORDERED_ACCESS_VIEW.0 != 0
        && support.Support2.0 & D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE.0 != 0
}

/// Prepares our scratch UAV texture for DLSS to write directly into when
/// sharpening is active, avoiding a full-frame CopyTextureRegion and barriers
/// on the title's output texture. Returns the scratch texture paired with the
/// captured strength and filter mode so `record_from` always runs with the
/// exact pipeline validated here.
pub(crate) fn prepare_dlss_target(output: *mut c_void, hdr: bool) -> Option<(ID3D12Resource, f32, Mode)> {
    LAST_DLSS.store(crate::frame::current().max(1), Relaxed);
    HDR.store(hdr, Relaxed);
    let strength = strength();
    let mode = mode();
    let noise_only = hdr && mode == Mode::Rcas && noise_mode() != 1 && rcas_tile_enabled();
    if (strength <= 0.0 && !noise_only) || GIVEN_UP.get().is_some() {
        return None;
    }
    // SAFETY: the host texture of the title's output, alive through this call.
    let output = unsafe { ID3D12Resource::from_raw_borrowed(&output) }?;
    let host = crate::host::host()?;
    let pass = pass(&host.device)?;
    let _pipeline = pass.pipeline(&host.device, mode, hdr)?;
    if strength <= 0.0 && !NATIVE_ACTIVE.load(Relaxed) { return None; }
    // SAFETY: a live resource.
    let desc = unsafe { output.GetDesc() };
    pass.copy(&host.device, &desc, mode, hdr).map(|src| (src, strength, mode))
}

/// FSR keeps its SDK sharpening. Use only the luminance filter after it,
/// on a checked linear-HDR UAV with a full-size, single-slice view. Any
/// rejected layout, allocation or PSO leaves the original SDK output in use.
pub(crate) fn fsr_target(out: &ID3D12Resource, size: [u32; 2]) -> Option<ID3D12Resource> {
    if !fsr_filter() || GIVEN_UP.get().is_some() { return None; }
    // SAFETY: a live output resource supplied by the dispatch.
    let d = unsafe { out.GetDesc() };
    if d.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || d.DepthOrArraySize != 1 ||
       d.SampleDesc.Count != 1 || d.MipLevels != 1 ||
       d.Flags.0 & D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS.0 == 0 ||
       d.Format != DXGI_FORMAT_R16G16B16A16_FLOAT ||
       d.Width != u64::from(size[0]) || d.Height != size[1] { return None; }
    let host = crate::host::host()?;
    let p = pass(&host.device)?;
    p.pipeline(&host.device, Mode::Rcas, true)?;
    if !NATIVE_ACTIVE.load(Relaxed) { return None; }
    p.copy(&host.device, &d, Mode::Rcas, true)
}

/// Runs RCAS or CAS sharpening reading directly from `src` (which DLSS just
/// wrote in `LAYOUT_UNORDERED_ACCESS`) and writing into the title's `output`
/// (already in `LAYOUT_UNORDERED_ACCESS`), with zero full-frame copy.
pub(crate) fn record_from(
    list: &HostList,
    state: &mut crate::draw::State,
    src: &ID3D12Resource,
    output: *mut c_void,
    hdr: bool,
    strength: f32,
    mode: Mode,
    scaled_sr: bool,
) {
    // A previously prepared scratch image must still reach the output
    // if a different size failed allocation on a concurrent recording.
    // SAFETY: the host texture of the title's output, alive through this call.
    let Some(output) = (unsafe { ID3D12Resource::from_raw_borrowed(&output) }) else { return };
    let Some(host) = crate::host::host() else { return };
    let Some(pass) = pass(&host.device) else { return };
    let Some(pipeline) = pass.pipeline(&host.device, mode, hdr) else { return };
    let pipeline = if scaled_sr && hdr && mode == Mode::Rcas {
        if let Some(Some(scaled)) = pass.scaled.get() {
            static FIRST: std::sync::Once = std::sync::Once::new();
            FIRST.call_once(|| tracing::info!("BLACK-TEA scaled HDR narrow edge protection active"));
            scaled
        } else { pipeline }
    } else { pipeline };
    // SAFETY: a live resource.
    let desc = unsafe { output.GetDesc() };
    let (width, height) = (desc.Width as u32, desc.Height);
    let params = Params { width, height, strength, _pad: noise_mode() };
    let slot = pass.next.fetch_add(1, Relaxed) % (VIEWS / 2) * 2;
    #[cfg(feature = "replay")]
    let live = if mode == Mode::Rcas && hdr && !rcas_tile_enabled() {
        replay::live(pass, &host.device, pipeline)
    } else {
        None
    };
    #[cfg(feature = "replay")]
    let pipeline = live.map_or(pipeline, |(chosen, _)| chosen);
    #[cfg(feature = "replay")]
    let capture = if mode == Mode::Rcas && hdr && !rcas_tile_enabled() {
        replay::record::begin(list, src, output, &params)
    } else {
        None
    };
    let [src_to_srv, src_to_uav] = crate::barriers::around(src, FIRST, LAYOUT_UNORDERED_ACCESS, ACCESS_SHADER_RESOURCE);
    let zone_name = match mode {
        Mode::Rcas if fsr_filter() => "layer: FSR HDR noise reduction",
        Mode::Rcas => "layer: AMD RCAS sharpening of DLSS's picture",
        Mode::Cas => "layer: AMD CAS sharpening of DLSS's picture",
    };
    crate::cardzones::own(list, zone_name);
    #[cfg(feature = "diagnostics")]
    list.note_op(|| format!("{} sharpening (ours): zero-copy sharpen from DLSS scratch into output", mode.label()));
    let l = &list.list;
    // SAFETY: an open list; slots of our heap; `src` kept alive on the list and
    // `output` live; our heap, root signature and pipeline live for the process.
    unsafe {
        crate::barriers::record_textures(l, &[src_to_srv]);
        #[cfg(feature = "replay")]
        if let Some((_, label)) = live {
            crate::cardzones::own(list, label);
        }
        pass.dispatch(
            &host.device, l, pipeline, src, output, desc.Format, slot, &params,
            if hdr && mode == Mode::Rcas && NATIVE_ACTIVE.load(Relaxed) { NATIVE_DIM } else { GROUP_DIM },
            #[cfg(feature = "replay")]
            None,
        );
        if hdr && mode == Mode::Rcas && NATIVE_ACTIVE.load(Relaxed) {
            NATIVE_DISPATCHES.fetch_add(1, Relaxed);
        }
        #[cfg(feature = "replay")]
        if live.is_some() {
            crate::cardzones::own(list, "layer: RCAS return to UAV");
        }
        crate::barriers::record_textures(l, &[src_to_uav]);
    }
    #[cfg(feature = "replay")]
    if let Some(capture) = capture {
        capture.finish(list, output);
    }
    list.keep(src);
    state.after_foreign(list);
    PASSES.fetch_add(1, Relaxed);
}

impl Pass {
    /// # Safety
    /// The caller owns the two descriptor slots through GPU completion. The textures
    /// must be live in SRV and UAV state, with the indicated format and extent.
    #[inline]
    #[allow(clippy::too_many_arguments)]
    unsafe fn dispatch(
        &self,
        device: &ID3D12Device,
        list: &ID3D12GraphicsCommandList,
        pipeline: &ID3D12PipelineState,
        src: &ID3D12Resource,
        output: &ID3D12Resource,
        format: DXGI_FORMAT,
        slot: u32,
        params: &Params,
        group_dim: u32,
        #[cfg(feature = "replay")] timestamps: Option<&ID3D12QueryHeap>,
    ) {
        let cpu = |at: u32| D3D12_CPU_DESCRIPTOR_HANDLE {
            ptr: self.cpu + ((slot + at) * self.step) as usize,
        };
        let read = D3D12_SHADER_RESOURCE_VIEW_DESC {
            Format: format,
            ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
            Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                Texture2D: D3D12_TEX2D_SRV { MostDetailedMip: 0, MipLevels: 1, ..Default::default() },
            },
        };
        let write = D3D12_UNORDERED_ACCESS_VIEW_DESC {
            Format: format,
            ViewDimension: D3D12_UAV_DIMENSION_TEXTURE2D,
            Anonymous: D3D12_UNORDERED_ACCESS_VIEW_DESC_0 {
                Texture2D: D3D12_TEX2D_UAV { MipSlice: 0, PlaneSlice: 0 },
            },
        };
        // SAFETY: the caller provides the live resources, slots and open list.
        unsafe {
            device.CreateShaderResourceView(src, Some(&read), cpu(0));
            crate::shows::wrote(cpu(0), Some(src), "as sharpener's view of DLSS's direct scratch output");
            device.CreateUnorderedAccessView(output, None::<&ID3D12Resource>, Some(&write), cpu(1));
            crate::shows::wrote(cpu(1), Some(output), "as sharpener's view of the upscaled picture");
            list.SetDescriptorHeaps(&[Some(self.views.clone())]);
            list.SetComputeRootSignature(&self.root);
            list.SetPipelineState(pipeline);
            list.SetComputeRoot32BitConstants(0, CONSTANTS, std::ptr::from_ref(params).cast(), 0);
            list.SetComputeRootDescriptorTable(1, D3D12_GPU_DESCRIPTOR_HANDLE {
                ptr: self.gpu + u64::from(slot * self.step),
            });
            #[cfg(feature = "replay")]
            if let Some(heap) = timestamps {
                list.EndQuery(heap, D3D12_QUERY_TYPE_TIMESTAMP, 0);
            }
            list.Dispatch(params.width.div_ceil(group_dim), params.height.div_ceil(group_dim), 1);
            #[cfg(feature = "replay")]
            if let Some(heap) = timestamps {
                list.EndQuery(heap, D3D12_QUERY_TYPE_TIMESTAMP, 1);
            }
        }
    }
}

/// For the settings menu: which sharpener runs, or why none.
pub fn status() -> String {
    if strength() <= 0.0 {
        return format!("Off (DLSS filter: {}).", mode().label());
    }
    if let Some(why) = GIVEN_UP.get() {
        return format!("{} failed: {why}.", mode().label());
    }
    match crate::dlss::upscaler() {
        crate::dlss::DLSS if LAST_DLSS.load(Relaxed) != 0 => {
            let space = if HDR.load(Relaxed) { "linear HDR" } else { "SDR" };
            format!("{} on DLSS's picture ({space}).", mode().label())
        }
        crate::dlss::DLSS => format!("{} on DLSS's picture.", mode().label()),
        crate::dlss::FSR if fsr_filter() && NATIVE_DISPATCHES.load(Relaxed) > 0 =>
            "FSR sharpening with HDR noise reduction.".to_owned(),
        crate::dlss::FSR => "FSR's own sharpening (RCAS).".to_owned(),
        _ => "The title's own upscaler is not sharpened.".to_owned(),
    }
}

/// The report's line (diagnostics builds), once DLSS has evaluated.
#[cfg(feature = "diagnostics")]
pub(crate) fn report(frames: f64) {
    if LAST_DLSS.load(Relaxed) == 0 {
        return;
    }
    tracing::debug!(
        "  sharpening ({} on DLSS's picture) per frame: {:.2} passes; strength {:.2}; since the start {} scratch targets \
         made{}",
        mode().label(),
        PASSES.swap(0, Relaxed) as f64 / frames,
        strength(),
        MADE.load(Relaxed),
        GIVEN_UP.get().map_or(String::new(), |why| format!("; given up: {why}")),
    );
}

#[cfg(test)]
mod detail_tests;

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::OsStr;

    #[test]
    fn all_rcas_and_cas_shader_variants_compile_cleanly() {
        use windows::core::s;
        for filter in [Mode::Rcas, Mode::Cas] {
            for hdr in [false, true] {
                let hlsl = source(filter, hdr, false);
                let bytecode = crate::host::compile(&hlsl, s!("main"), s!("cs_5_1"))
                    .unwrap_or_else(|e| panic!("{} (hdr={hdr}, tiled=false) failed to compile: {e}", filter.label()));
                assert!(bytecode.len() > 64, "{} (hdr={hdr}) bytecode unexpectedly tiny", filter.label());
            }
        }

        // The opt-in shared HDR RCAS and 14x14 luma tile variant compiles
        // cleanly and produces distinct shader bytecode from the default.
        let default_hlsl = source(Mode::Rcas, true, false);
        let tiled_hlsl = source(Mode::Rcas, true, true);
        assert!(default_hlsl.starts_with("#define SHARPEN_HDR 1\n#define SHARPEN_CAS 0\n#define SHARPEN_RCAS_TILE 0\n"));
        assert!(tiled_hlsl.starts_with("#define SHARPEN_HDR 1\n#define SHARPEN_CAS 0\n#define SHARPEN_RCAS_TILE 1\n"));
        let default_bc = crate::host::compile(&default_hlsl, s!("main"), s!("cs_5_1"))
            .expect("default linear HDR RCAS must compile");
        let tiled_bc = crate::host::compile(&tiled_hlsl, s!("main"), s!("cs_5_1"))
            .expect("tiled linear HDR RCAS must compile");
        assert!(tiled_bc.len() > 64, "tiled linear HDR RCAS bytecode unexpectedly tiny");
        assert_ne!(default_bc, tiled_bc, "tiled opt-in must emit a distinct groupshared shader");

        // SDR RCAS and CAS must stay identical even when tile opt-in is passed.
        assert_eq!(source(Mode::Rcas, false, true), source(Mode::Rcas, false, false));
        assert_eq!(source(Mode::Cas, false, true), source(Mode::Cas, false, false));
        assert_eq!(source(Mode::Cas, true, true), source(Mode::Cas, true, false));
    }

    #[test]
    fn rcas_tile_switch_defaults_off_and_gates_only_linear_hdr_rcas() {
        assert!(!rcas_tile_flag_on(None));
        for off in ["", " ", "0", "off", "OFF", "Off", "false", "FALSE", "no", "2", " 0 \r\n", "\toff "] {
            assert!(!rcas_tile_flag_on(Some(OsStr::new(off))), "{off:?} must keep tiled RCAS off");
        }
        for on in ["1", "on", "ON", "On", "true", "TRUE", "True", " 1 ", "\ton\r\n", " true "] {
            assert!(rcas_tile_flag_on(Some(OsStr::new(on))), "{on:?} must enable tiled RCAS");
        }

        for mode in [Mode::Rcas, Mode::Cas] {
            for hdr in [false, true] {
                for opt_in in [false, true] {
                    assert_eq!(
                        uses_rcas_tile(mode, hdr, opt_in),
                        mode == Mode::Rcas && hdr && opt_in,
                        "mode={mode:?} hdr={hdr} opt_in={opt_in}"
                    );
                }
            }
        }
    }

    #[test]
    fn mode_and_strength_round_trip_and_clamp() {
        assert_eq!(Mode::from_u32(0), Mode::Rcas);
        assert_eq!(Mode::from_u32(1), Mode::Cas);
        assert_eq!(Mode::from_u32(99), Mode::Rcas);
        assert_eq!(Mode::Rcas.index(false), 0);
        assert_eq!(Mode::Rcas.index(true), 1);
        assert_eq!(Mode::Cas.index(false), 2);
        assert_eq!(Mode::Cas.index(true), 3);

        ask(0.35);
        assert!((strength() - 0.35).abs() < 1e-6);
        ask(2.0);
        assert_eq!(strength(), 1.0);
        ask(-1.0);
        assert_eq!(strength(), 0.0);
        ask(f64::NAN);
        assert_eq!(strength(), 0.0);

        ask_mode(1);
        assert_eq!(mode(), Mode::Cas);
        ask_mode(0);
        assert_eq!(mode(), Mode::Rcas);
    }

    fn hlsl_sanitize(c: [f32; 3]) -> [f32; 3] {
        let f = |v: f32| if v > 0.0 { v.min(65504.0) } else { 0.0 };
        [f(c[0]), f(c[1]), f(c[2])]
    }

    fn hlsl_max3(v: [f32; 3]) -> f32 {
        v[0].max(v[1].max(v[2]))
    }

    fn hlsl_to_work_hdr_and_max(raw: [f32; 3]) -> [f32; 4] {
        let c = hlsl_sanitize(raw);
        let m = hlsl_max3(c);
        let stops = if m < 1.0 / 256.0 {
            m * (1.0 - m * (0.5 - m / 3.0)) * std::f32::consts::LOG2_E
        } else { (1.0 + m).log2() };
        let tm = (stops / 16.0).sqrt();
        let w = if m > 0.0 {
            let scale = tm / m;
            [c[0] * scale, c[1] * scale, c[2] * scale]
        } else {
            [0.0, 0.0, 0.0]
        };
        [w[0], w[1], w[2], m]
    }

    fn hlsl_from_work_hdr(t: [f32; 3], max_linear: f32) -> [f32; 3] {
        let t = [t[0].max(0.0), t[1].max(0.0), t[2].max(0.0)];
        let tm = hlsl_max3(t);
        if tm <= 1e-7 {
            return [0.0, 0.0, 0.0];
        }
        let u = tm.min(1.0);
        let stops = u * u * 16.0;
        let x = stops * std::f32::consts::LN_2;
        let peak = if x < 1.0 / 256.0 { x * (1.0 + x * (0.5 + x / 6.0)) } else { stops.exp2() - 1.0 };
        let m = peak.min(max_linear * 1.25 + 0.25).min(65504.0);
        let scale = m / tm;
        [t[0] * scale, t[1] * scale, t[2] * scale]
    }

    #[test]
    fn hdr_work_space_preserves_shadow_and_midtone_response() {
        let shadow = hlsl_to_work_hdr_and_max([1e-5; 3])[0];
        assert!((9.4e-4..9.6e-4).contains(&shadow));
        assert_eq!(hlsl_to_work_hdr_and_max([1.0; 3])[0], 0.25);
    }

    #[test]
    fn hdr_roundtrip_preserves_shadows_midtones_and_fp16_highlights() {
        for peak in [0.0, 1e-5, 1e-4, 0.18, 1.0, 10.0, 65000.0, 65504.0] {
            for rgb in [[peak; 3], [peak, peak * 0.5, peak * 0.125]] {
                let [r, g, b, max_linear] = hlsl_to_work_hdr_and_max(rgb);
                assert!((0.0..=1.0).contains(&r));
                let restored = hlsl_from_work_hdr([r, g, b], max_linear);
                for (actual, expected) in restored.into_iter().zip(rgb) {
                    assert!(actual.is_finite() && (0.0..=65504.0).contains(&actual));
                    // Near black, adding 1.0 before log2 rounds to the precision of 1.0.
                    let tolerance = f32::EPSILON.max(1e-5 * expected);
                    assert!((actual - expected).abs() <= tolerance, "{rgb:?} -> {restored:?}");
                }
                if peak == 65000.0 {
                    assert!(restored[0] >= 64900.0);
                } else if peak == 65504.0 {
                    assert!(restored[0] >= 65000.0);
                }
            }
        }
    }

    #[test]
    fn hdr_spikes_stay_within_local_and_fp16_bounds() {
        let bad = hlsl_to_work_hdr_and_max([f32::NAN, -1.0, f32::NEG_INFINITY]);
        assert_eq!(bad, [0.0; 4]);
        assert_eq!(hlsl_from_work_hdr([2.0, -1.0, 1.0], 1.0), [1.5, 0.0, 0.75]);
        assert_eq!(hlsl_from_work_hdr([1.0; 3], 65504.0), [65504.0; 3]);
    }

    #[test]
    fn hdr_preserves_all_positive_half_float_levels() {
        for bits in 1u32..0x7c00 {
            let exp = (bits >> 10) as i32;
            let peak = if exp == 0 { bits as f32 * 2f32.powi(-24) }
                else { (1.0 + (bits & 1023) as f32 / 1024.0) * 2f32.powi(exp - 15) };
            let [r, g, b, max_lin] = hlsl_to_work_hdr_and_max([peak, peak * 0.5, peak * 0.25]);
            let out = hlsl_from_work_hdr([r, g, b], max_lin);
            for (value, wanted) in out.into_iter().zip([peak, peak * 0.5, peak * 0.25]) {
                assert!((value - wanted).abs() <= wanted * 0.00005, "{bits:x} {value} {wanted}");
            }
        }
    }

    fn hlsl_rcas(b: [f32; 3], d: [f32; 3], e: [f32; 3], f: [f32; 3], h: [f32; 3], s: f32) -> [f32; 3] {
        let luma = |c: [f32; 3]| 0.25 * c[0] + 0.5 * c[1] + 0.25 * c[2];
        let (bl, dl, el, fl, hl) = (luma(b), luma(d), luma(e), luma(f), luma(h));
        let mut nz = 0.25 * (bl + dl + fl + hl) - el;
        let max_l = bl.max(dl).max(fl.max(hl)).max(el);
        let min_l = bl.min(dl).min(fl.min(hl)).min(el);
        nz = (nz.abs() * (1.0 / (max_l - min_l).max(1e-5))).clamp(0.0, 1.0);
        nz = -0.5 * nz + 1.0;

        let mut lobe_rgb = [0.0f32; 3];
        for ch in 0..3 {
            let mn4 = b[ch].min(d[ch]).min(f[ch].min(h[ch]));
            let mx4 = b[ch].max(d[ch]).max(f[ch].max(h[ch]));
            let hit_min = mn4.min(e[ch]) * (1.0 / (4.0 * mx4).max(1e-5));
            let hit_max = (1.0 - mx4.max(e[ch])) * (1.0 / (4.0 * mn4 - 4.0).min(-1e-5));
            lobe_rgb[ch] = (-hit_min).max(hit_max);
        }
        let lobe = (-0.1875f32).max(hlsl_max3(lobe_rgb).min(0.0)) * s * nz;
        let inv = 1.0 / (4.0 * lobe + 1.0);
        [
            (lobe * (b[0] + d[0] + f[0] + h[0]) + e[0]) * inv,
            (lobe * (b[1] + d[1] + f[1] + h[1]) + e[1]) * inv,
            (lobe * (b[2] + d[2] + f[2] + h[2]) + e[2]) * inv,
        ]
    }

    fn make_hdr_pattern(tex_w: usize, tex_h: usize, seed: u32) -> Vec<[f32; 4]> {
        let mut s = seed.wrapping_mul(0x9E37_79B9) ^ 0xA5A5_5A5A;
        let mut next = || {
            s ^= s << 13;
            s ^= s >> 17;
            s ^= s << 5;
            s
        };
        let special = [
            -3.5f32,
            -0.0,
            0.0,
            f32::NAN,
            f32::INFINITY,
            f32::NEG_INFINITY,
            5e-7,
            1e-6,
            1.0001e-6,
            0.05,
            0.18,
            0.75,
            1.0,
            12.5,
            1000.0,
            65000.0,
            90000.0,
        ];
        let mut pixels = Vec::with_capacity(tex_w * tex_h);
        for y in 0..tex_h {
            for x in 0..tex_w {
                let idx = y * tex_w + x;
                let rgb = if idx < special.len() {
                    let v = special[idx];
                    [v, special[(idx + 5) % special.len()], special[(idx + 11) % special.len()]]
                } else if (x ^ y) & 1 == 0 && (x + y) % 5 == 0 {
                    // High-contrast 1px specular impulse to exercise RCAS denoise and peak clamp.
                    [250.0, 0.02, 12.0]
                } else {
                    let mut c = [0.0f32; 3];
                    for ch in &mut c {
                        let u = (next() & 0xFFFF) as f32 / 65535.0;
                        *ch = (u * u * u) * 64.0;
                    }
                    c
                };
                let alpha = ((next() & 0xFF) as f32 / 255.0) * 2.0 - 0.5;
                pixels.push([rgb[0], rgb[1], rgb[2], alpha]);
            }
        }
        pixels
    }

    #[test]
    fn tiled_hdr_rcas_matches_direct_reference_bit_for_bit_including_odd_edges_and_sync() {
        let sentinel = [0.75f32, 0.25, 0.5, 0.125];
        let cases = [
            (1usize, 1usize, 1usize, 1usize),
            (7, 5, 7, 5),
            (8, 8, 8, 8),
            (9, 7, 9, 7),
            (1, 11, 1, 11),
            (11, 1, 11, 1),
            (13, 17, 13, 17),
            (24, 24, 13, 11), // sub-extent: exercises clamping at (width-1, height-1) and untouched dst border
        ];

        for (case_i, &(tex_w, tex_h, width, height)) in cases.iter().enumerate() {
            let src = make_hdr_pattern(tex_w, tex_h, (case_i as u32) + 1);
            let load_clamped = |px: i32, py: i32| -> [f32; 4] {
                let qx = px.clamp(0, (width as i32 - 1).max(0)) as usize;
                let qy = py.clamp(0, (height as i32 - 1).max(0)) as usize;
                src[qy * tex_w + qx]
            };

            for &strength in &[-0.5f32, 0.0, 0.25, 0.5, 1.0, 1.5] {
                let s = strength.clamp(0.0, 1.0);

                // Direct 5-tap reference pass.
                let mut dst_ref = vec![sentinel; tex_w * tex_h];
                for y in 0..height {
                    for x in 0..width {
                        let (ix, iy) = (x as i32, y as i32);
                        let center = load_clamped(ix, iy);
                        let b_lin = hlsl_sanitize([load_clamped(ix, iy - 1)[0], load_clamped(ix, iy - 1)[1], load_clamped(ix, iy - 1)[2]]);
                        let d_lin = hlsl_sanitize([load_clamped(ix - 1, iy)[0], load_clamped(ix - 1, iy)[1], load_clamped(ix - 1, iy)[2]]);
                        let e_lin = hlsl_sanitize([center[0], center[1], center[2]]);
                        let f_lin = hlsl_sanitize([load_clamped(ix + 1, iy)[0], load_clamped(ix + 1, iy)[1], load_clamped(ix + 1, iy)[2]]);
                        let h_lin = hlsl_sanitize([load_clamped(ix, iy + 1)[0], load_clamped(ix, iy + 1)[1], load_clamped(ix, iy + 1)[2]]);

                        let b = hlsl_to_work_hdr_and_max(b_lin);
                        let d = hlsl_to_work_hdr_and_max(d_lin);
                        let e = hlsl_to_work_hdr_and_max(e_lin);
                        let f = hlsl_to_work_hdr_and_max(f_lin);
                        let h = hlsl_to_work_hdr_and_max(h_lin);

                        let max_lin = hlsl_max3(b_lin)
                            .max(hlsl_max3(d_lin))
                            .max(hlsl_max3(f_lin).max(hlsl_max3(h_lin)))
                            .max(hlsl_max3(e_lin));
                        let out = hlsl_rcas(
                            [b[0], b[1], b[2]],
                            [d[0], d[1], d[2]],
                            [e[0], e[1], e[2]],
                            [f[0], f[1], f[2]],
                            [h[0], h[1], h[2]],
                            s,
                        );
                        let lin = hlsl_from_work_hdr(out, max_lin);
                        dst_ref[y * tex_w + x] = [lin[0], lin[1], lin[2], center[3]];
                    }
                }

                // Tiled 8x8 workgroup + 10x10 groupshared simulation matching the HLSL shader.
                let mut dst_tiled = vec![sentinel; tex_w * tex_h];
                let groups_x = width.div_ceil(GROUP_DIM as usize);
                let groups_y = height.div_ceil(GROUP_DIM as usize);
                for gy in 0..groups_y {
                    for gx in 0..groups_x {
                        let mut tile: [[Option<[f32; 4]>; 10]; 10] = [[None; 10]; 10];
                        let mut writes = [[0u32; 10]; 10];
                        let mut centers = [[0.0f32; 4]; 64];
                        let mut e_taps = [[0.0f32; 4]; 64];
                        let mut synced_threads = 0u32;
                        let origin_x = (gx * 8) as i32;
                        let origin_y = (gy * 8) as i32;

                        // Phase 1: all 64 threads load interior + warp 0 loads 32 halo cells.
                        for gtid_y in 0..8usize {
                            for gtid_x in 0..8usize {
                                let gi = gtid_y * 8 + gtid_x;
                                let center = load_clamped(origin_x + gtid_x as i32, origin_y + gtid_y as i32);
                                let e_tap = hlsl_to_work_hdr_and_max([center[0], center[1], center[2]]);
                                centers[gi] = center;
                                e_taps[gi] = e_tap;
                                tile[gtid_y + 1][gtid_x + 1] = Some(e_tap);
                                writes[gtid_y + 1][gtid_x + 1] += 1;

                                if gi < 32 {
                                    let is_vertical = (gi >> 4) & 1;
                                    let is_far = (gi >> 3) & 1;
                                    let lane = gi & 7;
                                    let side = is_far * 9;
                                    let (tx, ty) = if is_vertical != 0 { (side, lane + 1) } else { (lane + 1, side) };
                                    let halo = load_clamped(origin_x + tx as i32 - 1, origin_y + ty as i32 - 1);
                                    tile[ty][tx] = Some(hlsl_to_work_hdr_and_max([halo[0], halo[1], halo[2]]));
                                    writes[ty][tx] += 1;
                                }
                                synced_threads += 1;
                            }
                        }

                        // Barrier invariants: full 64-thread participation, zero races, 96 cells filled.
                        assert_eq!(synced_threads, 64, "all 64 threads must reach GroupMemoryBarrierWithGroupSync");
                        for ty in 0..10usize {
                            for tx in 0..10usize {
                                let is_corner = (tx == 0 || tx == 9) && (ty == 0 || ty == 9);
                                assert_eq!(
                                    writes[ty][tx],
                                    u32::from(!is_corner),
                                    "tile[{ty}][{tx}] write count mismatch"
                                );
                            }
                        }

                        // Phase 2: only in-bounds threads filter and store to g_dst.
                        for gtid_y in 0..8usize {
                            for gtid_x in 0..8usize {
                                let tid_x = gx * 8 + gtid_x;
                                let tid_y = gy * 8 + gtid_y;
                                if tid_x >= width || tid_y >= height {
                                    continue;
                                }
                                let gi = gtid_y * 8 + gtid_x;
                                let b_tap = tile[gtid_y][gtid_x + 1].expect("top neighbor written before sync");
                                let d_tap = tile[gtid_y + 1][gtid_x].expect("left neighbor written before sync");
                                let e_tap = e_taps[gi];
                                let f_tap = tile[gtid_y + 1][gtid_x + 2].expect("right neighbor written before sync");
                                let h_tap = tile[gtid_y + 2][gtid_x + 1].expect("bottom neighbor written before sync");

                                let max_lin = b_tap[3]
                                    .max(d_tap[3])
                                    .max(f_tap[3].max(h_tap[3]))
                                    .max(e_tap[3]);
                                let out = hlsl_rcas(
                                    [b_tap[0], b_tap[1], b_tap[2]],
                                    [d_tap[0], d_tap[1], d_tap[2]],
                                    [e_tap[0], e_tap[1], e_tap[2]],
                                    [f_tap[0], f_tap[1], f_tap[2]],
                                    [h_tap[0], h_tap[1], h_tap[2]],
                                    s,
                                );
                                let lin = hlsl_from_work_hdr(out, max_lin);
                                dst_tiled[tid_y * tex_w + tid_x] = [lin[0], lin[1], lin[2], centers[gi][3]];
                            }
                        }
                    }
                }

                for y in 0..tex_h {
                    for x in 0..tex_w {
                        let idx = y * tex_w + x;
                        assert_eq!(
                            dst_tiled[idx].map(f32::to_bits),
                            dst_ref[idx].map(f32::to_bits),
                            "mismatch at ({x},{y}) for tex={tex_w}x{tex_h} extent={width}x{height} strength={strength}"
                        );
                        if x >= width || y >= height {
                            assert_eq!(
                                dst_tiled[idx].map(f32::to_bits),
                                sentinel.map(f32::to_bits),
                                "out-of-extent pixel ({x},{y}) modified for tex={tex_w}x{tex_h} extent={width}x{height}"
                            );
                        }
                    }
                }
            }
        }
    }

    #[test]
    #[ignore = "requires a D3D12 device"]
    fn gpu_tiled_hdr_rcas_matches_default_byte_for_byte() {
        use windows::Win32::Foundation::CloseHandle;
        use windows::Win32::System::Threading::{CreateEventW, INFINITE, WaitForSingleObject};

        fn make_resource(
            device: &ID3D12Device,
            heap_type: D3D12_HEAP_TYPE,
            desc: &D3D12_RESOURCE_DESC,
            state: D3D12_RESOURCE_STATES,
        ) -> ID3D12Resource {
            let heap = D3D12_HEAP_PROPERTIES { Type: heap_type, ..Default::default() };
            let mut out = None;
            // SAFETY: valid heap and resource descriptions; `out` receives the created COM pointer.
            unsafe {
                device.CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, desc, state, None, &mut out)
            }
            .expect("committed resource");
            out.expect("created resource")
        }

        fn make_buffer(
            device: &ID3D12Device,
            heap_type: D3D12_HEAP_TYPE,
            size: u64,
            state: D3D12_RESOURCE_STATES,
        ) -> ID3D12Resource {
            let desc = D3D12_RESOURCE_DESC {
                Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                Width: size.max(256),
                Height: 1,
                DepthOrArraySize: 1,
                MipLevels: 1,
                SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
                Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                ..Default::default()
            };
            make_resource(device, heap_type, &desc, state)
        }

        fn copy_loc(
            resource: &ID3D12Resource,
            footprint: Option<D3D12_PLACED_SUBRESOURCE_FOOTPRINT>,
        ) -> D3D12_TEXTURE_COPY_LOCATION {
            let (kind, location) = match footprint {
                Some(fp) => (
                    D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                    D3D12_TEXTURE_COPY_LOCATION_0 { PlacedFootprint: fp },
                ),
                None => (
                    D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                    D3D12_TEXTURE_COPY_LOCATION_0 { SubresourceIndex: 0 },
                ),
            };
            D3D12_TEXTURE_COPY_LOCATION {
                // SAFETY: borrows the live COM resource through command recording.
                pResource: unsafe { std::mem::transmute_copy(resource) },
                Type: kind,
                Anonymous: location,
            }
        }

        fn fill_rows(format: DXGI_FORMAT, tex_w: usize, tex_h: usize, row_pitch: usize, seed: u32) -> (Vec<u8>, Vec<u8>) {
            let total = row_pitch * tex_h;
            let mut src = vec![0u8; total];
            let mut sentinel = vec![0u8; total];
            match format {
                DXGI_FORMAT_R32G32B32A32_FLOAT => {
                    let pixels = make_hdr_pattern(tex_w, tex_h, seed);
                    let sent_px = [0.75f32, 0.25, 0.5, 0.125];
                    for y in 0..tex_h {
                        for x in 0..tex_w {
                            let off = y * row_pitch + x * 16;
                            for (c, v) in pixels[y * tex_w + x].iter().enumerate() {
                                src[off + c * 4..off + c * 4 + 4].copy_from_slice(&v.to_le_bytes());
                            }
                            for (c, v) in sent_px.iter().enumerate() {
                                sentinel[off + c * 4..off + c * 4 + 4].copy_from_slice(&v.to_le_bytes());
                            }
                        }
                    }
                }
                DXGI_FORMAT_R16G16B16A16_FLOAT => {
                    let special_f16: [u16; 12] = [
                        0x0000, // +0.0
                        0x8000, // -0.0
                        0xBC00, // -1.0
                        0x0001, // smallest subnormal
                        0x3400, // 0.25
                        0x3C00, // 1.0
                        0x4900, // 10.0
                        0x63D0, // 1000.0
                        0x7BFF, // 65504.0
                        0x7C00, // +Inf
                        0xFC00, // -Inf
                        0x7E00, // NaN
                    ];
                    let finite_alpha: [u16; 4] = [0x0000, 0x3800, 0x3C00, 0x4000];
                    let mut s = seed.wrapping_mul(0x9E37_79B9) ^ 0x517C_C1B7;
                    let mut next = || {
                        s ^= s << 13;
                        s ^= s >> 17;
                        s ^= s << 5;
                        s
                    };
                    let sent_px: [u16; 4] = [0x3A00, 0x3400, 0x3800, 0x3C00];
                    for y in 0..tex_h {
                        for x in 0..tex_w {
                            let idx = y * tex_w + x;
                            let off = y * row_pitch + x * 8;
                            let px = if idx < special_f16.len() {
                                [
                                    special_f16[idx],
                                    special_f16[(idx + 3) % special_f16.len()],
                                    special_f16[(idx + 7) % special_f16.len()],
                                    finite_alpha[idx % finite_alpha.len()],
                                ]
                            } else {
                                // Biased positive finite half-floats (exponent 0..29).
                                let mut h = [0u16; 4];
                                for ch in 0..3 {
                                    let r = next();
                                    let exp = (r % 30) as u16;
                                    let mant = ((r >> 8) & 0x03FF) as u16;
                                    h[ch] = (exp << 10) | mant;
                                }
                                h[3] = finite_alpha[(next() as usize) % finite_alpha.len()];
                                h
                            };
                            for (c, v) in px.iter().enumerate() {
                                src[off + c * 2..off + c * 2 + 2].copy_from_slice(&v.to_le_bytes());
                            }
                            for (c, v) in sent_px.iter().enumerate() {
                                sentinel[off + c * 2..off + c * 2 + 2].copy_from_slice(&v.to_le_bytes());
                            }
                        }
                    }
                }
                DXGI_FORMAT_R11G11B10_FLOAT => {
                    let mut s = seed.wrapping_mul(0x9E37_79B9) ^ 0x243F_6A88;
                    let mut next = || {
                        s ^= s << 13;
                        s ^= s >> 17;
                        s ^= s << 5;
                        s
                    };
                    let sent_word: u32 = (14 << 6) | ((14 << 6) << 11) | ((14 << 5) << 22);
                    for y in 0..tex_h {
                        for x in 0..tex_w {
                            let off = y * row_pitch + x * 4;
                            let r_bits = ((next() % 31) << 6) | (next() & 0x3F);
                            let g_bits = ((next() % 31) << 6) | (next() & 0x3F);
                            let b_bits = ((next() % 31) << 5) | (next() & 0x1F);
                            let word = r_bits | (g_bits << 11) | (b_bits << 22);
                            src[off..off + 4].copy_from_slice(&word.to_le_bytes());
                            sentinel[off..off + 4].copy_from_slice(&sent_word.to_le_bytes());
                        }
                    }
                }
                DXGI_FORMAT_R8G8B8A8_UNORM => {
                    let mut s = seed.wrapping_mul(0x9E37_79B9) ^ 0x1337_BEEF;
                    let mut next = || {
                        s ^= s << 13;
                        s ^= s >> 17;
                        s ^= s << 5;
                        s
                    };
                    for y in 0..tex_h {
                        for x in 0..tex_w {
                            let off = y * row_pitch + x * 4;
                            src[off..off + 4].copy_from_slice(&next().to_le_bytes());
                            sentinel[off..off + 4].copy_from_slice(&[0xC0, 0x40, 0x80, 0xFF]);
                        }
                    }
                }
                other => panic!("unsupported test format {}", other.0),
            }
            (src, sentinel)
        }

        // SAFETY: all D3D12 COM objects, buffers, and descriptors live until the GPU fence completes.
        unsafe {
            // The host enables the debug layer before creating its device.
            // Enabling it here would invalidate devices used by other tests.
            let device: ID3D12Device = crate::host::host().expect("D3D12 host").device.cast().unwrap();
            let messages: Option<ID3D12InfoQueue> = device.cast().ok();
            let mut first = messages.as_ref().map_or(0, |q| q.GetNumStoredMessages());

            let pass = Pass::new(&device).expect("sharpen pass");
            let pso_hdr_ref = pass.make_with(&device, Mode::Rcas, true, false).expect("default HDR RCAS PSO");
            let pso_hdr_tiled = pass.make_with(&device, Mode::Rcas, true, true).expect("tiled HDR RCAS PSO");
            let pso_sdr_ref = pass.make_with(&device, Mode::Rcas, false, false).expect("default SDR RCAS PSO");
            let pso_sdr_opt = pass.make_with(&device, Mode::Rcas, false, true).expect("opt-in SDR RCAS PSO");

            let queue: ID3D12CommandQueue = device
                .CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
                    Type: D3D12_COMMAND_LIST_TYPE_DIRECT,
                    ..Default::default()
                })
                .expect("command queue");
            let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE).expect("fence");
            let event = CreateEventW(None, false, false, None).expect("fence event");
            let mut fence_value = 0u64;
            use detail_tests::{CHART, HIT, FABRIC};
            let compile = |hlsl: &str| {
                let code = crate::host::compile(hlsl, windows::core::s!("main"), windows::core::s!("cs_5_1")).unwrap();
                pass.pipeline_from_code(&device, &code).unwrap()
            };
            let hit_pass = compile(&detail_tests::hit_source(include_str!("rr/convert.rs")));
            let same_hit = std::env::var_os("TEA_EQUIVALENT_RR")
                .map(|path| compile(&detail_tests::hit_source(&std::fs::read_to_string(path).unwrap())));
            let hit_ref = std::env::var_os("TEA_REFERENCE_RR")
                .map(|path| compile(&detail_tests::hit_source(&std::fs::read_to_string(path).unwrap())));
            let previous_native = std::env::var_os("TEA_PREVIOUS_NATIVE_HDR");
            let scaled_exact = std::env::var_os("TEA_EXACT_SCALED").is_some();
            let exact = scaled_exact || std::env::var_os("TEA_EXACT_HDR").is_some();
            let noise = std::env::var_os("TEA_NOISE_HDR").is_some();
            let strands = std::env::var_os("TEA_STRAND_HDR").is_some();
            let shadows = strands || std::env::var_os("TEA_SHADOW_HDR").is_some();
            if exact || shadows {
                assert!(previous_native.is_some() && std::env::var_os("TEA_TEST_NATIVE_HDR").is_some());
                assert!(!(exact && shadows));
            }
            let reference = if let Some(path) = previous_native.as_ref() {
                let old = std::fs::read(path).expect("previous native detail bytecode");
                Some(pass.pipeline_from_code(&device, &old).expect("previous native PSO"))
            } else {
                detail_tests::comparison().as_deref().map(compile)
            };
            // A separately compiled candidate can be compared on the same
            // queue with the previous tiled shader without changing user data.
            let candidate = std::env::var_os("TEA_TEST_NATIVE_HDR").map(|path| {
                let code = if path == "embedded" {
                    assert!(!NATIVE_HDR.is_empty());
                    let test_mode = std::env::var("TEA_NOISE_MODE").ok().and_then(|v|v.parse().ok()).unwrap_or(0);
                    let (native, scaled) = kernels(test_mode);
                    if shadows || scaled_exact { scaled.to_vec() } else { native.to_vec() }
                } else {
                    std::fs::read(path).expect("native HDR test bytecode")
                };
                pass.pipeline_from_code(&device, &code).expect("native HDR test PSO")
            });
            let measured = candidate.as_ref().unwrap_or(&pso_hdr_ref);
            const BENCH: (u32, u32) = (2560, 1440);
            let timing = std::env::var_os("TEA_BENCH_HDR").is_some();
            let mut query: Option<ID3D12QueryHeap> = None;
            const SAMPLES: u32 = 96;
            if timing {
                device.CreateQueryHeap(
                    &D3D12_QUERY_HEAP_DESC { Type: D3D12_QUERY_HEAP_TYPE_TIMESTAMP, Count: SAMPLES * 2, NodeMask: 0 },
                    &mut query,
                ).unwrap();
            }
            let stamps = timing.then(|| make_buffer(&device, D3D12_HEAP_TYPE_READBACK,
                u64::from(SAMPLES) * 16, D3D12_RESOURCE_STATE_COPY_DEST));

            struct Case {
                format: DXGI_FORMAT,
                bpp: usize,
                hdr: bool,
                tex_w: u32,
                tex_h: u32,
                width: u32,
                height: u32,
                strength: f32,
            }

            // 256 by 124 uniform 3x3 patches, one for each nonnegative finite
            // half-float. Their centers see a flat neighborhood at normal strength.
            const RAMP: (u32, u32) = (256 * 3, 124 * 3);
            let cases = [
                Case { format: DXGI_FORMAT_R16G16B16A16_FLOAT, bpp: 8, hdr: true, tex_w: BENCH.0, tex_h: BENCH.1, width: BENCH.0, height: BENCH.1, strength: 0.1 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: HIT.0, tex_h: HIT.1, width: HIT.0, height: HIT.1, strength: 0.1 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: CHART.0, tex_h: CHART.1, width: CHART.0, height: CHART.1, strength: 0.1 },
                // Full 32-bit float parity across odd edges, 1x1, sub-extent clamping, and strength bounds.
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 1, tex_h: 1, width: 1, height: 1, strength: 0.75 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 7, tex_h: 5, width: 7, height: 5, strength: 0.5 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 8, tex_h: 8, width: 8, height: 8, strength: 1.0 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 9, tex_h: 7, width: 9, height: 7, strength: 0.35 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 13, tex_h: 19, width: 13, height: 19, strength: 0.8 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 65, tex_h: 33, width: 65, height: 33, strength: 0.6 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 24, tex_h: 24, width: 13, height: 11, strength: 0.75 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 17, tex_h: 13, width: 17, height: 13, strength: 0.0 },
                Case { format: DXGI_FORMAT_R32G32B32A32_FLOAT, bpp: 16, hdr: true, tex_w: 17, tex_h: 13, width: 17, height: 13, strength: 1.5 },
                // Primary runtime HDR output format (R16G16B16A16_FLOAT).
                Case { format: DXGI_FORMAT_R16G16B16A16_FLOAT, bpp: 8, hdr: true, tex_w: FABRIC.0, tex_h: FABRIC.1, width: FABRIC.0, height: FABRIC.1, strength: 0.1 },
                Case { format: DXGI_FORMAT_R16G16B16A16_FLOAT, bpp: 8, hdr: true, tex_w: RAMP.0, tex_h: RAMP.1, width: RAMP.0, height: RAMP.1, strength: 0.1 },
                Case { format: DXGI_FORMAT_R16G16B16A16_FLOAT, bpp: 8, hdr: true, tex_w: 1, tex_h: 1, width: 1, height: 1, strength: 0.75 },
                Case { format: DXGI_FORMAT_R16G16B16A16_FLOAT, bpp: 8, hdr: true, tex_w: 9, tex_h: 7, width: 9, height: 7, strength: 0.5 },
                Case { format: DXGI_FORMAT_R16G16B16A16_FLOAT, bpp: 8, hdr: true, tex_w: 24, tex_h: 24, width: 13, height: 11, strength: 0.85 },
                Case { format: DXGI_FORMAT_R16G16B16A16_FLOAT, bpp: 8, hdr: true, tex_w: 65, tex_h: 33, width: 65, height: 33, strength: 1.0 },
                // Packed HDR format (R11G11B10_FLOAT).
                Case { format: DXGI_FORMAT_R11G11B10_FLOAT, bpp: 4, hdr: true, tex_w: 24, tex_h: 24, width: 15, height: 9, strength: 0.9 },
                // SDR RCAS parity when tile opt-in is requested.
                Case { format: DXGI_FORMAT_R8G8B8A8_UNORM, bpp: 4, hdr: false, tex_w: 24, tex_h: 24, width: 13, height: 11, strength: 0.65 },
            ];

            let mut ran_hdr_f32 = false;
            let mut ran_hdr_f16 = false;

            for (case_i, c) in cases.iter().enumerate() {
                if c.tex_w == BENCH.0 && !timing { continue; }
                if !usable(&device, c.format) {
                    continue;
                }
                if c.format == DXGI_FORMAT_R32G32B32A32_FLOAT {
                    ran_hdr_f32 = true;
                }
                if c.format == DXGI_FORMAT_R16G16B16A16_FLOAT {
                    ran_hdr_f16 = true;
                }

                let tex_desc = D3D12_RESOURCE_DESC {
                    Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
                    Width: u64::from(c.tex_w),
                    Height: c.tex_h,
                    DepthOrArraySize: 1,
                    MipLevels: 1,
                    Format: c.format,
                    SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
                    Layout: D3D12_TEXTURE_LAYOUT_UNKNOWN,
                    Flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
                    ..Default::default()
                };
                let mut footprint = D3D12_PLACED_SUBRESOURCE_FOOTPRINT::default();
                let mut total_bytes = 0u64;
                device.GetCopyableFootprints(&tex_desc, 0, 1, 0, Some(&mut footprint), None, None, Some(&mut total_bytes));
                let row_pitch = footprint.Footprint.RowPitch as usize;
                let row_bytes = c.tex_w as usize * c.bpp;
                let buf_bytes = (row_pitch * c.tex_h as usize).max(total_bytes as usize);

                let (mut src_bytes, sentinel_bytes) = fill_rows(c.format, c.tex_w as usize, c.tex_h as usize, row_pitch, (case_i as u32) + 1);
                let size = (c.tex_w, c.tex_h);
                if matches!(size, HIT | CHART) {
                    detail_tests::fill(size, &mut src_bytes, row_pitch);
                }
                if noise && size == CHART { detail_tests::noise_data(&mut src_bytes,row_pitch); }
                if shadows && size == CHART {
                    if strands { detail_tests::strand_data(&mut src_bytes, row_pitch); } else { detail_tests::fence_data(&mut src_bytes, row_pitch); }
                }
                if size == FABRIC { detail_tests::fabric_data(&mut src_bytes, row_pitch); }
                if size == BENCH {
                    let mut tile = vec![0u8; FABRIC.0 as usize * FABRIC.1 as usize * 8];
                    detail_tests::fabric_data(&mut tile, FABRIC.0 as usize * 8);
                    for y in 0..c.tex_h as usize {
                        let start = (y % FABRIC.1 as usize) * FABRIC.0 as usize * 8;
                        for row in src_bytes[y*row_pitch..y*row_pitch+row_bytes].chunks_mut(FABRIC.0 as usize * 8) {
                            row.copy_from_slice(&tile[start..start+row.len()]);
                        }
                    }
                }
                if size == RAMP {
                    for y in 0..c.tex_h as usize {
                        for x in 0..c.tex_w as usize {
                            let at = y * row_pitch + x * 8;
                            let value = (y / 3 * 256 + x / 3) as u16;
                            for (i, channel) in [value, value, value, 0x3800].into_iter().enumerate() {
                                src_bytes[at + i * 2..at + i * 2 + 2].copy_from_slice(&channel.to_le_bytes());
                            }
                        }
                    }
                }

                let src_tex = make_resource(&device, D3D12_HEAP_TYPE_DEFAULT, &tex_desc, D3D12_RESOURCE_STATE_COPY_DEST);
                let dst_ref = make_resource(&device, D3D12_HEAP_TYPE_DEFAULT, &tex_desc, D3D12_RESOURCE_STATE_COPY_DEST);
                let dst_tiled = make_resource(&device, D3D12_HEAP_TYPE_DEFAULT, &tex_desc, D3D12_RESOURCE_STATE_COPY_DEST);
                let upload_src = make_buffer(&device, D3D12_HEAP_TYPE_UPLOAD, buf_bytes as u64, D3D12_RESOURCE_STATE_GENERIC_READ);
                let upload_sent = make_buffer(&device, D3D12_HEAP_TYPE_UPLOAD, buf_bytes as u64, D3D12_RESOURCE_STATE_GENERIC_READ);
                let readback_ref = make_buffer(&device, D3D12_HEAP_TYPE_READBACK, buf_bytes as u64, D3D12_RESOURCE_STATE_COPY_DEST);
                let readback_tiled = make_buffer(&device, D3D12_HEAP_TYPE_READBACK, buf_bytes as u64, D3D12_RESOURCE_STATE_COPY_DEST);

                let mut ptr = std::ptr::null_mut();
                upload_src.Map(0, None, Some(&mut ptr)).expect("map src upload");
                std::ptr::copy_nonoverlapping(src_bytes.as_ptr(), ptr.cast::<u8>(), src_bytes.len());
                upload_src.Unmap(0, None);

                let mut ptr = std::ptr::null_mut();
                upload_sent.Map(0, None, Some(&mut ptr)).expect("map sentinel upload");
                std::ptr::copy_nonoverlapping(sentinel_bytes.as_ptr(), ptr.cast::<u8>(), sentinel_bytes.len());
                upload_sent.Unmap(0, None);

                let cpu = |slot: u32| D3D12_CPU_DESCRIPTOR_HANDLE { ptr: pass.cpu + (slot * pass.step) as usize };
                let gpu = |slot: u32| D3D12_GPU_DESCRIPTOR_HANDLE { ptr: pass.gpu + u64::from(slot * pass.step) };
                let srv_desc = D3D12_SHADER_RESOURCE_VIEW_DESC {
                    Format: c.format,
                    ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
                    Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                    Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                        Texture2D: D3D12_TEX2D_SRV { MostDetailedMip: 0, MipLevels: 1, ..Default::default() },
                    },
                };
                let uav_desc = D3D12_UNORDERED_ACCESS_VIEW_DESC {
                    Format: c.format,
                    ViewDimension: D3D12_UAV_DIMENSION_TEXTURE2D,
                    Anonymous: D3D12_UNORDERED_ACCESS_VIEW_DESC_0 {
                        Texture2D: D3D12_TEX2D_UAV { MipSlice: 0, PlaneSlice: 0 },
                    },
                };
                device.CreateShaderResourceView(&src_tex, Some(&srv_desc), cpu(0));
                device.CreateUnorderedAccessView(&dst_ref, None::<&ID3D12Resource>, Some(&uav_desc), cpu(1));
                device.CreateShaderResourceView(&src_tex, Some(&srv_desc), cpu(2));
                device.CreateUnorderedAccessView(&dst_tiled, None::<&ID3D12Resource>, Some(&uav_desc), cpu(3));

                let alloc: ID3D12CommandAllocator = device
                    .CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT)
                    .expect("command allocator");
                let list: ID3D12GraphicsCommandList = device
                    .CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, &alloc, None)
                    .expect("command list");

                list.CopyTextureRegion(&copy_loc(&src_tex, None), 0, 0, 0, &copy_loc(&upload_src, Some(footprint)), None);
                list.CopyTextureRegion(&copy_loc(&dst_ref, None), 0, 0, 0, &copy_loc(&upload_sent, Some(footprint)), None);
                list.CopyTextureRegion(&copy_loc(&dst_tiled, None), 0, 0, 0, &copy_loc(&upload_sent, Some(footprint)), None);
                list.ResourceBarrier(&[
                    crate::host::transition(&src_tex, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE),
                    crate::host::transition(&dst_ref, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_UNORDERED_ACCESS),
                    crate::host::transition(&dst_tiled, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_UNORDERED_ACCESS),
                ]);

                let test_mode = std::env::var("TEA_NOISE_MODE").ok().and_then(|v|v.parse::<u32>().ok()).unwrap_or(0);
                let params = Params { width: c.width, height: c.height, strength: c.strength, _pad: test_mode };
                let (pso_a, pso_b) = match size {
                    HIT => (&hit_pass, hit_ref.as_ref().or(same_hit.as_ref()).unwrap_or(&hit_pass)),
                    CHART | FABRIC => (measured, reference.as_ref().unwrap_or(&pso_hdr_tiled)),
                    _ if c.hdr && exact => (measured, reference.as_ref().unwrap()),
                    _ if c.hdr && candidate.is_some() && size != BENCH => (measured, measured),
                    BENCH => (measured, reference.as_ref().unwrap_or(&pso_hdr_tiled)),
                    _ if c.hdr => (&pso_hdr_ref, &pso_hdr_tiled),
                    _ => (&pso_sdr_ref, &pso_sdr_opt),
                };
                list.SetDescriptorHeaps(&[Some(pass.views.clone())]);
                list.SetComputeRootSignature(&pass.root);
                list.SetComputeRoot32BitConstants(0, CONSTANTS, (&raw const params).cast(), 0);

                // Both native DXIL files use 16x16, including an external baseline.
                // Dispatching the old shader at 8x8 launched four times as many groups.
                let dispatch = |pso: &ID3D12PipelineState| {
                    let native = (candidate.is_some() && std::ptr::eq(pso, measured))
                        || (previous_native.is_some() && reference.as_ref().is_some_and(|r| std::ptr::eq(pso,r)));
                    let dim = if native { NATIVE_DIM } else { GROUP_DIM };
                    list.Dispatch(c.width.div_ceil(dim), c.height.div_ceil(dim), 1);
                };
                if size == BENCH {
                    let heap = query.as_ref().unwrap();
                    // Alternate ABBA pairs. Discard the first 16 dispatches.
                    for index in 0..SAMPLES {
                        let a = matches!(index % 4, 0 | 3);
                        list.SetPipelineState(if a {pso_a} else {pso_b});
                        list.SetComputeRootDescriptorTable(1, gpu(if a {0} else {2}));
                        list.EndQuery(heap, D3D12_QUERY_TYPE_TIMESTAMP, index*2);
                        dispatch(if a {pso_a} else {pso_b});
                        list.ResourceBarrier(&[crate::host::uav_barrier_for(if a {&dst_ref} else {&dst_tiled})]);
                        list.EndQuery(heap, D3D12_QUERY_TYPE_TIMESTAMP, index*2+1);
                    }
                    list.ResolveQueryData(heap, D3D12_QUERY_TYPE_TIMESTAMP, 0, SAMPLES*2, stamps.as_ref().unwrap(), 0);
                } else {
                    list.SetPipelineState(pso_a);
                    list.SetComputeRootDescriptorTable(1, gpu(0));
                    dispatch(pso_a);
    
                    list.SetPipelineState(pso_b);
                    list.SetComputeRootDescriptorTable(1, gpu(2));
                    dispatch(pso_b);
    
                }

                list.ResourceBarrier(&[
                    crate::host::transition(&dst_ref, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COPY_SOURCE),
                    crate::host::transition(&dst_tiled, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COPY_SOURCE),
                ]);
                list.CopyTextureRegion(&copy_loc(&readback_ref, Some(footprint)), 0, 0, 0, &copy_loc(&dst_ref, None), None);
                list.CopyTextureRegion(&copy_loc(&readback_tiled, Some(footprint)), 0, 0, 0, &copy_loc(&dst_tiled, None), None);
                list.Close().expect("close list");

                queue.ExecuteCommandLists(&[Some(list.cast().expect("command list"))]);
                fence_value += 1;
                queue.Signal(&fence, fence_value).expect("signal fence");
                fence.SetEventOnCompletion(fence_value, event).expect("set fence event");
                let _ = WaitForSingleObject(event, INFINITE);

                if size == BENCH {
                    let freq = queue.GetTimestampFrequency().unwrap() as f64;
                    let result = stamps.as_ref().unwrap();
                    let mut data = std::ptr::null_mut();
                    result.Map(0, None, Some(&mut data)).unwrap();
                    let ticks = std::slice::from_raw_parts(data.cast::<u64>(), SAMPLES as usize * 2);
                    let mut times = [Vec::new(),Vec::new()];
                    for (i,pair) in ticks.chunks_exact(2).enumerate().skip(16) {
                        let t = (pair[1]-pair[0]) as f64 * 1e6 / freq;
                        times[usize::from(matches!(i%4,0|3))].push(t);
                    }
                    result.Unmap(0,None);
                    for (i,values) in times.iter_mut().enumerate() {
                        values.sort_by(f64::total_cmp);
                        println!("HDR GPU {} median {:.3} us p95 {:.3} us", ["comparison","direct"][i],values[20],values[37]);
                    }
                }
                let mut ref_ptr = std::ptr::null_mut();
                let mut tiled_ptr = std::ptr::null_mut();
                readback_ref.Map(0, None, Some(&mut ref_ptr)).expect("map ref readback");
                readback_tiled.Map(0, None, Some(&mut tiled_ptr)).expect("map tiled readback");
                let ref_bytes = std::slice::from_raw_parts(ref_ptr.cast::<u8>(), buf_bytes);
                if (c.tex_w, c.tex_h) == RAMP {
                    let mut max_error = 0;
                    let mut exact = 0;
                    for value in 0..0x7c00u16 {
                        let at = (usize::from(value >> 8) * 3 + 1) * row_pitch
                            + (usize::from(value & 255) * 3 + 1) * 8;
                        let read = |i: usize| u16::from_le_bytes(ref_bytes[at + 2*i..at + 2*i + 2].try_into().unwrap());
                        assert_eq!(read(3), 0x3800);
                        assert_eq!(read(0), read(1));
                        assert_eq!(read(1), read(2));
                        assert!(read(0) < 0x7c00);
                        max_error = max_error.max(read(0).abs_diff(value));
                        if value == 0x7bff {
                            println!("White peak: {value:#x} -> {:#x}", read(0));
                        }
                        exact += usize::from(read(0) == value);
                    }
                    println!("FP16 flat patch centers: {exact}/31744 exact, max ULP error {max_error}");
                    assert!(max_error <= 1);
                }
                let tiled_bytes = std::slice::from_raw_parts(tiled_ptr.cast::<u8>(), buf_bytes);
                if size == HIT {
                    detail_tests::verify_hits(ref_bytes, row_pitch, hit_ref.as_ref().map(|_| tiled_bytes));
                }
                if size == FABRIC && !exact && !shadows {
                    detail_tests::fabric_error(ref_bytes, tiled_bytes, &src_bytes, row_pitch, reference.is_some(), previous_native.is_some());
                }
                if size == CHART && shadows {
                    if strands { detail_tests::verify_strands(ref_bytes, tiled_bytes, &src_bytes, row_pitch); } else { detail_tests::verify_fence(ref_bytes, tiled_bytes, &src_bytes, row_pitch); }
                }
                // The native chart has a different transfer function than scaled
                // HDR. Compare every scaled pixel to the prior scaled PSO below.
                if size == CHART && noise {
                    detail_tests::verify_noise(ref_bytes,tiled_bytes,&src_bytes,row_pitch);
                }
                if size == CHART && !shadows && !scaled_exact && !noise {
                    detail_tests::verify_detail(ref_bytes, tiled_bytes, row_pitch, reference.is_some(), previous_native.is_some());
                }

                for y in 0..c.tex_h as usize {
                    if matches!(size, CHART | FABRIC | BENCH) && reference.is_some() && !exact { break; }
                    if size == HIT && hit_ref.is_some() { break; }
                    let start = y * row_pitch;
                    let end = start + row_bytes;
                    // HIT runs the ray distance conversion shader. Its alpha carries
                    // guide data, not the original image coverage.
                    if size != HIT && candidate.is_some() && c.hdr && c.bpp == 16 && y < c.height as usize {
                        for x in 0..c.width as usize {
                            let at = start + x * 16;
                            assert_eq!(&ref_bytes[at + 12..at + 16], &src_bytes[at + 12..at + 16]);
                            for channel in [0,4,8] {
                                let offset = at + channel;
                                let val = f32::from_le_bytes(ref_bytes[offset..offset+4].try_into().unwrap());
                                assert!(val.is_finite() && (0.0..=65504.0).contains(&val));
                            }
                        }
                    }
                    assert_eq!(
                        &tiled_bytes[start..end],
                        &ref_bytes[start..end],
                        "GPU byte mismatch on row {y} (format={} hdr={} tex={}x{} extent={}x{} strength={})",
                        c.format.0,
                        c.hdr,
                        c.tex_w,
                        c.tex_h,
                        c.width,
                        c.height,
                        c.strength
                    );
                    if y >= c.height as usize {
                        assert_eq!(
                            &tiled_bytes[start..end],
                            &sentinel_bytes[start..end],
                            "GPU tiled shader modified out-of-extent row {y} (tex={}x{} extent={}x{})",
                            c.tex_w,
                            c.tex_h,
                            c.width,
                            c.height
                        );
                    } else if c.width < c.tex_w {
                        let tail_start = start + c.width as usize * c.bpp;
                        assert_eq!(
                            &tiled_bytes[tail_start..end],
                            &sentinel_bytes[tail_start..end],
                            "GPU tiled shader modified out-of-extent columns on row {y} (tex={}x{} extent={}x{})",
                            c.tex_w,
                            c.tex_h,
                            c.width,
                            c.height
                        );
                    }
                }

                readback_ref.Unmap(0, None);
                readback_tiled.Unmap(0, None);

                if let Some(messages) = &messages {
                    let mut errors = Vec::new();
                    let end = messages.GetNumStoredMessages();
                    for i in first..end {
                        let mut size = 0;
                        if messages.GetMessage(i, None, &mut size).is_err() || size == 0 {
                            continue;
                        }
                        let mut storage = vec![0u64; size.div_ceil(8)];
                        let message = storage.as_mut_ptr().cast::<D3D12_MESSAGE>();
                        if messages.GetMessage(i, Some(message), &mut size).is_ok()
                            && (*message).Severity.0 <= D3D12_MESSAGE_SEVERITY_ERROR.0
                        {
                            let text = std::slice::from_raw_parts(
                                (*message).pDescription,
                                (*message).DescriptionByteLength,
                            );
                            errors.push(String::from_utf8_lossy(text).into_owned());
                        }
                    }
                    assert!(
                        errors.is_empty(),
                        "D3D12 debug errors (format={} extent={}x{}): {errors:?}",
                        c.format.0,
                        c.width,
                        c.height
                    );
                    first = end;
                }
            }

            let _ = CloseHandle(event);
            assert!(ran_hdr_f32 && ran_hdr_f16, "mandatory HDR float formats must be tested on D3D12");
        }
    }
}
