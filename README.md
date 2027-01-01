# BLACK-TEA

**Keep your saves. Bring your picture settings. See what each frame costs.**

A Windows x64 launcher and rendering fork for NVIDIA and experimental AMD Radeon systems. Import VODKA saves, preview picture settings and reuse compatible shader caches.

**BLACK-TEA 0.8.8 · [Published Windows builds](https://github.com/m4lwapct/BLACK-TEA/releases)** · [Quick start](#start-playing) · [Migration](#moving-from-vodka) · [Build](#build-and-verify) · [Release notes](RELEASE_NOTES.md) · [Persian guide](README.fa.md)

![BLACK-TEA launcher with example settings](docs/black-tea/play.png)

### ANR beta

Move the pointer on Home to turn the portrait. Motion stops when the launcher loses focus, during gameplay and when Windows animations are disabled.

Select **ANR SR** or **ANR RR** on Home, under **Launch → Resolution & FPS → Upscaler**, or in **F10 → Picture and rendering → Upscaler**. Select another provider in the same list to switch back. Both are in beta. RR includes upscaling and uses SR if a frame lacks ray guides. The optional **2× FG** switch uses ANR for frame generation. **Off** restores your previous providers. Recovery skips ANR.

On first launch with ANR selected, confirm the optional 67 MiB download of the [Windows x64 native SDK 0.2.1](https://github.com/apex-compute/ANR/releases/tag/v0.2.1). The launcher verifies the archive and each model before installation. Launch once with ANR to make it available in F10. For an offline installation, extract the SDK and run the following command from the source directory.

```powershell
.\scripts\stage-anr.ps1 -SdkRoot C:\SDK\anr-sdk-windows-x64-0.2.1 -Destination .\dist\BLACK-TEA-Win64
```

### Console profiles in 0.8.7

- Choose a console profile, play style and reflection mode directly from Home. PC presets, console profiles and play styles start at 100% draw distance. Upgrading resets the previous scale once. To customize the distance, use World & effects or F10 after choosing a preset. Series S retains the game’s shadow settings.
- Enhanced doubles screen-space samples and both dimensions of water reflections within each preset, including Series S. RAW uses the same higher sampling with stronger specular highlights and shorter history.
- Choose Launch options for the full settings panel, or DLLs & setup to manage runtimes. Press Esc to return home. The Telegram invitation is available through Community.
- PS5 PRO+RT uses the Series X renderer. Reduced RT skips its ray-traced shadow overrides. Recovery uses Series X instead.
- **Use more VRAM for textures** requests full mips, increases texture cache capacity and allows up to 40 texture upgrades per frame. It temporarily ignores custom card, streaming and cache limits. Windows memory pressure controls stay active. Leave this off if you experience stutter or memory pressure.
- **Launch → Setup** offers Download from GitHub and Search PC. D3D12 comes from Microsoft NuGet. Local search checks common game libraries, Downloads and runtime folders. Review matching packages before copying. The DLSS 5 model must be supplied locally.

### Radeon crash investigation

See [test instructions](RELEASE_NOTES.md) for the diagnostic build and local reports.

### BLACK-TEA 0.8.1 · Native rendering and memory

The renderer now releases idle texture storage sooner during resolution changes and retries old depth and motion copies after the GPU releases them. Switching upscalers leaves active resources and the selected resolution intact. Shader preparation may run again on the first launch.

The Native Mesh binding path now handles more material layouts on RTX and runs on recognized Radeon RX 6000, 7000 and 9000 cards. Unsupported layouts use the general encoder. On RTX, native and scaled HDR sharpening share more input samples inside each group. On Radeon, FPS mode can use Tier 2 variable rate shading for selected opaque surfaces with FSR. Use the full-rate shortcut to compare fine detail.

### Interactive portrait and memory feedback

The 3D portrait slowly turns on the Launch screen. It pauses during gameplay and when the launcher is inactive. It respects the Windows animation setting. Drag the portrait or focus it and use the arrow keys. Double-click or press Home to center it. The glass rises and the skyline warms as memory pressure increases. The launcher stops polling when minimized or when the portrait is hidden.

**VRAM** with a percentage shows total memory used by all applications on a supported single NVIDIA device. **Game** shows a renderer allocation sample. If neither source is available, the launcher displays the installed capacity when known. The preview above uses demonstration values.

The launcher offers a [Telegram invitation](https://t.me/blacktea_vi) once each time it opens. Select **Join on Telegram** to open the channel or **Copy link** to share it. Press **Esc** or choose **Not now** to continue.

**PC presets** and **Transfer settings** sit beside the page title. **Review cache** opens a preview before any removal. The engine now keeps one reference per shared upload buffer within a batch and reuses pending retirement storage across completions.

### RC28 · City traffic and fine detail

Common mesh layouts now encode list offsets and constants directly. The NVIDIA cache worker checks for low available RAM during preloading and uses smaller operations once gameplay starts. Existing compatible caches and game settings are retained.

Scaled DLSS can use a verified title transparency input when the usual reactive mask is absent. The HDR filter adds limited contrast along low-contrast lines. Native DLAA retains its previous HDR shader.

Under **Upscaling & FG**, **Variable Rate Shading (VRS)** defaults to Auto. This follows FPS priority. On enables the same protected path with another priority. Off forces full-rate materials. The full-rate shortcut and Recovery take precedence. VRS can soften small surface detail and does not set shadow quality.

With VRS enabled on compatible Tier 2 hardware, one opaque program can use horizontal 2×1 shading after 64 continuous DLSS Super Resolution (NVIDIA) or FSR (supported Radeon) evaluations with at least 75% input resolution on both axes. It stays at full rate at lower inputs and while rebuilding history. Close the launcher and run `BLACK-TEA-Full-Rate.cmd` to test without material pairing.

The game profile and title shader compiler are unchanged. Existing compatible shader caches can be reused. No cache cleanup is needed.

Use an ordinary Play session for base FPS comparison. The optional GPU trace adds timing queries and barrier flushes. Compare trace results with other traced sessions.

### RC24 NVIDIA shader test

Two distant-detail pixel shaders now read textures directly per lane. Two vehicle material programs share byte offsets across related reads. These Rust compiler passes preserve the original texture choices, samplers and buffer bounds checks. Radeon takes its existing path. The first launch may recompile shaders.

Enable **GPU pass timing on next Play** to record GPU work by pipeline. CPU command submissions taking at least 16 ms get an additional worker timing breakdown for this run. The log also lists vehicle and distant-detail groups, including draws outside the top thirty. These groups measure entire draws. Their times overlap the existing rankings.

### RC23 rendering paths

The Rust renderer can retain read-only shader bindings across forward descriptor fills. It still checks the current roots and resource versions, and discards cached bindings on possible overlap. Two NVIDIA lighting shaders now use fixed iterations for probe evaluation. This build retains the RC22 translator and image settings.

### RC22 rendering paths

The Rust compiler reuses repeated integer operations in nearby shader code and narrows address calculations when the high bits cannot affect the result. The NVIDIA lighting shaders now use a fixed six-cell search with an unrolled outer loop. They keep the original sampling order and weights. The first launch may rebuild shader and pipeline caches. Keep your existing caches.

### RC21 rendering paths

The Rust shader compiler now removes unnecessary packing operations and evaluates finite half-precision literals at compile time. The two NVIDIA GI sampling shaders stop scanning after the last positive weight, preserving the original probe order and fallback. The first launch can rebuild the shader and pipeline caches. Keep your existing caches. No resolution, filtering or frame generation settings have changed.


RTX profiles outside Recovery can use a dedicated D3D12 encoder for eligible mesh, vertex and compute pipelines. The remaining rendering commands still go through the general renderer. DLSS and DLAA in linear HDR with RCAS selected and sharpening above zero can run Native Detail in place of the previous filter. Recovery returns to the general binding path and the original sharpening implementation.

Build with a Windows SDK containing DXC. Set the DXC environment variable to the compiler executable or put dxc.exe on PATH to embed Native Detail. A build without DXC falls back to the existing filter. No separate shader pack or cache cleanup is required.

The play log records cumulative native_mesh, native_vertex and native_compute bindings, general_binds and native_detail dispatches in each performance interval. Subtract two samples to see what ran in between. A binding can precede a later draw failure. These counters do not measure presented frames. Periodic shader_hits and shader_misses are cumulative translation cache counts. Compare snapshots to see how much work happened after startup.

| If you want to… | Start here |
| --- | --- |
| Continue a save | **Play → Saves & cache → Import from VODKA** verifies the copy and backs up existing progress. |
| Keep your preferred look | **Transfer settings** lets you review 18 supported choices before applying any. |
| Select a render mode | Choose **FPS**, **GIVE THE BEST** or **ULTRA** on Launch. |
| Check a stutter | **F9** shows base FPS and frame time. **Performance report** separates runs with live edits or detected faults. |

This preview requires a compatible copy of the game. It includes no game files, saves or proprietary runtime packages. RTX is the primary target. GTX support is experimental and depends on device features. A previous game access violation remains under investigation. Back up your progress before trying a new build.

## Start playing

1. Download **BLACK-TEA-Setup-x64.exe** from Releases. Compare its hash with **SHA256SUMS.txt** using `Get-FileHash .\BLACK-TEA-Setup-x64.exe` in PowerShell. Run Setup, review the download options and select **Install**. Choose **Open launcher** when ready. The portable alternative is **BLACK-TEA-<version>-Win64.zip**. Extract it to a new writable directory and run **BLACK-TEA.exe**. Both editions require Windows x64, an x86-64-v3 CPU, a compatible NVIDIA or AMD graphics driver, the Microsoft Visual C++ x64 runtime and the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Select **Game folder** and locate your own installation containing `game_scarlett_master.exe`.
3. Choose **Download from GitHub** under **Launch → Setup** to check and install recommended graphics files. A prior VODKA install is optional. To reuse an existing installation, select **Use local runtimes**. Use **System & logs → Verify installation** to check the result.
4. To continue from VODKA, close the game, confirm the save count and dates, then choose **Import from VODKA**. Use **Choose source** for another folder. Imports verify each file and back up existing saves. **Restore** returns to the previous snapshot. Only the supported title and default local account are accepted. Imports never write back to VODKA.
5. Keep **Reuse VODKA / LARP** enabled to read compatible cached shaders and pipelines. Some entries may need rebuilding. Press **Play**. **Stop game** requests a normal close. If the game is unresponsive for eight seconds you can confirm a forced exit, which can lose unsaved progress.

**Installed edition.** Setup uses Windows .NET Framework 4.8 and installs for the current user under `%LOCALAPPDATA%\Programs\BLACK-TEA`. For a new installation, use **Browse** to choose a different parent folder. Updates reuse the registered location. It checks for compatible local graphics packages. Missing Microsoft prerequisites and graphics downloads are optional during setup and require internet access. Microsoft installers may request administrator permission. If you skip them, provide the necessary runtimes before launching. Setup includes a Start menu entry and an optional desktop shortcut. Close the app and rerun Setup to update or repair it. Uninstall through Windows Settings → Apps. This leaves your saves, settings, backups, cache and separate VODKA installation in place. Setup is unsigned.

**Upgrading from BLACK-TEA** — keep the old application directory separate. Settings, saves, new cache entries, backups and logs stay under `%LOCALAPPDATA%\BLACK-TEA` by default. Existing users do not need to reimport saves. If you selected a custom core, point it to the matching executable or reset that override in **Files & mods**.

## Shader cleanup

Close games and offline preparation first. Use **Play → Saves & cache → Review cache** or **System & logs → Clear shaders**. Review each folder, select the sources to clean and choose a last-write cutoff. Seven days is the default. No folder is selected initially. The estimated sizes include only candidates. The tool verifies each file again before removal.

- Shared VODKA / LARP entries can be explicitly selected here. Normal gameplay still treats the external cache as read-only.
- Deletion is permanent. Cancel stops the remaining work. Locked, modified, linked and unrecognized files are skipped. Pipeline recordings, DirectStorage, drivers, saves and settings remain in place.
- Age is measured from the last write. It cannot prove a shader is obsolete. Cleaning a warm cache can cause recompilation and temporary stutter. Leave caches intact for performance comparisons.

## Scene ray tracing

**World & effects → Scene ray tracing** defaults to Hardware. **Reduced** keeps the structures required by shadows, indirect lighting and reflections. It requests distant light ray-traced shadows off for this session and disables DLSS Ray Reconstruction. Select Hardware and restart to restore your usual settings. Both modes require DXR 1.1. RC 10 profiles set to Off use Reduced automatically because disabling scene builds could leave shadows completely black.

## Render modes

Changes take effect on the next launch. Each style preserves your output size, upscaler, frame generation and cap.

| Play style | Effect during this session |
| --- | --- |
| FPS | Auto uses Low quality. Manual X and Pro keep more detail. Busy command lists start translating early. |
| GIVE THE BEST | Adaptive command batches, earlier texture preparation and a smaller extra VRAM reserve. |
| ULTRA | Higher surface and tree detail within the chosen profile. Pro adds higher volumetric lighting and more high-detail vehicles. |

**Home → Reflections** offers Game, Enhanced and RAW. Game follows the scene profile. Enhanced doubles the screen-space samples and water reflection dimensions for the chosen scene. Both Enhanced and RAW use a dedicated material response, finer lighting probes and motion-sensitive reflection history. RAW sharpens glossy surfaces more aggressively. It can show shimmer during motion. Both keep spatial filtering and can reduce render FPS. Relaunch after changing reflection modes.

### Frame generation

On RTX, select the upscaler, output and quality on Play. Choose the frame generator independently. **RTX options** holds the DLSS 5 model scale, Ray Reconstruction and MFG controls. Choose **XeSS FG** with DLSS, FSR or XeSS upscaling. Install **XeSS** from **System & logs** if the runtime is missing. On Radeon, use the separate **Upscaling** and **FG engine** rows. Restart the game after changing generators. Game TAAU does not provide the required inputs. The [Intel runtime](https://github.com/intel/xess/blob/main/doc/xess_fg_developer_guide_english.md) currently supports one extra frame per base frame on NVIDIA and AMD. A higher requested ceiling cannot force additional output.

For native RTX 40 generation select **DLSS FG** and **2x**. For experimental 3x or 4x, install **MFG** in **System & logs**, enable **MFG Unlocker**, choose the multiplier and keep the plug-in on **Follow game**. Enabling the plug-in turns off incompatible INT8 generation. RTX 30 and RTX 40 behavior depends on the driver and optional plug-in. Check **Diagnostics** after playing for the requested multiplier, the accepted setting and the last observed presentation count. A single sample can reflect a transition. A loaded DLL alone does not establish support.

Every mode now groups dirty memory pages by 2 MiB region. Each update records the 64 KiB timestamp and 4 KiB dirty bits together. Translation batches can grow when the worker is behind. These changes leave the selected resolution, render settings and FPS cap intact. Compare the **Render FPS** figure on F9 across runs with similar scene complexity. Generated pictures contribute to output FPS only.

[Telegram channel](https://t.me/blacktea_vi)

Applying the Ultra PC preset selects the new ULTRA mode. The default background worker defers sparse texture heap compaction when it has cached textures and enough room for the full streaming reserve. This applies only to budgets of at least 10 GiB with no active streaming pressure or DLSS transition. The existing hard limits remain in effect. The card memory log records cumulative deferred scan attempts (deferred_scans) and actual texture reuses (kept_reuse).

Stability keeps Standard and Recovery. Previous Fast and Adaptive scheduler selections migrate to Standard. Recovery remains opt-in. The performance report lists priorities separately for comparable launch profiles. RC 4 and later count individual frame intervals with at least 5,000 draws. FPS uses counted frames divided by the sum of those frame times. Slow frames take at least 40 ms and severe frames at least 65 ms. RC 3 and earlier use approximate five-second windows selected from one-second draw snapshots. Treat comparisons across these methods as estimates. A draw count cannot guarantee that two scenes cost the same. Actual gains require a comparable gameplay run.

## Moving from VODKA

**Launch → Transfer settings → Choose file** reads a local VODKA settings.ini or BLACK-TEA .btlook file. Compare the values before selecting the changes you want. Click **Apply selected** and confirm. Use **Undo transfer** during the same launcher session before launching or editing anything else. Cancel or leave the preview to discard pending selections.

The transfer supports 18 explicit choices for textures, draw distance, traffic, crowds, camera, post-processing, rain and sharpening. Automatic values, unknown entries, experimental keys, hardware-dependent features and paths are excluded. **Export profile** saves only supported values. Transfer saves and select a compatible shader cache separately on Launch.

![A sample settings transfer](docs/black-tea/transfer.png)

## Frame display

Press **F9** in the launcher to select the initial mode, screen corner, size, palette and pipeline meter visibility. In game, **F9** cycles FPS only, Timing, Full and Off. The large value measures base FPS. Timing adds frame time, a graph and 1% lows. Full adds longer-term statistics and available system counters. The generated frame rate appears separately when available. The launcher examples use simulated timing data.

**F10** opens Display, Labs and Input. Labs contains experimental controls whose results may vary. The launcher ring counts completed shader work. The separate in-game progress meter tracks the current pipeline batch.

![Frame display preferences and sample counters](docs/black-tea/frame.png)

## AMD Radeon preview

Use **System & logs** to install the verified XeSS package. Choose FSR or XeSS upscaling for motion and depth inputs. Select **XeSS** as the FG engine, choose **2x** and restart. The higher choices are ceilings only. [Intel documents one interpolated frame per rendered frame on non-Intel GPUs](https://github.com/intel/xess/blob/main/doc/xess_fg_developer_guide_english.md).

The Radeon Auto setting for async compute adapts the physical CPU core thresholds described by [KittyGasm](https://git.gtahub.st/QueenCatNip/KittyGasm-Mogasmic). Auto keeps overlap off below 8 GiB of reported VRAM. It otherwise needs eight performance cores on hybrid systems or twelve cores on uniform systems. On uniform CPUs, RX 6000 with at least 10 GiB qualifies at ten cores and RX 7000/9000 with at least 12 GiB at eight cores. Manual On and Off are available. Recovery takes precedence.

**Upscaling → FSR edge control** defaults to Gentle on Radeon. The engine now provides the render scale to material samplers before the first FSR frame when available. When FSR is active, Gentle caps sharpening at 0.2 and applies up to half a mip of detail correction to eligible tiled materials at lower render resolutions. Negative existing sampler biases are left alone. Manual restores the previous behavior. Restart after changing this option. It has no effect on the game TAAU path. For a visual comparison, hold the camera still and disable frame generation first. Then compare with generation enabled to isolate interpolation artifacts.

For a first test, install D3D12 from Setup. Open **System & logs → Verify installation** and confirm the expected adapter and DXR 1.1. Use **Balanced**, game **TAAU** and frame generation **Off** to start. Let preparation finish, then repeat one route after the cache warms. Try FSR separately after installing its package. For feedback include the GPU model, VRAM, driver, output resolution, base FPS, visible issues and whether a frame-time spike repeats. Review logs for personal paths before sharing.

Target hardware is RX 6000, RX 7000 and RX 9000 series with DXR 1.1. Check the adapter in System & logs. Start with frame generation off. New Radeon profiles use FSR if the verified package is available, otherwise game TAAU. Install FSR separately from System & logs and select it on Launch. XeSS is optional. Select the FG engine separately on Launch. XeSS accepts requests up to 4x, with the current Intel runtime limited to 2x on Radeon. Diagnostics separates requested limits, negotiated multipliers and measured output. NVIDIA plug-ins are excluded. The launcher keeps Radeon preferences in launcher-radeon.json alongside the original profile. Game saves are shared.

The Windows D3D12 path reads adapter capabilities before translation. Radeon uses a bounded CPU texture layout cache, branch normalization and guarded ray-query reads. The bundled shader-radeon directory is selected by default for both offline preparation and gameplay. A custom replacement directory takes precedence. Expect some shader preparation after changing builds.

Offline shader translation tests cannot confirm driver behavior. Please include your exact adapter, driver, selected priority, FSR mode, base FPS and frame times when reporting issues.

## PC presets

Open **PC presets** in the top bar. Select a card to preview the actual output and upscaler, then choose **Apply**. **Undo last preset** restores the previous settings until you change them or start a session. A fresh setup starts with the hardware recommendation. Existing configurations stay in place until you apply a preset.

![PC presets with sample hardware and no DLSS package](docs/black-tea/presets.png)

| Preset | Approximate VRAM | Maximum output | Base FPS cap | Texture detail | Draw distance | Crowds and traffic |
| --- | --- | --- | --- | --- | --- | --- |
| Minimum | 4–6 GB | 1280 × 720 | 30 | −2 mips | 100% | 50% |
| Light | 6–8 GB | 1664 × 936 | 40 | −1 mip | 100% | 65% |
| Balanced | 8–12 GB | 1920 × 1080 | 60 | −1 mip | 100% | 85% |
| High | 12–16 GB | 2560 × 1440 | 60 | Full | 100% | 100% |
| Ultra | 16+ GB | 3840 × 2160 | 60 | Full | 100% | 100% |

These are starting points. Actual frame rates and memory requirements depend on the scene, game build and driver. Lower tiers reduce working memory and compilation concurrency, which can extend warm-up. Crowd and traffic controls target game build 1.0.2.1. The lowest tier does not guarantee that a 4 GB card can run the game.

* **Auto tune** considers the detected RTX family, dedicated memory, system RAM and logical CPUs. If the last session matches the GPU and has at least six busy intervals, it can suggest one tier lower for sustained memory pressure or median FPS below 28. It never changes settings during play.
* In Auto, play style determines the underlying console profile. The output preview respects display limits.
* **Upscaling** uses DLSS on RTX when the model is present and verified FSR on Radeon when installed. Other configurations start with game TAAU. Reapply the preset after adding a runtime. Each preset starts with frame generation, DLSS 5 Neural Rendering, MFG and Ray Reconstruction off. It resets custom memory limits and model overrides. Save paths, controls and shader caches remain unchanged.
* **System & logs → Verify installation** checks runtime files and the graphics device. The native build requires an x86-64-v3 CPU including AVX2, Direct3D 12 feature level 12.0, enhanced barriers, Shader Model 6.6, Resource Binding Tier 3 and 32-lane waves. The check reports DXR 1.1 support separately. A preset cannot add missing device features.

## Change settings while playing

Press **F10 → Display → Neural Rendering (DLSS 5)**. Use Up and Down to move, Enter to edit, Left and Right to select On or Off, then Enter to commit. Adjust **Neural Rendering resolution** separately. A verified model, supported driver, hardware and an active upscaler are required. The in-game status explains any runtime rejection. F9 cycles performance views.

BLACK-TEA writes startup choices to the same settings.ini that F10 edits. Output resolution stays launch-only. Other settings have a timing label in the launcher. **Live** changes apply during play, **Reset** rebuilds render targets and may briefly pause rendering, and **Restart** takes effect on the next launch. The launcher reads the changes back after exit. It leaves unrelated comments and fields in place and retains a .black-tea.bak copy before replacing an existing configuration.

## Launcher guide

![Game and owned content](docs/black-tea/game.png)

| Section | Controls |
| --- | --- |
| Game & edition | 11 output sizes, window mode, HDR, game language, weather, skipping intros, automatic minimization, ultrawide and VSync. Enable Ultimate Edition and Vice City Pack only for content you own. |
| Upscaling | DLSS, FSR, XeSS, game TAAU, DLAA where supported, DLSS 5, Ray Reconstruction, generation backend, Reflex and sharpening. Some packages require separate installation. |
| World & effects | Draw distance, traffic, crowds, camera, field of view, motion blur, weather and post-processing. |
| Controller and Keyboard | PlayStation input, light bar, triggers, USB haptics, prompts, sensitivity and editable keyboard mappings. Importing an INI copies known values without modifying its source. |
| Engine | Renderer workers, GPU memory sharing, shader preparation, cache budgets, async compute and overlay colors. |
| Experimental | Search advanced title settings. Some have no confirmed effect. Change one at a time. |
| Files & mods | Isolated storage parents, replacement shaders, verified MFG and matching core locations. Native mods execute code. Enable only trusted files, including those in the mods directory beside the core. |
| System & logs | Save export and restore, local log filtering, runtime checks, Windows runtime packages and an optional NVIDIA profile action. Applying the profile changes driver settings. Package installs require network access and can replace files. |

The interface is English. This independent Windows build has no upstream binary updater or automatic administrator actions. Local storage changes do not migrate existing data. The original source folders stay available for manual import.

![Offline shader preparation with sample counts](docs/black-tea/prepare.png)

The **Shaders** button starts offline preparation. The progress meter uses the core's completed and total counts. Fast translates shaders, Balanced prioritizes previously used pipelines, and Full does the most startup work. The separate in-game gradient meter follows the current pipeline batch, so its total may grow as the game discovers more work.

## Material flicker and GPU hangs

Start with **Play → Saves & cache → Material fix → Targeted** and **Stability → Standard**. These settings apply with DLSS 5 on or off. They address separate rendering risks. A device hang alone does not identify a faulty shader.

* **Targeted** disables binding promotion for all stages in a matching graphics pipeline on NVIDIA. It uses the shader list and workaround from [obojeoboje's VODKA PR #2749](https://github.com/skuza-oss/vodka/pull/2749), revision 56399dd6c311259124724effa13b3101d91c8fb0. The first run may compile affected variants. Keep the existing cache.
* If clothing still flashes or turns black, compare the same scene with **Full**. This disables promotion globally and can require substantial compilation and affect performance. **Off** restores the original behavior.
* **Standard** keeps asynchronous compute and disables parallel recording for lighting and phase 11. **Recovery** uses a single queue and conservative submission order.
* After a device hang, use **Stability → Apply recovery preset**. This also selects Balanced at up to 1440p, a 40 FPS base cap and one lower texture mip. It turns off frame generation, MFG, DLSS 5, Ray Reconstruction, Boost and sharpening using DLSS when available and verified FSR on Radeon when installed. Other configurations start with game TAAU. This replaces your graphics selections after confirmation.
* **GPU pass timing on next Play** in Diagnostics records D3D12 timestamps for one run. This may lower performance. The trace summary ranks passes by the sum of their reported times across heavy intervals and displays their mean where observed. Overlapping queues and missing entries prevent adding these values into a frame total. GPU utilization, where available from the system NVIDIA driver, covers all apps on that device. The launcher reports it only for intervals where at least 80% of frames issued 5,000 or more draws. A long Reflex or Present wait can overlap GPU work.
* **Diagnostics** reads local BLACK-TEA sessions and VODKA logs. Inspect the error code, median FPS, hitches and fraction of memory samples at the VRAM budget. The graph shows the last 120 busy intervals. Hardware DRED is requested by default and may add overhead. Availability depends on the driver and device. Logs can contain personal paths. Redact them before sharing.

### Installing graphics packages separately

The launcher uses built-in downloads with per-package verification. Downloaded files remain pinned. For installed runtimes, selected NVIDIA, AMD and Intel libraries can also pass a publisher, architecture, component and version check. Streamline plugins must match each other. The Agility SDK, DLSS 5 model and third-party plugins still require known builds. Supply the DLSS 5 model separately. An accepted DLL may still be incompatible with a particular driver.

**Reduce latency** disables VSync and frame generation and uses the 60 FPS base cap. On RTX it enables Reflex Boost and disables Frame Warp and INT8. It may increase power, expose tearing or lower displayed FPS. Use Undo changes in the same session to revert this action.

Use **System & logs → Graphics package → Install selected** for D3D12 and any optional components you need. For a command-line installation, open PowerShell in the extracted folder and use the included upstream downloader. Review the script and the publishers' terms before installing any optional packages.

~~~powershell
.\scripts\get-runtimes.ps1 -Destination $PWD.Path -Components D3D12,DLSS,Streamline
~~~

Optional components include DLSSRR and MFG. The signed DLSS 5 model is separate. Use the runtime folder selector if it is already installed in VODKA. For DLSS 5 the selected dlss folder must contain compatible versions of nvngx_dlss.dll and nvngx_dlssnr.dll. The launcher retains the core's device, driver and signature checks. A detected file does not guarantee hardware support. On devices requiring an additional compatibility package the signed model alone may be insufficient. Use **F10** in game to inspect feature status. Leave optional features off when benchmarking raw frame rate. Fresh PC presets leave these effects off until you enable them. The MFG plug-in is optional for native frame generation.

## Build and verify

Install the Rust stable MSVC toolchain, Visual Studio C++ x64 build tools, Windows SDK with DXC and .NET 8 SDK. Set DXC to the x64 compiler path if it is not detected. Rust 1.96 and .NET 8 were used for this release. From the repository root in PowerShell run

~~~powershell
.\build-black-tea.ps1
dotnet run --project black-tea-tests/TeaTests.csproj -c Release -- --all-pages --preview "$env:TEMP\black-tea-test.png"
cargo test --locked --lib -p larp-game -p larp-core -p larp-pipeline -p larp-gpu -p larp-hle -p larp-shader -- early_mip_scale radeon_edges mips:: sampler:: mip_bias:: watch::tests:: fsr::dispatch_tests texture_layout_tests committed_triangle_reads amd_branches draw:: list::thin:: scene_window_ shared_ shader_cache:: pipeline::blobs:: config::tests policy::tests cardmem:: modules::xgamesave pipeline::host::tests pipeline::manifest::tests dlss::nr::tests texture_at_cache::tests poolheap::tests settings::menu::tests settings::tests pipeline::make::tests heaps::tests texheap::tests detile_gpu::tests hybrid_adapter_selection only_gameplay_without_xess_fg_loads_streamline adapter_filter_rejects --test-threads=1
~~~

To build the per-user installer from a fresh release folder, run the following in PowerShell on Windows. The installer uses the Windows .NET Framework compiler. The source checkout includes the installer guide and tests in the installer folder.

~~~powershell
Compress-Archive -LiteralPath .\dist\BLACK-TEA-Win64 -DestinationPath .\dist\portable.zip
.\installer\Build.ps1 -Portable .\dist\portable.zip
.\dist\BLACK-TEA-Setup-x64.exe --verify | Out-Null
if ($LASTEXITCODE) { throw "Setup verification failed" }
~~~

For an optional local translation check, close the game and use an existing pipelines directory containing created-pipelines.bin and created-shaders.bin. This check reads cache entries and translates matched stages in memory. Visual validation and FPS comparisons still require in-game runs.

~~~powershell
$env:BLACK_TEA_TEST_PIPELINES = "$env:LOCALAPPDATA\BLACK-TEA\cache\pipelines"
cargo test --locked -p larp-gpu --test black_tea_materials -- --ignored --nocapture
~~~

The WPF catalog is generated from the same Rust definitions as F10. Regenerate after changing core choices or default bindings.

~~~powershell
Push-Location black-tea
rustc --edition 2024 catalog.rs -o "$env:TEMP\black-tea-catalog.exe"
& "$env:TEMP\black-tea-catalog.exe"
Pop-Location
~~~

The build script requires an empty destination and defaults to dist\BLACK-TEA-Win64. The main entry points are black-tea/MainWindow.xaml and apps/larp/src/main.rs. The upstream launcher and its build scripts remain for reference. BLACK-TEA uses the WPF launcher.

With the optional -ReferenceArchive parameter, the build verifies the pinned [VODKA v0.7.2 reference archive](https://github.com/skuza-oss/vodka/releases/download/v0.7.2/vodka-win64.zip) and all 182 RC 5 baseline shader files. The Radeon directory uses the same files except for thirteen guarded DXR replacements built locally. Without the archive both sets use local build outputs. Different DXC releases can produce different bytecode.

~~~powershell
.\build-black-tea.ps1 -ReferenceArchive ..\vodka-win64.zip -Destination .\dist\verified
$env:VODKA_SHADER_REPLACE_DIR = (Resolve-Path .\dist\verified\shader-replace).Path
cargo test --locked -p larp-gpu --test v072_cache_compat -- disk_formats
~~~

The full upstream test checks historical v0.7.2 source identity. The Focus renderer retains different translator and root-signature inputs, so the translation_inputs, pipeline_keys, replacement_inputs and shipped_replacements comparisons can report differences. Do not rely on complete cache reuse across forks.

## Credits and distribution

The Radeon path adapts [VODKA 0.8.1](https://github.com/skuza-oss/vodka/tree/v0.8.1) under GPL-3.0-or-later. This includes the bounded CPU texture layout cache from joshdude/PengVIn (92932246), AMD plain branches (silverspell03), guarded committed ray-query reads (slashkeyvalue, vodka-rdna, FrancescoGrazioso, Vados2343 and LiquidChrist), and the FSR resource ordering fix (VGLALALA). [PengVIn](https://radicle.network/nodes/iris.radicle.network/rad%3Az2K8fticzSEZb5PF9YDFk2GHY3V3b) targets Linux. BLACK-TEA uses its own Windows D3D12 path.

Based on [VODKA v0.7.5](https://github.com/skuza-oss/vodka/tree/926b76cb0a931daeb6f8bf04cd99907f4ff2f1cf) and the work of [LarpCity contributors](https://github.com/larpcity/larp). Independent community project. No affiliation with NVIDIA, Rockstar Games or the upstream teams.

GPL-3.0-or-later. See [LICENSE](LICENSE) and [upstream credits](UPSTREAM.md). The binary package includes the original notices in licenses. Publish the exact corresponding source, build scripts and shader sources with each binary release. Keep game data, saves, logs, local settings, generated caches and third-party runtime packages out of the repository and release ZIP. Always package from a fresh build directory before the first launch.
