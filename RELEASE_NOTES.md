## BLACK-TEA 0.8.8 · Windows x64

- The renderer combines lighting probe weights in one exponential, skips redundant probe texture reads and avoids sampling rejected history. These changes keep the selected resolution, draw distance and sample counts.
- **Enhanced** sharpens glossy highlights on wet surfaces and clear coats and reduces trails when a reflection changes. **RAW** applies a stronger effect and gives more weight to the current frame. Both keep spatial filtering for glass. RAW may show more shimmer. Both modes can cost GPU time. Choose **Game** for the lowest reflection cost.
- **ANR SR** and **ANR RR** are in beta. Choose them from Home or Launch and confirm the optional SDK download on first use. Once installed, you can switch providers in F10. ANR 2× frame generation is optional.
- The Home portrait reacts to pointer movement and pauses during gameplay.

This build has no gameplay benchmark. Actual frame times depend on the GPU, scene and settings. Radeon support remains experimental. Game files and optional graphics runtimes are separate.

## BLACK-TEA 0.8.7 · Windows x64

[Windows installer](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.7/BLACK-TEA-Setup-x64.exe) · [Portable ZIP](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.7/BLACK-TEA-0.8.7-Win64.zip) · [Source](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.7/BLACK-TEA-0.8.7-Source.zip) · [SHA256 checksums](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.7/SHA256SUMS.txt)

- The red home screen puts play style, console profile and reflections next to one another. Launch options and game folder are in the bottom bar.
- Series S and Auto when running Series S now keep the game's shadow and ray-tracing structure settings. This addresses a potential cause of shadows disappearing on moving objects.
- All PC presets, play styles and console profiles start at **100% draw distance**. The old distance multiplier is gone. After upgrading, reapply a custom distance in World & effects if desired. Picking another preset resets it to 100%.
- Profiles vary surface detail, lighting, foliage, water and reflections. Enhanced and RAW are available across profiles. RAW can introduce noise.

Verified with automated settings and launcher tests. Shadow behavior in motion still needs in-game confirmation.

Game files and optional graphics runtimes are separate. Radeon support remains experimental.

## BLACK-TEA 0.8.6 · Windows x64

[Windows installer](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.6/BLACK-TEA-Setup-x64.exe) · [Portable ZIP](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.6/BLACK-TEA-0.8.6-Win64.zip) · [SHA256 checksums](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.6/SHA256SUMS.txt)

- **Launch → Quick settings → Console profile** now applies scene quality independently of output resolution. Series S keeps most effects Low and suspends Enhanced and RAW reflections. Series X increases surface detail. PS5 PRO+RT uses the Series X renderer with higher texture, lighting and shadow settings. It requires the same Xbox game files. Full Scene RT enables ray-traced sun and local shadows. Recovery uses Series X settings instead.
- **Launch → Play style** offers FPS, GIVE THE BEST and ULTRA. Balanced and Graphics selections migrate to GIVE THE BEST. In Auto, FPS uses the low scene profile and ULTRA uses Series X. Manual console selection stays in effect across styles.
- **Use more VRAM for textures** requests full mips, increases texture cache capacity and allows up to 40 texture upgrades per frame. It temporarily ignores custom card, streaming and cache limits. Windows memory pressure controls stay active. Leave this off if you experience stutter or memory pressure.
- **Launch → Setup** offers Download from GitHub and Search PC. D3D12 comes from Microsoft NuGet. Local search checks common game libraries, Downloads and runtime folders. Review matching packages before copying. The DLSS 5 model must be supplied locally.

Game files and optional runtimes are distributed separately. Radeon support remains experimental. Results vary by GPU and scene.

## BLACK-TEA 0.8.5 · Windows x64

[Windows installer](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.5/BLACK-TEA-Setup-x64.exe) · [Portable ZIP](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.5/BLACK-TEA-0.8.5-Win64.zip) · [SHA256 checksums](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.5/SHA256SUMS.txt)

- Choose **Auto**, **Series S**, **Series X** or **PS5 PRO+RT** under Launch → Quick settings → Console profile. Manual choices persist across changes to Play style and PC presets.
- **PS5 PRO+RT** uses the Series X renderer with up to 16× anisotropic filtering on eligible surfaces. It keeps your Scene ray tracing setting. It requires the same Xbox files and does not run PlayStation builds or PSSR.
- Graphics and Ultra improve texture filtering on angled surfaces. HDR noise reduction skips work on high-contrast edges. Texture transfers are batched and small buffers are separated under VRAM pressure.
- The launcher provides independent noise reduction and VRS controls. DLSS 5 model resolution and pass count are separate from frame generation.

Windows x64. Game files and optional graphics runtimes are distributed separately. Radeon support remains experimental.

## BLACK-TEA 0.8.2-rc.5 · Local test build

This build continues rc.4 with its existing shader translator, rendering priorities, shadow settings and material programs.

- Upscaling & FG now offers separate VRS and noise controls. VRS Auto follows FPS priority. Tier 2, viewport, history, coverage and material checks still apply.
- Balanced and Strong filter low-contrast luminance variations. Original keeps the rc.4 kernels and phase count. DLSS queries use at least 16 jitter phases with filtering enabled, or 32 when Ray Reconstruction is requested. FSR retains its own jitter and sharpening. The optional FSR output filter requires a compatible HDR target.
- Buffer uploads in Engine & HUD use the available VRAM budget. Matching object writes can send only the modified interval. Discard, ambiguous ranges and first use still upload the entire object. Queued restores the earlier upload policy.
- The renderer caches texture copy layouts and batches texture release checks. Asset resolution, shadow quality and draw distance are unchanged.
- The partial-update and phase-count policies were inspired by the [Clancy release notes](https://github.com/ka1qux/clancy-larp/releases). The changes here use this branch's own rendering and synchronization code. No performance numbers from other projects are assumed.

## BLACK-TEA 0.8.2-rc.4 · Private rendering test

- FPS mode keeps native shading at full rate during the first eight continuous reconstruction frames. Eligible high-resolution upscaling needs 64 frames. Smaller viewports, unknown sizes and interrupted history stay at full rate.
- Native HDR detail shares luminance differences between adjacent pixels. A low-contrast filter suppresses noise without a second full-screen pass. Scaled DLSS with Ray Reconstruction now uses the same narrow-edge protection as scaled Super Resolution.
- Reflection distance reconstruction rejects diagonal hits across a missing side and checks material edges on linear F0 inputs. This requires compatible Ray Reconstruction guides. Water settings above the PC catalog remain intact.
- Deferred command recording can schedule a previously warmed geometry pipeline at bind time. Logs count requests and pipelines already available on first draw. No extra wait is imposed on the draw.
- The session header records Game, Enhanced or RAW explicitly. The first settings apply reports actual launch overrides. Water reflection texture dimensions and the temporal ray grid can differ.

For an in-game comparison, keep the same output, reconstruction, frame generation and render priority. Try Enhanced in a separate run. A new build can require a first pipeline warm-up. No cache cleanup is required.

## BLACK-TEA 0.8.2-rc.3 · Private graphics and setup test

**Launcher hotfix** — Startup runtime checks now update the Play screen through the window dispatcher. Closing the window or changing the selected packages invalidates pending results.

This is a local test build. Install in a separate folder. Keep your normal game profile and leave GPU crash diagnostics enabled under Stability. For the first run use the same scene, frame generator, resolution and FPS focus as the failing session. Avoid changing options during that run.

- Play groups resolution, upscaling quality, frame generation and render priority. Find additional controls under RTX options and Saves & cache.
- Install missing checks packages for the current GPU and profile. Installed compatible publisher-signed libraries can be reused. Optional graphics download failures during Setup can be retried in the launcher.
- Fast is the default for unspecified offline preparation. Balanced remembers successful compute checks for the same adapter, driver, source and translated code. Full always rechecks. Initial gameplay can still compile pipelines.
- Frame Warp prepares its first DLSS-G distortion field on a worker. Slow recording, tagging, options and status queries have separate timing. Reduce latency is an optional profile.
- Enhanced mode retains filtering at higher reflection quality. RAW uses the same detail settings with the spatial filter disabled. Both require a restart.

- RX 6000 uses the standard root binding path for all profiles in this test build. The in-game resolution, frame generation and RT settings are unchanged. Performance may differ.
- RDNA2 skips primary gather with an unresolved acceleration structure and heap-based ray queries when the heap has no published top level. These temporary skips may affect the first frames. The crash report counts both cases.
- Recent AMD submission IDs are correlated with DRED counts. A list at zero has no observed progress. The listed shader labels describe recorded work only. This build is for investigating device hangs and has not been validated on the affected cards.
- Radeon direct ray queries now select a top-level structure already submitted or recorded earlier on the same command list. Unordered first builds are skipped. The renderer keeps outstanding generations alive.
- Radeon RT submissions keep the helper list boundary. The renderer orders pending transitions before DXR work and FSR dispatches, and adds a barrier between compute preparation and AMD acceleration structure builds.
- On Radeon, GPU crash diagnostics adds command markers for translated programs, ray tracing stages and FSR. This can affect timing. DRED is collected even when loss is detected while opening a submission prelude. Driver support determines what evidence is available.
- On GPU failure the launcher writes a local .gpu-crash.txt summary next to the original session log. Open Diagnostics > Open GPU report folder. Review the report and matching play log for personal paths before sharing them. Nothing is uploaded automatically.
- If the game exits without a summary, keep the matching play log. The last observed GPU operation is a clue, not definitive proof of the fault.

## BLACK-TEA 0.8.1 · Windows x64

- **NVIDIA** · Changes to HDR sharpening reduce repeated texture reads. The Native Mesh encoder handles more material layouts, with a fallback for other layouts.
- **Radeon preview** · Recognized RX 6000, 7000 and 9000 models can use Native Mesh. FPS mode checks hardware Tier 2 support, measured FSR dimensions and history before pairing pixels on selected opaque materials. Use the full-rate shortcut for comparison. Async Compute Auto now accounts for the board, dedicated memory and CPU topology.
- **Shader translation** · Selected materials and compute shaders can reuse constant-buffer values. The compiler limits how long it keeps those values live on Radeon.
- **Memory** · After a resolution change, the renderer gradually trims idle texture storage and retires stale alias views. Depth and motion copies stay alive while a submission or a frame generator still needs them.
- **Reports** · The session review recognizes 0.8.0 for comparison. Compare rendered frames at the same resolution and focus after shader preparation.

The first run can rebuild shaders. The build preserves saved settings. Radeon hardware performance and in-game FPS are still under evaluation.

## BLACK-TEA 0.8.0 · Windows x64

[Download the Windows installer](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.8.0/BLACK-TEA-Setup-x64.exe) · [Telegram channel](https://t.me/blacktea_vi)

![BLACK-TEA 0.8.0 launch screen](docs/black-tea/play.png)

### What's new

- The 3D portrait turns slowly while the Launch screen is idle. Drag it or use the arrow keys to rotate it. Double-click or press Home to center it. The pose and skyline reflect VRAM pressure.
- A Telegram invitation appears once per launch. Choose **Join on Telegram** to open the channel, **Copy link** to share it, or **Not now** to continue. Press Esc to dismiss. The launcher never subscribes you automatically.
- The performance report can compare version 0.8.0 with earlier release candidates, including RC25 through RC29.
- Version 0.8.0 keeps the RC29 renderer, selective VRS, shared upload buffer handling and compatible shader caches. You can keep your saves and graphics settings. AMD Radeon support remains experimental.

### Files

- **BLACK-TEA-Setup-x64.exe** installs the app in a folder you choose.
- **BLACK-TEA-0.8.0-Win64.zip** is the portable edition. Extract the entire folder.
- **BLACK-TEA-0.8.0-Source.zip** contains the matching source, scripts and tests.
- **SHA256SUMS.txt** contains SHA-256 digests of the three downloads.

Requires Windows x64 and the .NET 8 Desktop Runtime. Provide your own game files. Optional vendor runtimes are separate.
