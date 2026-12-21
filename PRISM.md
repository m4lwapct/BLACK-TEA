# BLACK-TEA 0.6.8 Prism

Run BLACK-TEA.exe from the Prism folder. The launcher and profiles are shared with Detail. Launch the previous build from its own folder to revert. See DETAIL.md and LIGHT.md for the inherited rendering changes and upstream credits.

## Changes from Detail

- Correct D3D12 reads of three-float vectors that start on a four-byte boundary between twelve-byte elements. The previous fallback could return zero for valid data near the beginning of a buffer. The runtime now tries a typed byte-offset view of the existing resource after checking the span and device capabilities.
- On older runtimes, window heaps reuse two existing spare pages before the buffer. Fed heaps can reserve an additional 128 KiB per heap if native byte views are unavailable. If allocation fails, the original layout remains available. Older runtimes can still miss a view on a committed buffer without an alias heap.
- During 2x expansion of the Ray Reconstruction reflection distance guide, reduce mixing across changes in gloss or normal direction. This requires the shared Oct24 normal and gloss layout. Other layouts keep the previous filter. This does not enable Ray Reconstruction or change exposure, sharpening, texture bias, draw distances or render resolution.
- Shorten the missing Frame Warp runtime message to fit the F10 overlay.

## Local verification

The test system used an NVIDIA GeForce RTX 5070. No gameplay capture was used to evaluate the new build.

- Buffer reads matched all 41 expected float triplets on both the Windows and packaged D3D12 runtimes. Tests covered 35 distinct offsets from 36 play logs plus six boundary cases. Both heap paths passed on both runtimes. The packaged runtime also passed on a committed buffer. A separate address calculation test covered every four-byte start that fits a triplet in 4 MiB.
- In synthetic D3D12 comparisons against Detail, two neighboring hit distances of 16 and 17 previously became 16.25 and 16.75 across the test edge. Prism preserved 16 and 17 for both the gloss edge and the normal edge. These are intermediate guide values. Final image quality depends on the active rendering path and scene.
- Twelve hardware checks passed, including texture recovery and creation of 17 captured pipelines for 15 target shaders. Of the selected GPU library tests, 368 passed in isolation and three model-path checks passed when rerun with the normal Windows temporary directory. The shader library passed 287 tests with seven ignored.
- The fast offline preparation check reused 25,752 cached shaders out of 25,985. The same 233 unsupported shaders as in Detail were skipped. This check does not exercise gameplay or measure frame times.

Look for the first successful float3 byte view and the first reflection distance guide in the play log. The guide entry reports whether the input size matches the 2x path. Neither message is expected when its path is unused.
