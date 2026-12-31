// DLSS 5 neural rendering's own passes (`crate::dlss::nr`), compiled on demand
// like the sharpener's (`cs_5_1`).
//
// The model is shown an 8-bit, display-encoded picture at its working size:
// the "proxy". The encode pass makes it from the title's picture: an SDR
// picture as it is (or smaller), an HDR10 picture (PQ, BT.2020) brought to
// linear BT.709 relative to the paper white and pressed into [0, 1) by one
// hue-keeping scalar (x / sqrt(x^2 + 1) on the peak channel: midtones stay
// nearly as they are, the paper white lands at 0.71, nothing clips).
//
// The resolve pass lays the model's answer on the title's picture at its
// own size, per channel, in linear light:
//
//     result = (original + K) * (given + K) / (shown + K) - K
//
// with `shown` what the model was shown and `given` what it gave (both
// enlarged where it worked smaller). Where the picture is what the model
// was shown, that is the model's own answer; where the picture is finer
// (the model worked smaller) or brighter (an HDR highlight the proxy
// pressed down), the model's change is carried over as a ratio, which an
// 8-bit step of the proxy cannot blow up. Near black it is the change
// itself.

cbuffer Params : register(b0) {
    uint g_mode;       // 0 encode, 1 resolve
    uint g_hdr;        // the picture is HDR10: PQ over BT.2020
    uint g_src_srgb;   // the picture's view decodes sRGB itself
    uint g_same_size;  // the model works at the picture's size
    uint g_src_w;
    uint g_src_h;
    uint g_work_w;
    uint g_work_h;
    float g_white;     // HDR10: the nits that are 1.0 (paper white)
    float g_max_ratio; // HDR10: the most a pixel's light is raised
    uint g_direct_sdr;
    uint g_pad;
};

Texture2D<float4> g_src : register(t0);   // the title's picture
Texture2D<float4> g_proxy : register(t1); // resolve: what the model was shown
Texture2D<float4> g_model : register(t2); // resolve: what the model gave
RWTexture2D<float4> g_dst : register(u0); // encode: the proxy. resolve: the picture
SamplerState g_linear : register(s0);

static const float3 LUMA = float3(0.2126, 0.7152, 0.0722);

// Where the resolve goes from a change (below) to a ratio (above), in
// linear light with white (SDR) or the paper white (HDR10) at 1.
static const float K = 0.05;

float3 finite_or_zero(float3 v) {
    return float3(isfinite(v.x) ? v.x : 0.0, isfinite(v.y) ? v.y : 0.0, isfinite(v.z) ? v.z : 0.0);
}

float3 srgb_to_linear(float3 v) {
    v = saturate(v);
    return lerp(v / 12.92, pow((v + 0.055) / 1.055, 2.4), step(0.04045, v));
}

float3 linear_to_srgb(float3 v) {
    v = saturate(v);
    return lerp(v * 12.92, 1.055 * pow(max(v, 1e-8), 1.0 / 2.4) - 0.055, step(0.0031308, v));
}

// SMPTE ST 2084.
static const float PQ_M1 = 0.1593017578125;
static const float PQ_M2 = 78.84375;
static const float PQ_C1 = 0.8359375;
static const float PQ_C2 = 18.8515625;
static const float PQ_C3 = 18.6875;

float3 pq_to_nits(float3 e) {
    float3 p = pow(saturate(e), 1.0 / PQ_M2);
    return 10000.0 * pow(max(p - PQ_C1, 0.0) / max(PQ_C2 - PQ_C3 * p, 1e-6), 1.0 / PQ_M1);
}

float3 nits_to_pq(float3 nits) {
    float3 y = pow(saturate(nits / 10000.0), PQ_M1);
    return pow((PQ_C1 + PQ_C2 * y) / (1.0 + PQ_C3 * y), PQ_M2);
}

float3 bt2020_to_bt709(float3 c) {
    return float3(
        dot(c, float3(1.6604910, -0.5876411, -0.0728499)),
        dot(c, float3(-0.1245505, 1.1328999, -0.0083494)),
        dot(c, float3(-0.0181508, -0.1005789, 1.1187297)));
}

float3 bt709_to_bt2020(float3 c) {
    return float3(
        dot(c, float3(0.6274040, 0.3292820, 0.0433136)),
        dot(c, float3(0.0690970, 0.9195400, 0.0113612)),
        dot(c, float3(0.0163916, 0.0880132, 0.8955950)));
}

// The picture's value as linear light: SDR in [0, 1], HDR10 in BT.709
// with the paper white at 1 (below zero outside BT.709).
float3 decode(float3 c) {
    if (g_hdr != 0) {
        return finite_or_zero(bt2020_to_bt709(pq_to_nits(c)) / max(g_white, 1.0));
    }
    return g_src_srgb != 0 ? saturate(c) : srgb_to_linear(c);
}

// The inverse of `decode`, in what the picture stores.
float3 encode(float3 lin) {
    if (g_hdr != 0) {
        return nits_to_pq(max(bt709_to_bt2020(lin), 0.0) * max(g_white, 1.0));
    }
    return linear_to_srgb(lin);
}

// Linear light into the proxy's range: one scalar on the peak channel, so
// no hue moves and no channel clips.
float3 to_proxy(float3 lin) {
    lin = max(lin, 0.0);
    if (g_hdr == 0) {
        return saturate(lin);
    }
    float m = max(lin.r, max(lin.g, lin.b));
    return m > 1e-6 ? lin * rsqrt(m * m + 1.0) : lin;
}

float4 load_src(int2 at) {
    int2 q = clamp(at, int2(0, 0), int2((int)g_src_w - 1, (int)g_src_h - 1));
    return g_src.Load(int3(q, 0));
}

void encode_pass(uint2 tid) {
    if (tid.x >= g_work_w || tid.y >= g_work_h) {
        return;
    }
    // At 1:1 all four source addresses coincide. Encoded SDR8 already
    // has exactly the desired precision. Keep linearization for HDR/sRGB.
    [branch] if (g_same_size != 0) {
        float3 c = g_src.Load(int3(tid, 0)).rgb;
        if (g_direct_sdr == 0) c = linear_to_srgb(to_proxy(decode(c)));
        g_dst[tid] = float4(c, 1.0);
        return;
    }
    // At 200% locate all four subpixel centres in linear light. Repeating
    // each source texel 2x2 would give the model a block grid instead.
    [branch] if (g_work_w == 2 * g_src_w && g_work_h == 2 * g_src_h) {
        float2 pos = (float2(tid) + 0.5) * 0.5 - 0.5;
        int2 at = int2(floor(pos));
        float2 f = frac(pos);
        float3 a = decode(load_src(at).rgb);
        float3 b = decode(load_src(at + int2(1, 0)).rgb);
        float3 c = decode(load_src(at + int2(0, 1)).rgb);
        float3 d = decode(load_src(at + int2(1, 1)).rgb);
        float3 lin = lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
        g_dst[tid] = float4(linear_to_srgb(to_proxy(lin)), 1.0);
        return;
    }
    // Exact 2:1 downsample. Use integer texel addresses with no edge
    // clamps. Keep the four independent linear-light conversions for HDR.
    [branch] if (g_src_w == 2 * g_work_w && g_src_h == 2 * g_work_h) {
        uint2 q = tid * 2;
        float3 total = to_proxy(decode(g_src.Load(int3(q, 0)).rgb));
        total += to_proxy(decode(g_src.Load(int3(q + uint2(1, 0), 0)).rgb));
        total += to_proxy(decode(g_src.Load(int3(q + uint2(0, 1), 0)).rgb));
        total += to_proxy(decode(g_src.Load(int3(q + uint2(1, 1), 0)).rgb));
        g_dst[tid] = float4(linear_to_srgb(total * 0.25), 1.0);
        return;
    }
    // Four taps across the pixel's footprint in the picture, averaged in
    // the proxy's linear light; at the same size all four are the pixel.
    float2 span = float2((float)g_src_w / (float)g_work_w, (float)g_src_h / (float)g_work_h);
    float2 centre = (float2(tid) + 0.5) * span;
    float3 sum = float3(0.0, 0.0, 0.0);
    [unroll] for (int i = 0; i < 4; ++i) {
        float2 offset = float2((i & 1) != 0 ? 0.25 : -0.25, (i & 2) != 0 ? 0.25 : -0.25) * span;
        int2 at = int2(floor(centre + offset));
        sum += to_proxy(decode(load_src(at).rgb));
    }
    g_dst[tid] = float4(linear_to_srgb(sum * 0.25), 1.0);
}

void resolve_pass(uint2 tid) {
    if (tid.x >= g_src_w || tid.y >= g_src_h) {
        return;
    }
    float4 source = g_src.Load(int3(tid, 0));
    // The proxy and the original cancel in the ratio for SDR8 at 1:1.
    [branch] if (g_direct_sdr != 0) {
        g_dst[tid] = float4(g_model.Load(int3(tid, 0)).rgb, source.a);
        return;
    }
    float3 original = decode(source.rgb);
    float3 shown;
    float3 given;
    [branch] if (g_work_w == 2 * g_src_w && g_work_h == 2 * g_src_h) {
        // Resolve all four model samples per displayed pixel before
        // transferring the change to the original SDR or HDR picture.
        shown = given = float3(0.0, 0.0, 0.0);
        [unroll] for (int i = 0; i < 4; ++i) {
            int3 p = int3(tid * 2 + uint2(i & 1, i >> 1), 0);
            shown += srgb_to_linear(g_proxy.Load(p).rgb) * 0.25;
            given += srgb_to_linear(g_model.Load(p).rgb) * 0.25;
        }
    } else if (g_same_size != 0) {
        shown = srgb_to_linear(g_proxy.Load(int3(tid, 0)).rgb);
        given = srgb_to_linear(g_model.Load(int3(tid, 0)).rgb);
    } else {
        float2 uv = (float2(tid) + 0.5) / float2(g_src_w, g_src_h);
        shown = srgb_to_linear(g_proxy.SampleLevel(g_linear, uv, 0).rgb);
        given = srgb_to_linear(g_model.SampleLevel(g_linear, uv, 0).rgb);
    }
    float3 before = max(original, 0.0);
    float3 result =
        (before + K) * (given + K) / (shown + K) - K;
    if (g_hdr != 0) {
        // Brightening is held to `g_max_ratio` of the pixel's light (plus
        // a floor): a highlight in a part the model brightened as a whole.
        float was = dot(before, LUMA);
        float now = dot(max(result, 0.0), LUMA);
        float most = was * g_max_ratio + 0.02;
        if (now > most) {
            result *= most / now;
        }
    }
    // Colour outside BT.709, which the proxy cannot hold, is kept as it was.
    result += min(original, 0.0);
    g_dst[tid] = float4(encode(finite_or_zero(result)), source.a);
}

[numthreads(8, 8, 1)]
void main(uint3 tid : SV_DispatchThreadID) {
    if (g_mode == 0) {
        encode_pass(tid.xy);
    } else {
        resolve_pass(tid.xy);
    }
}
