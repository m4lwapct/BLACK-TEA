# BLACK-TEA 0.5.1 performance audit

## Scope

This audit covers texture identity lookups, per-list descriptor hashing, translation queue promotion, validated local and external PSO reads, card buffer pools, idle shadow copies, NVIDIA presets and runtime selection. The reference code was checked against the 0.5.0 source archive. Only the two CPU operations below were timed across both versions. End-to-end frame rate, frame time percentiles, memory savings in gameplay and visual parity remain unmeasured.

## CPU measurements

Both implementations ran in a single optimized x86-64-v3 test executable per workload. Runs alternated order. Timings are local medians. Negative changes indicate slower cases. They include synthetic inputs and do not predict the number of calls per rendered frame.

| Repeating texture identities | 0.5.0 ns/lookup | 0.5.1 ns/lookup | Time saved |
| ---: | ---: | ---: | ---: |
| 1 | 5.94 | 6.11 | −2.8% |
| 8 | 59.19 | 6.10 | 89.7% |
| 64 | 66.99 | 7.37 | 89.0% |
| 512 | 71.86 | 23.17 | 67.8% |
| 8192 | 76.06 | 27.90 | 63.3% |
| 18432 | 106.81 | 45.40 | 57.5% |

The lookup test used 11 rounds of 500,000 requests per implementation and working-set size. Each synthetic key used a 64 KiB-aligned address, a varying descriptor and an asserted result. The miss callback returned an identity without creating a graphics resource.

| Pending recordings | 0.5.0 µs/batch | 0.5.1 µs/batch | Time saved |
| ---: | ---: | ---: | ---: |
| 2 | 0.135 | 0.106 | 21.5% |
| 8 | 0.326 | 0.297 | 8.8% |
| 16 | 0.667 | 0.682 | −2.3% |
| 32 | 1.477 | 1.481 | −0.3% |
| 64 | 3.934 | 2.989 | 24.0% |
| 128 | 11.226 | 5.897 | 47.5% |
| 256 | 33.826 | 11.655 | 65.5% |
| 512 | 102.242 | 23.258 | 77.3% |

The queue test used nine rounds with 100,000 divided by batch size iterations each, a reversed queue twice the batch size and synthetic atomic work counters. It includes queue setup, promotion and cleanup on one thread. It excludes worker contention, actual translation and GPU execution. The indexed strategy starts at 64 pending items and checks queue length. Small batches retain stable ordering.

## Validation

- 409 selected Rust tests passed. Five manual or device-dependent cases were skipped in that pass.
- Separate D3D12 checks exercised allocation, return and reuse at 32, 64 and 128 MiB. The GPU detiling result matched CPU output byte for byte. These isolated checks cover specific operations.
- 1,883 selected material shader stages translated from a local cache. Five compatibility tests passed against the packaged replacements.
- 104 launcher and integration checks passed on a test copy. GTX and high-end RTX selections were tested with synthetic hardware profiles. No physical GTX or RTX 5090 gameplay run was performed.

## Gameplay comparison

Use an identical save and camera route, fixed driver, console choice, resolution, upscaler, texture settings, cap and effects. Disable frame generation for base FPS. Warm each build and alternate at least three measured runs per build. Avoid changing options via F10 mid-run. In **Performance report**, compare matching startup settings and check **Diagnostics** for list processing, memory pressure and hitches. The VRAM number is the largest periodic sample. A true peak between samples can be higher. A hitch can involve multiple overlapping timing categories. Do not infer frame-time percentiles from interval-average FPS.
