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
