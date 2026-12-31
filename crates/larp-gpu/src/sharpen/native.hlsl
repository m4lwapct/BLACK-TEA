// BLACK-TEA native linear HDR detail reconstruction, 16x16 CS.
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

groupshared float tile[22][22];
groupshared float edgeX[16][17];
groupshared float edgeY[17][16];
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

// A -> B is the negative of B -> A. Compute each interior edge once.
// Edges on the left/top of the group have their own halo contribution.
float edge_flux(int2 p, int2 d) {
    return transfer(tile[p.y-2*d.y][p.x-2*d.x],tile[p.y-d.y][p.x-d.x],
        tile[p.y][p.x],tile[p.y+d.y][p.x+d.x],
        tile[p.y+2*d.y][p.x+2*d.x],tile[p.y+3*d.y][p.x+3*d.x]);
}

[numthreads(16,16,1)]
void main(uint3 tid : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint index : SV_GroupIndex) {
    int2 pos = int2(tid.xy);
    int2 p = int2(lane.xy) + 3;
    float4 color = fetch(pos);
    float e = dot(color.rgb, Y);
    tile[p.y][p.x] = e;

    // 192 extra reads per 256 outputs instead of 96 per 64.
    // Each group loads its four three-texel strips exactly once.
    // Even lanes beyond the output must participate in the barrier.
    if (index < 192) {
        int2 origin = pos - int2(lane.xy);
        int h = int(index & 15);
        int side = int((index >> 4) & 3);
        int ring = int(index >> 6);
        int edge = (side & 1) != 0 ? 16 + ring : -1 - ring;
        int2 q = side < 2 ? int2(h, edge) : int2(edge, h);
        tile[q.y + 3][q.x + 3] = dot(fetch(origin + q).rgb, Y);
    }
#if !ORIGINAL_RC4
    // A radius-two square needs the corners omitted by the cross-shaped
    // sharpen halo. Each of these sixteen slots has exactly one writer.
    if (index >= 192 && index < 208) {
        int k = int(index) - 192;
        int2 q = int2((k&1) + ((k&4) ? 16 : -2), ((k>>1)&1) + ((k&8) ? 16 : -2));
        tile[q.y+3][q.x+3] = dot(fetch(pos-int2(lane.xy)+q).rgb, Y);
    }
#endif
    GroupMemoryBarrierWithGroupSync();
#if !ORIGINAL_RC4
    float invY=rcp(max(e,1.e-5));
    float delta = 0.0;
    // FSR already sharpened the image. The strength is uniform across
    // the entire dispatch, including inactive lanes in the last group.
    [branch] if (g_strength > 0.0) {
#endif
#if !SCALED_SR
        // Distinguish low-amplitude two-dimensional chatter from a coherent
        // strand. Reuse shared samples. Only damp if BOTH axes vary, with a
        // continuous return to the original response at material boundaries.
        float4 x4=float4(tile[p.y][p.x-1],tile[p.y][p.x+1],tile[p.y][p.x-2],tile[p.y][p.x+2]);
        float4 y4=float4(tile[p.y-1][p.x],tile[p.y+1][p.x],tile[p.y-2][p.x],tile[p.y+2][p.x]);
        float2 ddyPair=y4.xy-e;
        float2 lo=min(float2(min(x4.x,x4.y),min(y4.x,y4.y)),float2(min(x4.z,x4.w),min(y4.z,y4.w)));
        float2 hi=max(float2(max(x4.x,x4.y),max(y4.x,y4.y)),float2(max(x4.z,x4.w),max(y4.z,y4.w)));

#if ORIGINAL_RC4
        float invY=rcp(max(e,1.e-5));
#endif
        float span=max(e,max(hi.x,hi.y))-min(e,min(lo.x,lo.y));
        float mixed=saturate(min(hi.x-lo.x,hi.y-lo.y)*invY*140.0);
        float chatter=mixed*saturate((0.068-span*invY)*140.0);
#endif
        float2 flux=float2(edge_flux(p,int2(1,0)),edge_flux(p,int2(0,1)));
        edgeX[lane.y][lane.x+1]=flux.x;
        edgeY[lane.y+1][lane.x]=flux.y;
        // The top and left edges share 32 consecutive threads.
        if(index<32) {
            int i=int(index&15);
            int2 d=index<16 ? int2(1,0):int2(0,1);
            int2 q=index<16 ? int2(2,i+3):int2(i+3,2);
            // Use the outer edge slots allocated separately from luminance.
            float border=edge_flux(q,d);
            if(index<16) edgeX[i][0]=border; else edgeY[0][i]=border;
        }
        GroupMemoryBarrierWithGroupSync();
        if (tid.x >= g_width || tid.y >= g_height) return;
        float s = saturate(g_strength);
        float west=edgeX[lane.y][lane.x];
        float north=edgeY[lane.y][lane.x];
        float detail = (flux.x-west)+(flux.y-north);
#if ORIGINAL_RC4
        float delta = detail * (0.3 * s / (s + 0.10));
#else
        delta = detail * (0.3 * s / (s + 0.10));
#endif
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
#if !SCALED_SR
        // Do not mix across a horizontal pair. Remove a bounded portion of
        // vertical noise where both axes have low, irregular contrast.
        float residual = clamp((ddyPair.x+ddyPair.y)*0.25, -0.015*e, 0.015*e);
        delta = lerp(delta, residual * saturate(10.0*s), chatter);
#elif ORIGINAL_RC4
        float invY=rcp(max(e,1.e-5));
#endif
#if !ORIGINAL_RC4
    }
    if (tid.x >= g_width || tid.y >= g_height) return;
    // quiet reaches zero when the 5x5 range is at least 0.106 of e.
    // The 3x3 core and the four outer corners bound the 5x5 range
    // from below. If they already exclude quiet, skip the moments,
    // directional tests and curvature. All twelve taps are in the halo.
    // Use a small rounding margin and keep the full test near the cutoff.
    float4 taps4 = float4(tile[p.y][p.x-1], tile[p.y][p.x+1],
                          tile[p.y-1][p.x], tile[p.y+1][p.x]) - e;
    float4 diag4 = float4(tile[p.y-1][p.x-1], tile[p.y-1][p.x+1],
                          tile[p.y+1][p.x-1], tile[p.y+1][p.x+1]) - e;
    float4 outside = float4(tile[p.y-2][p.x-2], tile[p.y-2][p.x+2],
                            tile[p.y+2][p.x-2], tile[p.y+2][p.x+2]) - e;
    float4 lo4 = min(taps4,min(diag4,outside));
    float4 hi4 = max(taps4,max(diag4,outside));
    float2 low2=min(lo4.xy,lo4.zw);
    float2 high2=max(hi4.xy,hi4.zw);
    float extent = max(0.0, max(high2.x, high2.y)) - min(0.0, min(low2.x, low2.y));
    [branch] if (extent*invY < 0.107)
    {
        float sum = 0.0, low = 0.0, high = 0.0;
        float2 gradient = 0.0;
        float energy = 0.0;
        [unroll] for (int j=-2; j<=2; j++) {
            [unroll] for (int i=-2; i<=2; i++) {
                float a = tile[p.y+j][p.x+i] - e;
                sum += a;
                energy += a*a;
                gradient += float2(i,j) * a;
                low = min(low, a);
                high = max(high, a);
            }
        }
        float avg = sum * 0.04;
        // Reject smooth ramps and edges, including those on a diagonal.
        float scatter = max(energy - avg * sum, 0.0);
        float slope = dot(gradient,gradient) * rcp(max(50.0*scatter, 1.e-18));
        float quiet = 1.0 - smoothstep(0.066, 0.106, (high-low)*invY);
        float incoherent = 1.0 - smoothstep(0.16,0.47,slope);
        float sigma2 = scatter * (0.04*invY*invY);
        float weight = quiet * incoherent * smoothstep(0.000002, 0.000049, sigma2);
        // Preserve narrow support along any of four lines through the centre.
        float4 spans = 0;
        [unroll] for (int k=-2;k<=2;k++) {
            float4 taps = float4(tile[p.y][p.x+k], tile[p.y+k][p.x],
                                  tile[p.y+k][p.x+k], tile[p.y+k][p.x-k]);
            spans += abs(taps - e);
        }
        float along = min(min(spans.x,spans.y),min(spans.z,spans.w));
        weight *= smoothstep(0.001, 0.018, along*invY);
        // A low contrast edge or ridge has a quiet axis even at a crest.
        float2 curvature = 0;
        [unroll] for (int t=-1;t<=1;t++) {
            curvature.x += abs(tile[p.y+t][p.x-1]+tile[p.y+t][p.x+1]-2*tile[p.y+t][p.x]);
            curvature.y += abs(tile[p.y-1][p.x+t]+tile[p.y+1][p.x+t]-2*tile[p.y][p.x+t]);
        }
        weight *= smoothstep(0.055, 0.22, min(curvature.x,curvature.y)/max(max(curvature.x,curvature.y),1.e-9));
        // Compare high-frequency energy with the fitted patch variance.
        weight *= smoothstep(0.18, 0.68, dot(curvature, curvature) / max(scatter, 1.e-16));
        float damp = clamp(avg, -0.032*e, 0.032*e);
        delta = lerp(delta, damp, weight * (reserved == 2 ? 0.96 : 0.78));
    }
#endif
    float gain = 1.0 + clamp(delta * invY, -0.115, 0.115);
    result[pos] = float4(min(color.rgb * gain, 65504.0), color.a);
}
