# BLACK-TEA 0.6.8 Light

Light is a separate build of Overlap. Use BLACK-TEA.exe in the Light folder. To return to Overlap, use its original executable. Both read the same existing profile. Light leaves the launcher, presets, render scale, sharpening strength and queue policy unchanged.

## Rendering

- Six distant light sampling sites use cube arrays, with bounds checks on the host view. This covers surface, mist and underwater lighting.
- Shadow atlas sampling follows console point rounding for the affected pyramid. The sun tile shader packs two four-bit fields independently.
- Three shadow mask programs, including hair and ray-traced shadows, preserve uniform data across both Wave32 halves. Reductions still use both halves.
- Keep shader reads on the correct side of barriers. Use the conservative shared-memory exchange path by default to avoid reflection artifacts.
- Map linear HDR into a logarithmic working range in RCAS and CAS. Small-signal series preserve very dark inputs. This stage runs before display mapping. The SDR path is unchanged.

## Offline validation

The same D3D12 RCAS test used strength 0.1 and compared the centers of constant 3 by 3 patches spanning all 31,744 nonnegative finite FP16 values. Results are linear values in the processing buffer. They do not measure display brightness or the visibility of the change in a game scene.

| Measurement | Overlap | Light |
| --- | ---: | ---: |
| Output for input 65,504 | 4,996 | 65,472 |
| Maximum distance from input in FP16 steps | 3,870 | 1 |
| Exact patch centers | 8,076 | 12,371 |

Direct and tiled RCAS produced identical bytes. A separate hardware test built 17 captured D3D12 pipelines covering 15 target shaders without replacements. All six distant light shaders had one cube array descriptor each. This checks pipeline creation only. No live gameplay comparison was made.

- Shader library with Microsoft DXIL validator 1.8.2502.11 passed 287 tests, with 7 ignored. SDK validator 1.6 rejected the same rectangle geometry fixture in both builds.
- 23 targeted GPU library tests passed with a short temporary directory. The two hardware tests ran explicitly. Seven cache tests had failed with the sandbox's long default temporary path.
- Fast preparation produced 25,752 validated entries out of 25,985 candidates. The same 233 entries were skipped as in the previous scan. This does not precompile every driver pipeline.
- The hardware tests use the filters `lighting_capture_on_hardware` and `gpu_tiled_hdr_rcas_matches_default_byte_for_byte` with `cargo test -p larp-gpu --lib -- --ignored <filter> --test-threads=1 --nocapture`. The first requires TEA_CAPTURE pointing to an existing local pipeline capture. Keep captures and caches private.

## Source and credits

Based on BLACK-TEA Overlap and VODKA 0.7.5. Selected GPU and shader fixes were adapted from [VODKA 0.8.1](https://github.com/skuza-oss/vodka/tree/da4549a766325faecbd58d7c0b830b1614d2b44b) under the project GPL terms. See LICENSE, UPSTREAM.md and the individual source notices. Credits include PandaChanMan #1221, motixo #1850, @frizzynero (nerofrizzy/Whiskey v0.1.1), larp-more-better #4426 via recompdev/tequila 49973e7, @HombaGay420 #2835 and the VODKA contributors for the HDR transform. Light adds small-signal handling and hardware regression tests.

