// BLACK-TEA native linear HDR detail reconstruction, 8x8 CS.
// Use paired luminance differences so an edge contributes opposite signs
// to the pixels on either side. Suppress isolated steps, Nyquist patterns,
// near-black sensor noise and specular discontinuities.
cbuffer Params : register(b0) {
    uint g_width;
    uint g_height;
    float g_strength;
    uint reserved;
};
Texture2D<float4> image : register(t0);
RWTexture2D<float4> result : register(u0);

groupshared float tile[14][14];
static const float3 Y = float3(0.2126, 0.7152, 0.0722);

float4 fetch(int2 p) {
    int2 end = int2(g_width, g_height) - 1;
    float4 v = image.Load(int3(clamp(p, int2(0,0), end), 0));
    return float4(clamp(v.rgb, 0.0, 65504.0), v.a);
}

float transfer(float m2, float m1, float a, float b, float p1, float p2) {
    float diff = a - b;
    float gap = abs(diff);
    // The ramps for small and large contrasts do not overlap.
    // Combine them before the cubic to avoid redundant interpolation.
    float relative = gap * rcp(max(a + b, 0.00015));
    float ramp = saturate(min((relative - 0.0015) * (1.0 / 0.0075),
                              (0.42 - relative) * (1.0 / 0.30)));
    float signal = ramp * ramp * (3.0 - 2.0 * ramp);
    float gradient = 0.5 * (diff + (m1 - p1));
    float support = abs(m1 - a) + abs(b - p1) + abs(m2 - m1) + abs(p2 - p1);
    float weight = smoothstep(0.065, 0.38, support * rcp(max(gap, 1.e-7)));
    // Keep fine diagonals while limiting overshoot in darker materials.
    float band = clamp(1.46 * gap - abs(gradient), 0.0, gap);
    float amount = min(gap + 0.31 * band, 0.25 * min(a, b));
    float flux = clamp(gradient * 4.0, -amount, amount);
    return gradient * diff > 0.0 ? flux * weight * signal : 0.0;
}

float axis(int2 p, int2 d, float e) {
    int2 a = p - d, b = p + d, aa = a - d, bb = b + d;
    float l = tile[a.y][a.x], r = tile[b.y][b.x];
    float ll = tile[aa.y][aa.x], rr = tile[bb.y][bb.x];
    float left = tile[aa.y - d.y][aa.x - d.x];
    float right = tile[bb.y + d.y][bb.x + d.x];
    return transfer(ll, l, e, r, rr, right) + transfer(rr, r, e, l, ll, left);
}

[numthreads(8,8,1)]
void main(uint3 tid : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint index : SV_GroupIndex) {
    int2 pos = int2(tid.xy);
    int2 p = int2(lane.xy) + 3;
    float4 color = fetch(pos);
    float e = dot(color.rgb, Y);
    tile[p.y][p.x] = e;

    // 96 halo samples. A group never consumes a corner of the shared tile.
    int2 origin = pos - int2(lane.xy);
    // Each wave loads a contiguous row of the horizontal or vertical halo.
    uint j = index & 31;
    int side = int(j >> 3);
    int h = int(j & 7);
    int edge = (side & 1) != 0 ? 8 : -1;
    int dir = (side & 1) != 0 ? 1 : -1;
    int s0 = edge + dir * int(index >> 5);
    int2 q = side < 2 ? int2(h,s0) : int2(s0,h);
    tile[q.y + 3][q.x + 3] = dot(fetch(origin + q).rgb, Y);
    if (index < 32) {
        int s1 = edge + dir * 2;
        q = side < 2 ? int2(h,s1) : int2(s1,h);
        tile[q.y + 3][q.x + 3] = dot(fetch(origin + q).rgb, Y);
    }
    GroupMemoryBarrierWithGroupSync();
    if (tid.x >= g_width || tid.y >= g_height) return;
    float s = saturate(g_strength);
    float detail = axis(p, int2(1,0), e) + axis(p, int2(0,1), e);
    float delta = detail * (0.3 * s / (s + 0.10));
    // Thin alternating light/dark lines can briefly ring as DLSS rebuilds
    // history. Bound only the extra detail on narrow high-contrast features.
    // The alpha and the original reconstruction never enter the limiter.
#if SCALED_SR
    {
        float l = tile[p.y][p.x-1], r = tile[p.y][p.x+1];
        float t = tile[p.y-1][p.x], b = tile[p.y+1][p.x];
        float peak = max(min(l-e,r-e), min(t-e,b-e));
        float trough = max(min(e-l,e-r), min(e-t,e-b));
        float contrast = max(peak,trough) / max(e, 0.00015);
        // Restore soft, aligned streaks without accentuating the
        // alternating fence pattern. Reuse the four tile samples, no
        // additional image reads. Require low variation along the tangent.
        float2 spread = max(abs(float2(l,t)-e), abs(float2(r,b)-e));
        float across = max(spread.x, spread.y);
        float along = min(spread.x, spread.y);
        float inv = rcp(max(e, 0.00015));
        float ridge = e - 0.5 * (spread.x > spread.y ? l+r : t+b);
        float strand = saturate((across - 2.0 * along) * inv * 26.0)
                   * saturate((0.16 - across * inv) * 16.0);
        // Reject alternating single-pixel patterns. A soft line has
        // continuing support at two pixels on at least one side.
        float l2 = tile[p.y][p.x-2], r2 = tile[p.y][p.x+2];
        float t2 = tile[p.y-2][p.x], b2 = tile[p.y+2][p.x];
        float step2 = spread.x > spread.y ? abs(l2-e)+abs(r2-e) : abs(t2-e)+abs(b2-e);
        strand *= saturate((step2 - 0.35 * across) * inv * 22.0);
        delta += clamp(ridge, -0.07*e, 0.07*e) * strand * (0.38*s / (s+0.10));
        delta *= 1.0 - smoothstep(0.10, 0.32, contrast);
    }
#endif
    float gain = 1.0 + clamp(delta / max(e, 1.e-5), -0.115, 0.115);
    result[pos] = float4(min(color.rgb * gain, 65504.0), color.a);
}
