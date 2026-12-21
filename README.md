# BLACK-TEA

**Keep your saves. Bring your picture settings. See what each frame costs.**

A Windows x64 launcher and rendering fork for NVIDIA PCs. Import progress from VODKA, preview individual graphics changes and reuse compatible shader caches. You can compare render priorities without changing resolution, texture quality or DLSS.

**[Download Setup for Windows x64](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.7.0-rc.5/BLACK-TEA-Setup-x64.exe)** · [Portable ZIP](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.7.0-rc.5/BLACK-TEA-0.7.0-rc5-Win64.zip) · [SHA-256 checksums](https://github.com/m4lwapct/BLACK-TEA/releases/download/v0.7.0-rc.5/SHA256SUMS.txt)

**[0.7.0 RC 5 · Public preview](https://github.com/m4lwapct/BLACK-TEA/releases/tag/v0.7.0-rc.5)** &nbsp; [Quick start](#start-playing) · [Migration](#moving-from-vodka) · [Build](#build-and-verify) · [Release notes](RELEASE_NOTES.md) · [Persian guide](README.fa.md)

![BLACK-TEA launcher with example settings](docs/black-tea/play.png)

| If you want to… | Start here |
| --- | --- |
| Continue a save | **Launch → Import from VODKA** verifies the copy and backs up existing progress. |
| Keep your preferred look | **Transfer settings** lets you review 18 supported choices before applying any. |
| Try a different render priority | Switch between **FPS**, **Balanced** and **Graphics**. Your picture settings stay in place. |
| Check a stutter | **F9** shows base FPS and frame time. **Performance report** separates runs with live edits or detected faults. |

This preview requires a compatible copy of the game. It includes no game files, saves or proprietary runtime packages. RTX is the primary target. GTX support is experimental and depends on device features. A previous game access violation remains under investigation. Back up your progress before trying a new build.

## Start playing

1. Download **BLACK-TEA-Setup-x64.exe** from Releases. Compare its hash with **SHA256SUMS.txt** using `Get-FileHash .\BLACK-TEA-Setup-x64.exe` in PowerShell. Run Setup, review the download options and select **Install**. Choose **Open launcher** when ready. The portable alternative is **BLACK-TEA-0.7.0-rc5-Win64.zip**. Extract it to a new writable directory and run **BLACK-TEA.exe**. Both editions require Windows x64, an x86-64-v3 CPU, a compatible NVIDIA driver, the Microsoft Visual C++ x64 runtime and the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Select **Game folder** and locate your own installation containing `game_scarlett_master.exe`.
3. Choose a trusted **Runtime folder** from a compatible VODKA installation or [install packages separately](#installing-graphics-packages-separately). The launcher checks file hashes and copies the required D3D12Core.dll locally. Run **System & logs → Verify installation** before playing.
4. To continue from VODKA, close the game, confirm the save count and dates, then choose **Import from VODKA**. Use **Choose source** for another folder. Imports verify each file and back up existing saves. **Restore** returns to the previous snapshot. Only the supported title and default local account are accepted. Imports never write back to VODKA.
5. Keep **Reuse VODKA / LARP** enabled to read compatible cached shaders and pipelines. Some entries may need rebuilding. Press **Play**. **Stop game** requests a normal close. If the game is unresponsive for eight seconds you can confirm a forced exit, which can lose unsaved progress.

**Installed edition.** Setup uses Windows .NET Framework 4.8 and installs for the current user under `%LOCALAPPDATA%\Programs\BLACK-TEA`. It checks for compatible local graphics packages. Missing Microsoft prerequisites and graphics downloads are optional during setup and require internet access. Microsoft installers may request administrator permission. If you skip them, provide the necessary runtimes before launching. Setup includes a Start menu entry and an optional desktop shortcut. Close the app and rerun Setup to update or repair it. Uninstall through Windows Settings → Apps. This leaves your saves, settings, backups, cache and separate VODKA installation in place. Setup is unsigned.

**Upgrading from BLACK-TEA** — keep the old application directory separate. Settings, saves, new cache entries, backups and logs stay under `%LOCALAPPDATA%\BLACK-TEA` by default. Existing users do not need to reimport saves. If you selected a custom core, point it to the matching executable or reset that override in **Files & mods**.

## Render priority

Choose one on Launch. **Balanced** is the default. These choices do not rewrite your PC preset, quality settings, frame cap, upscaler, DLSS, Reflex or shader preparation.

| Priority | What changes while playing |
| --- | --- |
| FPS | Start translation earlier on command lists with medium or long previous recordings. Extra handoffs can cost CPU time. |
| Balanced | Use the standard translation threshold and shared streaming budget. |
| Graphics | Start preparing the next texture upload arena earlier. On systems with at least sixteen logical processors, allow one additional reader, capped at five. Explicit thread overrides take precedence. Other systems keep the standard budget. This can help texture readiness, with no change to the detail ceiling. |

Stability keeps Standard and Recovery. Previous Fast and Adaptive scheduler selections migrate to Standard. Recovery remains opt-in. The performance report lists priorities separately for comparable launch profiles. RC 4 and later count individual frame intervals with at least 5,000 draws. FPS uses counted frames divided by the sum of those frame times. Slow frames take at least 40 ms and severe frames at least 65 ms. RC 3 and earlier use approximate five-second windows selected from one-second draw snapshots. Treat comparisons across these methods as estimates. A draw count cannot guarantee that two scenes cost the same. Actual gains require a comparable gameplay run.

## Moving from VODKA

**Launch → Transfer settings → Choose file** reads a local VODKA settings.ini or BLACK-TEA .btlook file. Compare the values before selecting the changes you want. Click **Apply selected** and confirm. Use **Undo transfer** during the same launcher session before launching or editing anything else. Cancel or leave the preview to discard pending selections.

The transfer supports 18 explicit choices for textures, draw distance, traffic, crowds, camera, post-processing, rain and sharpening. Automatic values, unknown entries, experimental keys, hardware-dependent features and paths are excluded. **Export profile** saves only supported values. Transfer saves and select a compatible shader cache separately on Launch.

![A sample settings transfer](docs/black-tea/transfer.png)

## Frame display

Press **F9** in the launcher to select the initial mode, screen corner, size, palette and pipeline meter visibility. In game, **F9** cycles FPS only, Timing, Full and Off. The large value measures base FPS. Timing adds frame time, a graph and 1% lows. Full adds longer-term statistics and available system counters. The generated frame rate appears separately when available. The launcher examples use simulated timing data.

**F10** opens Display, Labs and Input. Labs contains experimental controls whose results may vary. The launcher ring counts completed shader work. The separate in-game progress meter tracks the current pipeline batch.

![Frame display preferences and sample counters](docs/black-tea/frame.png)

## NVIDIA PC presets

Open **PC presets** in the top bar. Select a card to preview the actual output and upscaler, then choose **Apply**. **Undo last preset** restores the previous settings until you change them or start a session. A fresh setup starts with the hardware recommendation. Existing configurations stay in place until you apply a preset.

![PC presets with sample hardware and no DLSS package](docs/black-tea/presets.png)

| Preset | Approximate VRAM | Maximum output | Base FPS cap | Texture detail | Draw distance | Crowds and traffic |
| --- | --- | --- | --- | --- | --- | --- |
| Minimum | 4–6 GB | 1280 × 720 | 30 | −2 mips | 60% | 50% |
| Light | 6–8 GB | 1664 × 936 | 40 | −1 mip | 80% | 65% |
| Balanced | 8–12 GB | 1920 × 1080 | 60 | −1 mip | 90% | 85% |
| High | 12–16 GB | 2560 × 1440 | 60 | Full | 100% | 100% |
| Ultra | 16+ GB | 3840 × 2160 | 60 | Full | 100% | 100% |

These are starting points. Actual frame rates and memory requirements depend on the scene, game build and driver. Lower tiers reduce working memory and compilation concurrency, which can extend warm-up. Crowd and traffic controls target game build 1.0.2.1. The lowest tier does not guarantee that a 4 GB card can run the game.

* **Auto tune** considers the detected RTX family, dedicated memory, system RAM and logical CPUs. If the last session matches the GPU and has at least six busy intervals, it can suggest one tier lower for sustained memory pressure or median FPS below 28. It never changes settings during play.
* **Game & edition → Console profile** stays independent. Auto uses Series S through Balanced and Series X for High and Ultra. Manual choices and edition settings survive. The preview limits output to the primary display, with a 720p floor and a 1440p ceiling for Series S.
* **Upscaling** uses DLSS on RTX when the model is present and game TAAU otherwise. Reapply the preset after adding a runtime. Each preset starts with frame generation, DLSS 5 Neural Rendering, MFG and Ray Reconstruction off. It resets custom memory limits and model overrides. Save paths, controls and shader caches remain unchanged.
* **System & logs → Verify installation** checks runtime files and the graphics device. The native build requires an x86-64-v3 CPU including AVX2, Direct3D 12 feature level 12.0, enhanced barriers, Shader Model 6.6, Resource Binding Tier 3 and 32-lane waves. The check reports DXR 1.1 support separately. A preset cannot add missing device features.

## Change settings while playing

Press **F10 → Display → Neural Rendering (DLSS 5)**. Use Up and Down to move, Enter to edit, Left and Right to select On or Off, then Enter to commit. Adjust **Neural Rendering resolution** separately. A verified model, supported driver, hardware and an active upscaler are required. The in-game status explains any runtime rejection. F9 cycles performance views.

BLACK-TEA writes startup choices to the same settings.ini that F10 edits. Output resolution stays launch-only. Other settings have a timing label in the launcher. **Live** changes apply during play, **Reset** rebuilds render targets and may briefly pause rendering, and **Restart** takes effect on the next launch. The launcher reads the changes back after exit. It leaves unrelated comments and fields in place and retains a .black-tea.bak copy before replacing an existing configuration.

## Launcher guide

![Console profile and owned content](docs/black-tea/game.png)

| Section | Controls |
| --- | --- |
| Game & edition | Series S or X, 11 output sizes, window mode, HDR, game language, weather, skipping intros, automatic minimization, ultrawide and VSync. Enable Ultimate Edition and Vice City Pack only for content you own. |
| Upscaling | DLSS, FSR, XeSS, game TAAU, DLAA where supported, DLSS 5, Ray Reconstruction, generation backend, Reflex and sharpening. Some packages require separate installation. |
| World & effects | Draw distance, traffic, crowds, camera, field of view, motion blur, weather and post-processing. |
| Controller and Keyboard | PlayStation input, light bar, triggers, USB haptics, prompts, sensitivity and editable keyboard mappings. Importing an INI copies known values without modifying its source. |
| Engine | Renderer workers, GPU memory sharing, shader preparation, cache budgets, async compute and overlay colors. |
| Experimental | Search advanced title settings. Some have no confirmed effect. Change one at a time. |
| Files & mods | Isolated storage parents, replacement shaders, verified MFG and matching core locations. Native mods execute code. Enable only trusted files, including those in the mods directory beside the core. |
| System & logs | Save export and restore, local log filtering, runtime checks, Windows runtime packages and an optional NVIDIA profile action. Applying the profile changes driver settings. Package installs require network access and can replace files. |

The interface is English. This independent Windows build has no upstream binary updater or automatic administrator actions. Local storage changes do not migrate existing data. The original source folders stay available for manual import.

![Offline shader preparation with sample counts](docs/black-tea/prepare.png)

The **Prepare shaders** meter uses the core's completed and total counts. Fast translates shaders, Balanced prioritizes previously used pipelines, and Full does the most startup work. The separate in-game gradient meter follows the current pipeline batch, so its total may grow as the game discovers more work.

## Material flicker and GPU hangs

Start with **Launch → Material fix → Targeted** and **Stability → Standard**. These settings apply with DLSS 5 on or off. They address separate rendering risks. A device hang alone does not identify a faulty shader.

* **Targeted** disables binding promotion for all stages in a matching graphics pipeline on NVIDIA. It uses the shader list and workaround from [obojeoboje's VODKA PR #2749](https://github.com/skuza-oss/vodka/pull/2749), revision 56399dd6c311259124724effa13b3101d91c8fb0. The first run may compile affected variants. Keep the existing cache.
* If clothing still flashes or turns black, compare the same scene with **Full**. This disables promotion globally and can require substantial compilation and affect performance. **Off** restores the original behavior.
* **Standard** keeps asynchronous compute and disables parallel recording for lighting and phase 11. **Recovery** uses a single queue and conservative submission order.
* After a device hang, use **Stability → Apply recovery preset**. This also selects Balanced at up to 1440p, a 40 FPS base cap and one lower texture mip. It turns off frame generation, MFG, DLSS 5, Ray Reconstruction, Boost and sharpening using DLSS when available and game TAAU otherwise. This replaces your graphics selections after confirmation.
* **Diagnostics** reads local BLACK-TEA sessions and VODKA logs. Inspect the error code, median FPS, hitches and fraction of memory samples at the VRAM budget. The graph shows the last 120 busy intervals. Hardware DRED is requested by default and may add overhead. Availability depends on the driver and device. Logs can contain personal paths. Redact them before sharing.

### Installing graphics packages separately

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
cargo test --locked --lib -p larp-core -p larp-pipeline -p larp-gpu -p larp-hle -- draw:: list::thin:: scene_window_ shared_ shader_cache:: pipeline::blobs:: config::tests policy::tests cardmem:: modules::xgamesave pipeline::host::tests pipeline::manifest::tests dlss::nr::tests texture_at_cache::tests poolheap::tests settings::menu::tests settings::tests pipeline::make::tests heaps::tests texheap::tests detile_gpu::tests hybrid_adapter_selection only_gameplay_without_xess_fg_loads_streamline adapter_filter_rejects --test-threads=1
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

For an exact match to the upstream replacement shader hashes, supply the [VODKA v0.7.2 reference archive](https://github.com/skuza-oss/vodka/releases/download/v0.7.2/vodka-win64.zip) with the optional -ReferenceArchive parameter. The build verifies the pinned archive and every replacement in crates/larp-gpu/tests/v072_cache_compat.rs. Only the 182 allowlisted open-source shader outputs are read. The core stays on the v0.7.5 source base. Omitting the archive compiles replacement shaders locally and DXC versions can produce different bytecode.

~~~powershell
.\build-black-tea.ps1 -ReferenceArchive ..\vodka-win64.zip -Destination .\dist\verified
$env:VODKA_SHADER_REPLACE_DIR = (Resolve-Path .\dist\verified\shader-replace).Path
cargo test --locked -p larp-gpu --test v072_cache_compat -- disk_formats replacement_inputs shipped_replacements
~~~

The full upstream test checks historical v0.7.2 source identity. The Focus renderer retains different translator and root-signature inputs, so the translation_inputs and pipeline_keys comparisons report differences. Do not rely on complete cache reuse across forks.

## Credits and distribution

Based on [VODKA v0.7.5](https://github.com/skuza-oss/vodka/tree/926b76cb0a931daeb6f8bf04cd99907f4ff2f1cf) and the work of [LarpCity contributors](https://github.com/larpcity/larp). Independent community project. No affiliation with NVIDIA, Rockstar Games or the upstream teams.

GPL-3.0-or-later. See [LICENSE](LICENSE) and [upstream credits](UPSTREAM.md). The binary package includes the original notices in licenses. Publish the exact corresponding source, build scripts and shader sources with each binary release. Keep game data, saves, logs, local settings, generated caches and third-party runtime packages out of the repository and release ZIP. Always package from a fresh build directory before the first launch.
