# BLACK-TEA 0.6.8 Detail

Launch BLACK-TEA.exe in the Detail folder. Light and Overlap remain separate. The launcher and its profile behavior are unchanged. Use the original Overlap executable to revert. The new path uses the existing linear HDR RCAS selection and strength. No settings changes are required for an installation already using that path. CAS, SDR, native and disabled sharpening keep their previous behavior.

## Rendering changes relative to Light

- Restore fine luminance transitions after DLSS using symmetric differences across seven samples per axis. The derivative rejects alternating single-pixel patterns. Outer taps distinguish a softened transition from a single hard step. Color scales with center luminance, with a bounded gain and no change to alpha. This works on existing samples. It cannot create extra polygons or raise asset resolution.
- Reconstruct the reflection hit-distance guide for exact 2x expansion. Center-aligned weights taper off across distance jumps. Misses stay separate. Other ratios retain nearest lookup with finite bounds. This only affects Ray Reconstruction frames with a compatible guide.
- Poll up to 32 incomplete placed textures each frame in FIFO order. Previously the same first 256 addresses could be scanned every eighth frame indefinitely. Queued and incomplete reads retain priority for another turn. No changes to the mip bias, anisotropy, residency budget, scene LOD or asset files.
- Keep Light's lighting and shadow fixes. See LIGHT.md for the base and upstream attribution.

## Offline D3D12 checks

The reference shaders were separately compiled from the original Overlap and Light sources on the same adapter. The test uses RCAS strength 0.1. All source patterns are synthetic. No gameplay screenshot or perceptual rating is implied.

### Reconstruction error

Three known color patterns were convolved with a separable [1,6,1]/8 blur and encoded as RGBA16F. These are root mean square errors in the green channel against the original linear signal, excluding four border pixels. Lower is better. The test checks the fixed channel ratios and alpha separately.

| Pattern | Blurred input | Overlap | Light | Detail |
|---|---:|---:|---:|---:|
| Oblique weave | 0.008102 | 0.007374 | 0.007376 | 0.002083 |
| Frequency sweep | 0.008806 | 0.007985 | 0.007986 | 0.003776 |
| Facade | 0.012531 | 0.011434 | 0.011451 | 0.005989 |

- For periods of 4, 5, 6 and 8 pixels at four subpixel phases, RMS contrast increased 6.7% to 22.4% over Overlap. The maximum spread in gain across phases was 0.00715. This is a spatial check, not a temporal gameplay test.
- All 31,744 nonnegative finite half-float levels were recovered exactly at the centers of constant patches. A hard step and an isolated bright peak were preserved. For a synthetic fog ramp scaled through 17 exposure levels the largest relative change to the mean was 0.00000761. The actual engine's weather, automatic exposure and bloom were outside this test.
- Maximum absolute error on a linear hit-distance ramp fell from 0.03125 with nearest copying to zero. The test also covered discontinuous planes, misses and non-finite inputs. A separate D3D12 test exercised the real conversion resource ring.
- All 1,024 queued test addresses were inspected within 32 batches while the first 256 stayed incomplete. This is a fairness bound in a controlled fixture. The play log did not establish that the queue had been saturated.
- 128 targeted CPU and shader compilation checks passed. Four hardware-only cases were run separately, plus GPU detiling parity and creation of 17 captured D3D12 pipelines for 15 shaders. The pre-existing texture-reader sizing test was updated to reflect the shared two-worker policy up to 16 logical processors and to cover larger CPUs and explicit overrides. Worker counts are unchanged.

## Reproduction

Run from the source directory on Windows with the build toolchain and a D3D12 adapter. Set TEA_REFERENCE_SHARPEN to the path to the comparison build's crates/larp-gpu/src/sharpen.rs file for the differential test. With the variable unset, the hardware test instead checks tiled versus direct output. For lighting capture only, set TEA_CAPTURE to an existing local pipeline capture directory.

```powershell
cargo test --locked -p larp-gpu --lib -- texevents:: mips:: sharpen:: rr:: mip_bias:: sampler:: shader_cache:: cube_views_require cube_array_srvs --test-threads=1
cargo test --locked -p larp-gpu --lib -- --ignored gpu_tiled_hdr_rcas_matches_default_byte_for_byte --test-threads=1 --nocapture
cargo test --locked -p larp-gpu --lib -- --ignored conversions_on_one_list_share_the_ring_heap_until_the_list_is_released --test-threads=1
cargo test --locked -p larp-gpu --lib -- --ignored hardware_read_drop_and_recovery_queue_only_allocated_textures --test-threads=1
cargo test --locked -p larp-gpu --lib -- --ignored hardware_read_partial_array_keeps_old_then_recovers --test-threads=1
cargo test --locked -p larp-gpu --lib -- --ignored gpu_matches_cpu_detile_byte_for_byte --test-threads=1
cargo test --locked -p larp-gpu --lib -- --ignored lighting_capture_on_hardware --test-threads=1
```

