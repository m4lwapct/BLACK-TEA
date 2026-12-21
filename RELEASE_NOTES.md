# BLACK-TEA 0.7.0 RC 5

This Windows preview keeps your current picture settings and the RC 4 shader format. Use the per-user Windows Setup executable, or extract the portable package into a new directory. Rerun Setup to repair or update an installed copy. Keep your previous build until you have verified your saves and runtime packages.

- Resolve upload addresses once for root SRVs and two descriptor paths. Append sequential allocations to the sorted index directly. Overlapping allocations retain the original first-match behavior.
- Keep the latest matching session with unchanged settings visible when a newer run contains F10 edits or a detected graphics or game fault. Show the flagged session separately. Keep RC 3 and RC 4 priorities distinct.
- Skip unreadable log files, avoid reopening each log during comparison, and stop flushing every following line after an access violation.
- Restore the previous status after leaving a settings transfer preview. Give quick relaunches distinct log names down to milliseconds.

**Known limits.** A prior game access violation and an earlier launcher hang have no confirmed root-cause fix. GTX support is experimental. GPU tests and shader replays do not establish an in-game FPS gain. The package is unsigned.

# BLACK-TEA 0.7.0 RC 4

- Pass upload blocks to command translation as owned batches. Avoid allocating and decoding a separate raw pointer per command. Use an address index on longer lists, retaining first-match behavior on overlapping ranges.
- Keep the regular reader count below 16 logical processors in Graphics. Prepare spare texture upload memory earlier without increasing the pool cap.
- Count actual high-draw frame intervals, including frames at or above 40 ms and 65 ms. Older session estimates are labeled separately.
- Isolate launcher rendering from the game's GPU process. Move window close requests and end-of-session save checking off the UI thread, skip minimized UI refreshes, and log dispatcher delays and process exits. Forced termination still requires confirmation.
- No changes to lighting, color, gamma, upscaling, sharpening or frame generation. A previous game access violation and a separate launcher hang have different signatures. Neither has a verified gameplay reproduction in this build.

# BLACK-TEA 0.7.0 RC 3

- Select FPS, Balanced or Graphics on Launch. The choice controls work distribution independently of image settings. Standard and Recovery remain under Stability.
- Drain independent texture reads before waiting on a busy reader. Preserve per-shard ordering, cancellation and upload publication order.
- Change the hot binding cache index without moving entire snapshots. Preserve all generation, resource and descriptor checks.
- Show the first unhandled game access violation in Diagnostics. A later breakpoint can be part of crash handling. The underlying game fault remains under investigation.
- Compare priorities separately and report median FPS and the share of frames over 40 ms in high-draw intervals. This build has no verified gameplay FPS uplift yet.

## Earlier releases

# BLACK-TEA 0.7.0 RC 2

- Adjust the scene-linear luminance filter for fine, repeating detail. Preserve the existing strength control, hue, alpha, local gain bounds and isolated highlight protection.
- Reuse the packed gloss channel and bypass redundant material lookups when all four reflection distances agree. Preserve the general path for custom buffer sizes.
- Use the copied data to pick complete texture levels after a partial read. Detect holes once for a single-slice mip chain. Never carry a mapping estimate across frames.
- Preserve the existing settings and include comparable RC 1 sessions in diagnostics. The core build identifier now identifies RC 2.

This is a candidate for in-game testing. Synthetic chart and isolated memory tests do not establish an FPS improvement.

# BLACK-TEA 0.7.0 RC 1

Windows x64 release candidate based on the 0.6.8 Focus renderer. This build retains its graphics and shader cache policies. The upstream core version and cache identity remain unchanged for compatibility.

- New launcher artwork, icon, navigation, presets and a circular shader counter.
- F9 opens the frame display page in the launcher. In game it cycles four views including a compact FPS counter. Choose a corner and distinguish base FPS from generated frames.
- F10 uses Display, Labs and Input tabs. The in-game pipeline meter now shows a continuous gradient with a progress marker.
- Preview a VODKA settings file, import selected picture values or export a portable .btlook file. Undo is available in the same session until another edit or launch.
- Keep existing saves, launcher preferences and optional runtime folders. Runtime packages, game data and user files are excluded from the distribution archive.

The older VODKA v0.7.2 source checks flag differences in the translator and root-signature inputs inherited from Focus. Some cross-fork caches can require a rebuild. The packaged replacement set matches the 182 reference files.

Release testing used isolated launcher fixtures, software rendering of the HUD, and a cached offline shader preparation run. In-game placement, frame generation telemetry and the live F10 menu still need gameplay verification. No frame-rate gain is claimed.

# BLACK-TEA 0.6.8

NVIDIA command translation test build.

- Start long, reused lists earlier and give large translation backlogs a bounded head start before the submitter starts waiting. Retain the original priority rules for required work.
- Calculate shader binding requirements once for each final pipeline. Visit active vertex slots in ascending order, preserving null holes and the full binding span. Avoid extra CPU references for inputs already held by the command list when no upload lock tracking is needed.
- Log early queue picks, early first chunks, inline work and worker wait time. No changes to rendering presets, shader files, resolution, DLSS or frame generation. Gameplay performance requires a recorded test.

# BLACK-TEA 0.6.7

NVIDIA heavy scene test build.

- Track the first occurrence of each exact shader write per submission. Keep all draw commands, refreshes, dynamic copies and queue dependencies.
- Batch write watch checks, reuse active scratch buffers and acquire lock stripes in ascending order without sorting.
- Limit ordinary idle tile cleanup per queue visit. Urgent mappings, destroyed buffers and pressure handling keep their existing paths.
- Report slow frames and preparation costs even when no hitch warning fires. Rendering defaults and shipped shaders are unchanged. In-game performance still needs a matched route test.

# BLACK-TEA 0.6.6

NVIDIA frame preparation test build.

- Skip full heaps in large geometry and fixed ray tracing pools. Preserve placement order and use a linear scan for small pools.
- Prepare up to one 4 MiB spare fixed heap on demand in a background worker when there is enough budget. Recheck demand before installing it.
- Reuse CPU scratch after ray tracing table uploads and avoid repeated linear searches in large barrier batches. Keep CPU fallback data if the upload fails.
- Log frame preparation stages and synchronous fixed heap creation time. Graphics defaults, shaders and render resolution are unchanged. Gameplay performance still needs a matched route test.

# BLACK-TEA 0.6.5

NVIDIA frame pacing test build.

- Index fragmented geometry buffers and preserve first-fit placement. Compact cards use 1 MiB sparse geometry mappings with unchanged virtual addresses, vertex data and draw counts.
- Keep the small-copy worker available during ordinary idle-memory trimming. Use physical budget headroom to control its reserve and track synchronous allocation time.
- Avoid temporary heap allocations for the five mapping arrays in short sparse batches. Preserve queue waits and resource retirement.
- Keep output resolution, texture detail settings, frame generation and shader cache inputs unchanged.

# BLACK-TEA 0.6.4

NVIDIA test build. Compare the same route with 2x frame generation enabled from launch in both versions. Keep Series X, Stable, the same upscaler and the same graphics options.

- Prepare small fresh copy heaps on a background thread with a 3 MiB spare ceiling. Reduce the size of heaps that can be stranded by a few surviving buffers.
- Start releasing unused cached textures earlier as available memory declines. Explicit cache limits still take priority.
- Remove intermediate refresh vectors, skip empty planning lookups and avoid redundant GPU write tracking lookups on the submitting thread.
- Preserve existing save locations, shader keys and picture settings.

# BLACK-TEA 0.6.3

NVIDIA test build. See [the comparison procedure](README.md#measuring-frame-pacing-and-vram-in-063).

- Keep unused contiguous ray tracing space outside the free-range tree. Remember failed fit bounds, skip full slabs and preserve first-fit placement. Skip looser buffer heaps once an equally good fit has been found.
- Separate whole-resource copies, short-range windows and uploads on compact cards. Small requests can use 2 MiB heaps when retained bytes substantially exceed live data. All placements still start in fresh, zeroed ranges.
- Give streamed geometry its own 16 MiB heaps on compact cards. Place full 4 MiB ray tracing slabs away from transient buffers. Near the VRAM target, retire unused mappings after 500 ms in batches of up to 64 per submission. Restore the normal two-second interval after headroom recovers. Queue ordering, retirement fences and texture detail policies are unchanged.
- Track two exact object references per recording cache bucket and reuse the large-batch priority index while workers share translation. Keep list submission order unchanged.
- Report frame-sampled VRAM peaks, minimum budget headroom, paired copy heap slack, inline translation and worker waits. Keep older periodic samples clearly labeled. No resolution, quality or scheduling preset changes.

# BLACK-TEA 0.6.2

Test build for NVIDIA. See [the comparison procedure](README.md#live-graphics-changes-in-062).

- Combine rapid upscaler edits, retire obsolete input textures and retry cleanup after GPU completion. Reuse compatible neural resources. Allow time for memory to become available during activation. Some intermediate frames can lack the new effect.
- Trim unused texture cache entries in steps during a graphics change. Release empty heaps under pressure. Separate local upload and GPU copy allocations on tighter budgets and allow smaller 4 MiB heaps when memory is stranded. Each buffer still gets a fresh range.
- Avoid redundant command payload initialization. Reuse submission scratch space, capture list state under one lock and share CPU-filled raw constant views within a recording until the next invalidation.
- Flush queued barriers before an indirect argument pass. Recovery checks unsplit compute dimensions on the GPU. Valid dimensions pass through unchanged. This check is a diagnostic measure and cannot prevent every device hang.
- Flag interrupted sessions, report copy heap occupancy and show memory and hitch measurements during graphics edits. Restart Adaptive measurements after changes.
- Retain the existing shader identity and release inputs. The VODKA 0.7.7 comparison informed selected changes. Its VSH5 migration, full slot reuse and profile-guided binary are outside this build.

No in-game FPS improvement or visual parity claim has been verified for this build.

# BLACK-TEA 0.6.1

- Cache up to 16 exact resource addresses per recording. A collision takes another reference. Pins remain valid until translation finishes or the recording is dropped. Reuse bounded scratch storage across handoffs.
- Capture closed command lists while assigning submission priorities. Preserve ordering, duplicates and the priority pass for open lists.
- Show the requested scheduler on Play and during launch. Display core confirmation when Adaptive starts. Distinguish an incomplete trial from a Serial decision.
- Record each policy’s p95 and report the last completed trial against Serial. Include busy hitches per minute and flag changes made through the in-game settings menu.
- Existing profiles retain their scheduler. Select **Enable Adaptive** and verify **Play • Adaptive** to run a trial. See the [comparison guide](README.md#adaptive-scheduling-in-061).

These changes leave rendering resolution, sampling, material settings and frame generation unchanged. An in-game comparison is still required to measure their effect.

# BLACK-TEA 0.6.0

This preview adds optional Adaptive CPU scheduling. Select **Enable Adaptive** on the Play page to try it. Existing profiles keep their current settings. See the [comparison guide](README.md#adaptive-scheduling-in-061) for the test procedure.

- Rotate between serial recording, two-part parallel recording for eligible phases and a hybrid that also handles short closed command lists inline. Keep the existing per-build and in-flight safeguards.
- Measure present intervals across three comparable rounds and fall back to serial recording on inconclusive results. Leave resolution, texture quality, shader variants and frame generation unchanged.
- Show the last decision and timing samples in Diagnostics and the performance report. Compare against previous Stable sessions with matching launch settings.

Adaptive is experimental. A frame cap, changing scene or GPU limit can mask any CPU savings. Switch back to Stable for visual issues. The timing tests do not establish an in-game FPS gain.

# BLACK-TEA 0.5.1

This Windows x64 preview focuses on NVIDIA RTX systems. Extract the entire Win64 archive into a new writable directory. Existing BLACK-TEA profiles and saves remain in the local application data folder. See the [setup guide](README.md#start-playing) for the required runtimes.

## Performance changes

- Cache up to 64 recently used texture identities per thread. Check the full canonical descriptor on every hit. Hash texture and buffer-view keys in words.
- Keep the validated pipeline file buffer alive during driver creation to avoid a second payload allocation. Shared caches stay read-only.
- Sort short translation batches on the stack. For large queues, index pending recordings before promotion and leave submission order unchanged.
- Limit card buffer heaps to 32 MiB through 6400 MiB of NVIDIA VRAM and 64 MiB above that through 12999 MiB. Baseline and Recovery bypass the override. Reclaim cold empty heaps and unused shadow copies sooner on constrained budgets.
- Add an experimental GTX path, optional native DLAA on Ultra and matching run comparisons with 0.5.0.

## PC presets

- Five PC presets offer a range from 720p with lower texture detail to 4K with full textures. Preview the changes, apply a preset and undo it before further edits or launch.
- A fresh setup chooses a starting point from the GPU, dedicated memory, system RAM and logical CPU count. On the presets page, a recent session on the same GPU can lower the recommendation.
- Explicit Series S and Series X choices remain independent. Series S presets stay at or below 1440p.
- Lower memory settings reduce the amount of unused arena memory kept for reuse and limit pipeline compilation concurrency.
- Game TAAU can run without the optional DLSS package. Choose a trusted runtime directory before enabling DLSS features.
- Verify installation now checks the D3D12 device and reports DXR 1.1 support. The standalone hardware check skips NVIDIA profile changes.

## Known limits

Frame caps are configuration values. Hardware coverage and real-world performance on entry-level GPUs still need gameplay testing. A warm cache cannot eliminate every compilation stall. Some changes to graphics settings require a renderer reset or a restart.

When comparing builds, use the same save, route, driver, output, console profile and graphics settings. Warm each cache separately and disable frame generation. Include the median base FPS, hitch count and VRAM pressure from the performance report. Remove personal details before sharing logs.

This independent fork is based on VODKA v0.7.5. See [credits](UPSTREAM.md) and [license](LICENSE). Game files, saves, caches and proprietary runtime packages are excluded.
