# BLACK-TEA 0.6.8 Focus

Run BLACK-TEA.exe in this folder. Launch Spectrum in its own folder to revert. The launcher, profiles, exposure, texture bias, streaming policy, draw distance and sharpening strength are unchanged. See SPECTRUM.md for the previous shader inventory and earlier builds.

## Indirect mesh commands

The latest Spectrum log reported an indirect mesh command with one 12-byte record at offset 2,272 in a 32,768-byte buffer. Prism reported the same signature at offset 96. Across the 48 play logs reviewed, 21 matching warnings contained 16 distinct offsets. These are first warnings per signature, not exact counts of dropped commands. All recorded ranges passed address validation, and D3D12 accepted the command signature. The old warning lacked the pipeline key and the reason. It cannot establish the exact failure or prove any link to the unsupported shader inventory.

Depth-tested mesh draws can arrive before an asynchronous pipeline is ready, even with its blob on disk. A trial wait recovered none of 16 pending PSOs and sometimes took over 16 ms. It was removed. Focus checks once for a concurrently published result and never adds a new blocking wait to the draw. Instead, in normal automatic startup replay with sufficient memory, it ranks up to 96 additional recorded pipelines by previous use of their mesh program and pixel program with the same graphics state. It preserves the exact material, bindings and depth state. Extra resident pipelines can consume memory and add startup work. The runtime checks available memory again at worker admission.

Using an earlier local capture and later draw history, the 96 candidates matched 6 of 111 later eligible mesh pipelines. Hardware replay built all six matches and kept them available. This test measures partial coverage. It does not show how many live drops were prevented. The new warning includes a failure reason, frame number and the pipeline key when available. It is emitted once per signature and reason. A successful first use of a predicted mesh is logged separately.

## Texture detail

The linear HDR RCAS path adjusts how much contrast to recover from the local gradients, using the existing seven samples per axis. The correction stays bounded, preserves chromaticity and rejects alternating single-pixel patterns. It operates on visible detail after upscaling. It cannot change mesh LOD or retrieve missing asset data.

The D3D12 comparison used the Spectrum shader as the reference build, RCAS strength 0.1 and synthetic FP16 targets with a known unblurred signal. Lower root mean square error is better.

| Test | Spectrum | Focus | Error reduction |
|---|---:|---:|---:|
| Weave | 0.002083 | 0.001154 | 44.6% |
| Frequency sweep | 0.003776 | 0.001474 | 61.0% |
| Repeating facade | 0.005989 | 0.005728 | 4.4% |
| Fine lines at fractional offsets | 0.005106 | 0.002035 | 60.1% |
| Diagonal pattern | 0.004086 | 0.002433 | 40.5% |
| Change across one-eighth pixel shifts | 0.0011323 | 0.0008244 | 27.2% |
| Alternating single pixels | 0.042084 | 0.042084 | 0% |

The shift test compares sampled phases of a known signal. It does not measure video flicker or temporal reconstruction in play. All 31,744 flat FP16 centers were exact. The largest absolute mean shift among the synthetic texture bands was 0.0252%.

## Other checks

- 501 selected compatibility tests passed. 24 were ignored in that run. Eight dedicated hardware tests were run separately, including texture recovery, detiling, buffer reads, mesh replay and shader comparisons.
- The release executable recognized the NVIDIA GPU and prepared all 19,087 recorded shader containers, including 6 validated replacements. The full installation scan prepared 25,758 of 25,985. The 227 unsupported entries were unchanged from Spectrum.
- The final core contains the tested HDR shader. All 182 shader replacement files, launcher binaries and the D3D12 runtime match Spectrum. Offline QA used separate cache and data directories. No live gameplay comparison or FPS measurement was made with Focus.
