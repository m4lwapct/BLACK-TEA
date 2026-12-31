//! Optional differential D3D12 checks for Focus. Use synthetic targets so
//! this test requires no user images, game data, or interaction.

pub const CHART: (u32, u32) = (400, 400);
pub const HIT: (u32, u32) = (128, 160);
pub const FABRIC: (u32, u32) = (384, 384);

// Known linear-light reference. Use an oblique weave, a horizontal
// frequency sweep and a slanted repeating facade in separate strips.
fn target(x: i32, y: i32) -> f32 {
    let (a, b) = (x as f32, y as f32);
    let wave = match y / 64 {
        0 => (1.21 * a + 0.63 * b).sin() * (0.44 * a - 0.93 * b).cos(),
        1 => (0.36 * a + 0.0024 * a * a + 0.17 * b).sin(),
        // Eight one-eighth pixel offsets of fine horizontal detail,
        // separated by guard rows so vertical taps cannot mix phases.
        3 => (std::f32::consts::TAU * (a + ((y - 192) / 8) as f32 * 0.125) / 3.5).sin(),
        4 => (1.36 * a + 0.79 * b).cos() * (0.32 * a - 1.15 * b).sin(),
        5 => {
            if (x + y).rem_euclid(2) == 0 {
                1.0
            } else {
                -1.0
            }
        }
        _ => {
            if (x + y / 3).rem_euclid(11) < 3 || y.rem_euclid(9) < 2 {
                -1.0
            } else {
                1.0
            }
        }
    };
    0.375 + 0.056 * wave
}

pub fn fabric_data(src: &mut [u8], pitch: usize) {
    for y in 0..FABRIC.1 as i32 {
        for x in 0..FABRIC.0 as i32 {
            let mut v = 0.0;
            for dy in -1..=1 {
                for dx in -1..=1 {
                    let k = |d| if d == 0 { 0.75 } else { 0.125 };
                    v += target(x + dx, y + dy) * k(dx) * k(dy);
                }
            }
            // All v in [0.25, 0.5). Rescale chromaticity exactly by 2.
            let h = 0x3400 + ((v - 0.25) * 4096.0).round() as u16;
            let at = y as usize * pitch + x as usize * 8;
            for (i, c) in [h + 1024, h, h - 1024, 0x3800].into_iter().enumerate() {
                src[at + 2 * i..at + 2 * i + 2].copy_from_slice(&c.to_le_bytes());
            }
        }
    }
}

pub fn fabric_error(out: &[u8], old: &[u8], src: &[u8], pitch: usize, comparing: bool, previous_native: bool) {
    for (band, name) in [
        "weave", "sweep", "facade", "subpixel", "diagonal", "Nyquist",
    ]
    .iter()
    .enumerate()
    {
        let mut errors = [0f64; 3];
        let mut phase_error = [0f64; 2];
        let mut mean = [0f64; 3];
        let mut n = 0.;
        for y in band * 64 + 4..band * 64 + 60 {
            for x in 4..380 {
                let at = y * pitch + x * 8;
                let truth = target(x as i32, y as i32) as f64;
                for (i, buf) in [src, old, out].iter().enumerate() {
                    let half = |offset: usize| {
                        u16::from_le_bytes(buf[at + offset..at + offset + 2].try_into().unwrap())
                    };
                    let g = half(2);
                    if i == 2 {
                        assert_eq!(half(0), g + 1024);
                        assert_eq!(half(4), g - 1024);
                        assert_eq!(half(6), 0x3800);
                    }
                    assert!((0x3400..0x3800).contains(&g));
                    let value = 0.25 + (g - 0x3400) as f64 / 4096.;
                    if band == 3 && y >= 204 && y % 8 == 4 && i > 0 {
                        let prev = at - 8 * pitch;
                        let g0 = u16::from_le_bytes(buf[prev + 2..prev + 4].try_into().unwrap());
                        let dv = (g as f64 - g0 as f64) / 4096.;
                        let dt = truth - target(x as i32, y as i32 - 8) as f64;
                        phase_error[i - 1] += (dv - dt).powi(2);
                    }
                    mean[i] += value;
                    errors[i] += (value - truth).powi(2);
                }
                n += 1.;
            }
        }
        let [input, reference, detail] = errors.map(|v| (v / n).sqrt());
        let shift = mean[2] / mean[0] - 1.0;
        println!(
            "{name}: FP16 RMSE {input:.6} input, {reference:.6} reference, {detail:.6} detail, mean shift {shift:+.6}"
        );
        if band == 3 && comparing {
            let [old, new] = phase_error.map(|e| (e / (7. * 376.)).sqrt());
            println!("One eighth pixel motion, error in change {old:.7} -> {new:.7}");
            if previous_native { assert!(new <= old + 0.000002); } else { assert!(new < old); }
        }
        if band == 5 {
            assert_eq!(detail, reference);
            assert_eq!(detail, input);
        } else {
            assert!(detail < input);
            if previous_native {
                // A denoising variant can perturb the weakest synthetic
                // detail. Bound the absolute drift well below one FP16 step.
                assert!(detail <= reference + 0.000025);
            } else if comparing {
                assert!(detail < reference);
            }
        }
        assert!(shift.abs() < 0.002);
    }
}

pub fn comparison() -> Option<String> {
    let path = std::env::var_os("TEA_REFERENCE_SHARPEN")?;
    let text = std::fs::read_to_string(path).unwrap();
    let body = text
        .split_once("const SHADER_BODY: &str = r#\"")
        .unwrap()
        .1
        .split_once("\"#;")
        .unwrap()
        .0;
    Some(format!(
        "#define SHARPEN_HDR 1\n#define SHARPEN_CAS 0\n#define SHARPEN_RCAS_TILE {}\n{body}",
        u32::from(std::env::var_os("TEA_REFERENCE_TILED").is_some())
    ))
}

pub fn hit_source(src: &str) -> String {
    // Bind only the optional hit input and its output to the sharpen harness.
    let start = src.find("float clean_hit(").unwrap();
    let end = src.find("[RootSignature(RS)]").unwrap();
    let oct = &src[src.find("float3 oct24(").unwrap()..src.find("float3 EnvBRDFApprox2(").unwrap()];
    // This harness binds the hit texture only. Supply known packed
    // normal/gloss inputs to the production material edge logic.
    let helper = src[start..end]
        .replace("normals_in[p]", "test_surface(p)")
        .replace("specular_in[p]", "test_f0(p)")
        .replace("specular_in[pixel]", "test_f0(pixel)");
    format!(
        r#"
    Texture2D<float> hit_in : register(t0);
    RWTexture2D<float4> dst : register(u0);
    #define SHARED_GLOSS 1
    #define SPECULAR 2
    float4 test_f0(uint2 p) {{
        float3 v = float3(0.14, 0.14, 0.14);
        if (p.y >= 96 && p.y < 112 && p.x >= 64) v.r = 0.8;
        if (p.y >= 144 && p.x >= 64) v.b = 0.22;
        return float4(v, 1.0);
    }}
    {oct}
    float4 test_surface(uint2 p) {{
        // z-facing on both sides except for the normal discontinuity.
        uint packed = (p.y >= 80 && p.y < 96 && p.x >= 64) ? 0x800fff : 0x800800;
        float gloss = (p.y >= 64 && p.y < 80 && p.x >= 64) ? 0.9 : 0.1;
        return float4(gloss, float3(packed & 255, (packed >> 8) & 255, packed >> 16) / 255.0);
    }}
    {helper}
    [numthreads(8, 8, 1)]
    void main(uint3 id : SV_DispatchThreadID) {{
        uint2 extent;
        dst.GetDimensions(extent.x, extent.y);
        float h = resolve_hit(id.xy, extent / 2, extent);
        dst[id.xy] = float4(h, 0, 0, 1);
    }}"#
    )
}

fn signal(x: usize, y: usize) -> f32 {
    let stripe = y / 16;
    if stripe >= 8 {
        // Identical fog gradient at 17 exposure levels, in full stops.
        let scale = 2f32.powi(stripe as i32 - 16);
        let t = x as f32 / 399.;
        return scale * (0.25 + 0.6 * t + 0.08 * (t * 13.).sin());
    }
    if stripe < 6 {
        let period = [4., 5., 6., 8., 10., 12.][stripe];
        let phase = ((y % 16) / 4) as f32 * 0.25;
        return 0.5 + 0.05 * ((x as f32 + phase) * std::f32::consts::TAU / period).sin();
    }
    if stripe == 6 {
        return if x < 200 { 0.12 } else { 160. };
    }
    if x == 200 { 16384. } else { 0.125 }
}

fn distance(x: usize, y: usize) -> f32 {
    if (56..72).contains(&y) {
        let row = y % 8;
        return match (x < 32, row < 4) {
            (true, true) => 16.,
            (false, false) => 17.,
            _ if y < 64 => 0.,
            _ => 75.,
        };
    }
    // One valid axial neighbour, one gap and one unrelated diagonal.
    if (48..52).contains(&y) && (15..17).contains(&x) {
        return match (x, y) {
            (16,49) => 0.,
            (16,50) => 17.,
            _ => 16.,
        };
    }
    if y >= 32 {
        // Nearby distances pass the old distance-only filter. The two
        // strips exercise gloss and normal changes respectively.
        return if x < 32 { 16.0 } else { 17.0 };
    }
    match y / 8 {
        0 => 10.0 + x as f32 * 0.125,
        1 => {
            if x < 32 {
                3.
            } else {
                99.
            }
        }
        2 => {
            if x < 32 {
                0.
            } else {
                3.
            }
        }
        _ => {
            if x < 32 {
                f32::NAN
            } else {
                f32::INFINITY
            }
        }
    }
}

pub fn fill(size: (u32, u32), bytes: &mut [u8], pitch: usize) {
    for y in 0..size.1 as usize {
        for x in 0..size.0 as usize {
            let v = if size == HIT {
                distance(x, y)
            } else {
                signal(x, y)
            };
            for (i, c) in [v, v, v, 0.5].iter().enumerate() {
                let p = y * pitch + x * 16 + i * 4;
                bytes[p..p + 4].copy_from_slice(&c.to_le_bytes());
            }
        }
    }
}

fn read(out: &[u8], at: usize) -> f32 {
    f32::from_le_bytes(out[at..at + 4].try_into().unwrap())
}

// Independent scalar reference for this chart. All its discontinuities
// fall outside the soft transition regions, so each tap is either fully
// admitted or absent. Include corners where the synthetic strips meet.
fn chart_reference(x: usize, y: usize, prism: bool) -> f64 {
    let center = distance(x / 2, y / 2) as f64;
    if !center.is_finite() || center == 0.0 {
        return 0.;
    }
    let near = |p: usize, end: usize| {
        if p % 2 == 0 {
            p.saturating_sub(1)
        } else {
            (p + 1).min(end - 1)
        }
    };
    let u = near(x, HIT.0 as usize);
    let v = near(y, HIT.1 as usize);
    let material = |a: usize, b: usize| {
        if a < 64 {
            return 0;
        }
        match b {
            64..=79 => 1,
            80..=95 => 2,
            96..=111 if !prism => 3,
            _ => 0,
        }
    };
    let same = |a, b| material(a, b) == material(x, y);
    let sample = |a, b| {
        let d = distance(a / 2, b / 2) as f64;
        (same(a, b) && d.is_finite() && (center - d).abs() <= 0.08 * center.min(d)).then_some(d)
    };
    let a = sample(u, y);
    let b = sample(x, v);
    let mut total = 9.0 * center;
    let mut count = 9.0;
    for value in [a, b].into_iter().flatten() {
        total += 3.0 * value;
        count += 3.0;
    }
    if same(x, v)
        && same(u, y)
        && (prism || (a.is_some() && b.is_some()))
        && let Some(d) = sample(u, v)
    {
        total += d;
        count += 1.0;
    }
    total / count
}

pub fn verify_hits(out: &[u8], pitch: usize, baseline: Option<&[u8]>) {
    if let Some(old) = baseline {
        for y in [72, 88, 104, 152] {
            let at = y * pitch + 63 * 16;
            let a = read(old, at);
            let b = read(old, at + 16);
            let c = read(out, at);
            let d = read(out, at + 16);
            println!("Reflection edge row {y}: {a}/{b} -> {c}/{d}");
            if y >= 104 {
                assert_eq!((a, b), (16.25, 16.75));
            }
            if y == 152 {
                assert_eq!((a, b), (c, d));
            } else {
                assert_eq!((c, d), (16., 17.));
            }
        }
        for y in [119, 135] {
            let at = y * pitch + 63 * 16;
            let a = read(old, at);
            let b = read(out, at);
            println!("Diagonal separation row {y}: {a} -> {b}");
            assert!(a > 16.09 && a < 16.11);
            assert_eq!(b, 16.0);
        }
    }
    let mut before = 0f32;
    let mut after = 0f32;
    for y in 0..HIT.1 as usize {
        for x in 0..HIT.0 as usize {
            let d = read(out, y * pitch + x * 16);
            assert!(d.is_finite());
            let h = distance(x / 2, y / 2);
            if y < 16 && (1..127).contains(&x) {
                let truth = 10.0 + (x as f32 * 0.5 - 0.25) * 0.125;
                after = after.max((truth - d).abs());
                before = before.max((truth - h).abs());
            }
            let expected = chart_reference(x, y, false);
            assert!(
                (d as f64 - expected).abs() < 2e-6,
                "Spectrum ({x},{y}) {d} expected {expected}"
            );
            if let Some(old) = baseline {
                let v = read(old, y * pitch + x * 16);
                let reference = chart_reference(x, y, true);
                assert!(
                    (v as f64 - reference).abs() < 2e-6,
                    "Prism ({x},{y}) {v} expected {reference}"
                );
            }
        }
    }
    let corner=read(out,99*pitch+31*16);
    assert_eq!(corner,16.0,"no diagonal leakage across one missing axis");
    println!("One-sided reflection gap: {corner}");
    println!(
        "Verified {} guide pixels against the scalar chart",
        HIT.0 * HIT.1
    );
    println!(
        "Hit ramp max absolute error {before} -> {after}, separated planes, misses, gloss and normal boundaries preserved"
    );
    assert!(after < 1e-5 && after < before);
}

pub fn verify_detail(out: &[u8], old: &[u8], pitch: usize, comparing: bool, native_reference: bool) {
    for (band, period) in [4, 5, 6, 8, 10, 12].into_iter().enumerate() {
        let mut min_gain = f64::INFINITY;
        let mut max_gain = 0.0f64;
        for offset in [2, 6, 10, 14] {
            let y = band * 16 + offset;
            let mut stats = [(0f64, 0f64); 3];
            for x in 20..380 {
                let at = y * pitch + 16 * x;
                assert_eq!(read(out, at + 12), 0.5);
                for (i, v) in [signal(x, y), read(old, at), read(out, at)]
                    .into_iter()
                    .enumerate()
                {
                    stats[i].0 += v as f64 / 360.;
                    stats[i].1 += (v as f64 - 0.5).powi(2) / 360.;
                }
            }
            let [(avg, vin), (_, vref), (mean, vout)] = stats;
            let gain = (vout / vref).sqrt();
            println!(
                "Period {period}px, RMS contrast ratio to input {:.4}, to reference {gain:.4}, mean shift {:+.6}",
                (vout / vin).sqrt(),
                mean - avg
            );
            assert!((avg - mean).abs() < 0.00075);
            assert!(vout > vin);
            if native_reference {
                // Both kernels already reconstruct these frequencies. Limit
                // contrast drift while retaining the phase and mean checks.
                assert!((0.99..=1.01).contains(&gain));
            } else if comparing {
                if period <= 6 {
                    assert!(vout > vref);
                } else {
                    assert!(vout >= vref * 0.99999);
                }
            }
            min_gain = min_gain.min((vout / vin).sqrt());
            max_gain = max_gain.max((vout / vin).sqrt());
        }
        println!("Period {period}px, phase spread {:.5}", max_gain - min_gain);
        assert!(max_gain - min_gain < 0.02);
    }
    let mut max_shift = 0f64;
    let mut max_step = 0f64;
    let mut previous = None::<f64>;
    for stripe in 8..25 {
        let y = stripe * 16 + 8;
        let mut input = 0.;
        let mut output = 0.;
        for x in 0..400 {
            input += signal(x, y) as f64;
            output += read(out, y * pitch + x * 16) as f64;
        }
        let gain = output / input;
        assert!(gain.is_finite());
        max_shift = max_shift.max((gain - 1.).abs());
        if let Some(prev) = previous {
            max_step = max_step.max((gain / prev - 1.).abs());
        }
        previous = Some(gain);
    }
    println!("Fog gradients: max relative mean shift {max_shift:.8}, max gain step {max_step:.8}");
    assert!(max_shift < 0.0001 && max_step < 0.0001);
    for y in [104, 120] {
        for x in 0..400 {
            let v = signal(x, y);
            let d = read(out, y * pitch + x * 16);
            assert!(
                (v - d).abs() < v * 1e-5,
                "hard edge or spike changed {x} {y}: {v} -> {d}"
            );
        }
    }
}

// A quarter-pixel phase sweep of narrow fence shadows, including diagonal
// lines. Compare detail added to local extrema, without a display transfer.
pub fn fence_data(src: &mut [u8], pitch: usize) {
    for y in 0..CHART.1 as usize {
        for x in 0..CHART.0 as usize {
            let v = 0.125 + 0.042 * ((x as f32 + 0.25 * (y / 16 % 4) as f32
                + (y % 16) as f32 * 0.14) * std::f32::consts::TAU / 3.5).sin();
            let at = y*pitch + 16*x;
            for (i,c) in [v,v,v,0.5].into_iter().enumerate() {
                src[at+4*i..at+4*i+4].copy_from_slice(&c.to_le_bytes());
            }
        }
    }
}

pub fn verify_fence(new: &[u8], old: &[u8], src: &[u8], pitch: usize) {
    let mut previous = 0.0f64;
    let mut current = 0.0f64;
    let mut tested = 0;
    for y in 0..CHART.1 as usize {
        for x in 1..CHART.0 as usize-1 {
            let at = y*pitch + 16*x;
            let center = read(src,at);
            let d1 = read(src,at-16)-center;
            let d2 = read(src,at+16)-center;
            assert_eq!(read(new,at+12),0.5);
            assert!(read(new,at).is_finite());
            if d1*d2 > 0.0 && d1.abs().min(d2.abs()) > 0.1*center {
                tested += 1;
                previous += f64::from((read(old,at)-center).abs());
                current += f64::from((read(new,at)-center).abs());
            }
        }
    }
    println!("Fence extrema {tested}, added luminance {previous:.6} -> {current:.6}");
    assert!(tested>10_000 && previous>0.0 && current<previous*0.85);
}

// Synthetic subpixel phase shifts across a bundle of softly reconstructed
// strands. A static spatial check, not a substitute for temporal DLSS replay.
fn strands(x: f32, y: f32) -> f32 {
    let band = (y as usize / 50) as f32;
    let phase = x + 0.105*y + 2.0*(0.035*y).sin() + 0.125*band;
    0.13 + 0.013*(phase*std::f32::consts::TAU/(3.5+0.36*band)).cos()
         + 0.004*(0.81*phase).sin()
}

pub fn strand_data(src: &mut [u8], pitch: usize) {
    for y in 0..CHART.1 as usize {
        for x in 0..CHART.0 as usize {
            let at = y*pitch + 16*x;
            let v = |offset| strands(x as f32 + offset, y as f32);
            let z = 0.54*v(0.) + 0.23*(v(-1.) + v(1.));
            for (i,c) in [z,z,z,0.75].into_iter().enumerate() {
                src[at+4*i..at+4*i+4].copy_from_slice(&c.to_le_bytes());
            }
        }
    }
}

pub fn verify_strands(new: &[u8], old: &[u8], src: &[u8], pitch: usize) {
    let mut err = [0f64;3];
    let mut bias = 0.0;
    let mut count = 0.0;
    for y in 4..CHART.1 as usize-4 {
        if !(4..46).contains(&(y%50)) { continue }
        for x in 4..CHART.0 as usize-4 {
            let at = y*pitch + 16*x;
            let v = strands(x as f32,y as f32);
            assert_eq!(read(new,at+12),0.75);
            for (i,buf) in [src, old, new].iter().enumerate() {
                err[i] += f64::from(read(buf,at)-v).powi(2);
            }
            bias += f64::from(read(new,at)-read(src,at));
            count += 1.0;
        }
    }
    let [input, prior, current] = err.map(|v| (v/count).sqrt());
    println!("Strand chart {count}, RMSE input={input:.7} old={prior:.7} current={current:.7} bias={:.7}", bias/count);
    assert!(current < prior && current < input && (bias/count).abs() < 0.00015);
}

// Synthetic dark reflections and flat lit walls, with independent and
// horizontally paired noise. A clean edge checks for cross-surface bleeding.
pub fn noise_data(data:&mut [u8],pitch:usize) {
    for y in 0..400 {
        for x in 0..400 {
            let tx=if y<200 {x} else {x/2};
            let mut k=((tx+y*400) as u32).wrapping_mul(0x9e3779b9);
            k=(k^(k>>16)).wrapping_mul(0x7feb352d);
            let d=(((k>>16) as f32)/65535.0-0.5)*0.064;
            let v=if x<200 {0.05} else {1.0};
            let v=if (194..206).contains(&x) {v} else {v*(1.0+d)};
            for (i,c) in [v,v,v,0.5f32].into_iter().enumerate() {
                let p=y*pitch+x*16+i*4;
                data[p..p+4].copy_from_slice(&c.to_le_bytes());
            }
        }
    }
}

pub fn verify_noise(new:&[u8],old:&[u8],src:&[u8],pitch:usize) {
    for band in [0,1] {
        let mut sum=[0.0;3];
        let mut n=0.0;
        for y in band*200+4..band*200+196 {
            for x in 4..396 {
                let p=y*pitch+x*16;
                assert_eq!(read(new,p+12),0.5);
                if (191..209).contains(&x) {
                    if (197..203).contains(&x) {assert!((read(new,p)-read(src,p)).abs()<0.000001);}
                    continue;
                }
                let v=if x<200 {0.05} else {1.0};
                for (i,buf) in [src,old,new].into_iter().enumerate() {
                    sum[i]+=(read(buf,p) as f64/v-1.).powi(2);
                }
                n+=1.;
            }
        }
        let [a,b,c]=sum.map(|v|(v/n).sqrt());
        println!("Noise band {band} relative RMS: source {a:.6}, previous {b:.6}, new {c:.6}");
        assert!(c < b && c <= a*1.05);
    }
}
