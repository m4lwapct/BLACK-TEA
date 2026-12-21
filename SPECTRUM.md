# BLACK-TEA 0.6.8 Spectrum

Run BLACK-TEA.exe in the Spectrum folder. To revert, launch Prism from its own folder. The two builds share the launcher preferences. Spectrum preserves the exposure, sharpening strength, resolution, quality presets and game files. See PRISM.md, DETAIL.md and LIGHT.md for the inherited changes.

## What the 233 skipped containers were

The inventory in [Spectrum-shaders.csv](Spectrum-shaders.csv) covers every entry skipped by Prism's fast scan on this installation. The local capture contained 84,067 pipeline records referencing 19,087 distinct container IDs across sessions. A pipeline record proves creation only. Compute dispatches are excluded from the draw history.

| Count | Contents | Recorded references | Handling |
|---:|---|---:|---|
| 195 | Standalone geometry programs in shaders.rpf | 0 | Translation of this stage remains unsupported. A position and texture-coordinate signature alone cannot establish geometry or material behavior. |
| 29 | Containers in the Xbox FidelityFX upscaler module | 0 | These contain ACCC and a root signature, with no DXIL part. This run used DLSS. |
| 3 | One vertex and two pixel containers embedded in the executable | 0 | DXIL headers are present. The native decoder returns no programs. |
| 5 | Shadow ray tracing at full, half, quarter, eighth and adaptive resolution | 5 | The native translator refuses a descriptor read as data. The existing compute replacements provide ray queries and resource bindings. |
| 1 | Projected decal resolve | 1 | The divergent group barrier is unsafe to translate for two host waves. The existing replacement handles the tile. |

Prism loaded the six replacements during play. Its fast offline preparation stopped at the translation error. Spectrum now checks the same interface, bindings and replacement bytecode as the gameplay path before reporting recovery. Failed replacements still count as skipped. The raw translation cache remains separate. No synthetic shaders were added. The other 227 containers remain unsupported and could matter in a different workload.

### Fast preparation results

| Scope | Prism prepared | Spectrum prepared | Spectrum skipped |
|---|---:|---:|---:|
| Game folder | 25,752 / 25,985 | 25,758 / 25,985 | 227 |
| Recorded shader containers | 19,081 / 19,087 | 19,087 / 19,087 | 0 |

Both Spectrum runs reused the same existing cache source in isolated working directories. Six replacements were validated in each. Fast mode does not exercise every pipeline on the GPU.

## Reflection guide

On the shared Oct24 and gloss layout with squared F0 encoding, use the decoded reflectance to limit mixing across a material boundary even when gloss and normals agree. Small variations keep their interpolation. For exact 2x expansion, exclude a diagonal contribution when both adjacent samples are disconnected from the current hit. Other scale ratios keep their previous sampling. This runs only when Ray Reconstruction receives a suitable distance guide.

## Local results

- The previous Prism play log spanned 20 minutes 36 seconds. Both Prism paths were active. The first guide was 984 by 552 for a 1968 by 1104 render. The startup cache report showed 24,963 hits and zero misses. The 239 periodic reports rounded missing-pipeline drops per frame to zero. A separate warning recorded a dropped indirect mesh command without enough state to diagnose its cause.
- There were 34 hitch warnings, including a 5.598 s gap around the first DLSS evaluation. After the first 90 seconds, 22 hitch warnings remained. The maximum in complete timing windows after that cutoff and before the last five seconds was 90.3 ms. No evidence connects these events to the 227 unreferenced containers.
- Hardware replay built all six compute pipelines. Prepared bytecode matched the live replacement for each one. The lighting test also created 17 pipelines for 15 target shaders.
- A D3D12 readback of 20,480 synthetic guide pixels matched a scalar reference within 0.000002. Prism mixed a test reflectance edge to 16.25 and 16.75. Spectrum retained 16 and 17. Across two separated corners the previous 16.1 became 16. Small reflectance changes retained 16.25 and 16.75. The earlier gloss and normal edge tests still passed.
- All 28 selected preparation tests, 380 selected GPU library tests and 287 shader library tests passed. Hardware tests were run separately. These were offline checks on one NVIDIA GPU. There was no gameplay A/B capture, visual rating or FPS comparison of Spectrum.
