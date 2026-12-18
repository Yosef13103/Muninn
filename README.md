<div align="center">

<img src="src/QuickClip/Assets/Brand/app-64.png" alt="Muninn" width="64" height="64">

# Muninn

**Never lose a memory.**

Instant replay, a clip library, and a video editor for Windows.

[Getting started](#getting-started) · [Features](#features) · [Contributing](CONTRIBUTING.md) · [License](LICENSE)

</div>

> Development preview. The first Muninn beta has not been published yet.

Muninn keeps the moments that matter without asking you to record every minute of your session. Save a replay, find it in your library, edit it, and share it from one application.

The name comes from one of Odin's ravens, traditionally associated with memory.

## Getting started

For the source preview, follow [Building Muninn](BUILD.md) first. From the checkout root, run `.\scripts\dev.ps1 -NoDevelopmentDiagnostics` to launch `bin\quickclip-personal\dev\Muninn.exe` with its development profile. Starting the executable directly can open your normal profile.

1. Follow Guided Setup to choose recording quality, audio, clip folders and permitted displays.
2. Enable Instant Replay when you are ready.
3. Press **Alt+F10** (customizable) to save a moment.
4. Find your clip, trim it, adjust audio and export or share it.

### Downloads

Installer and portable download links will appear here after the first approved release. There is no downloadable Muninn beta at this time.

## Features

- Game-aware instant replay and deliberate desktop capture.
- Searchable clip library with game and date grouping, collections, tags, favorites and recoverable deletion.
- Integrated playback and editing, including trim, crop, bookmarks and audio levels.
- Sharing profiles, size-limited exports, and visible media-job progress.
- Configurable shortcuts, camera, recording notifications, themes and guided setup.

## Compatibility

Muninn targets Windows 10 22H2 and Windows 11 on x64. Hardware and game compatibility vary. Automatic game capture tries OBS Game Capture first for authorized games. If fallback is permitted, Windows 10 skips Windows Graphics Capture (WGC). Windows 11 can try the game window with WGC. Desktop Duplication (DXGI) requires permission for that individual display and captures other visible content too.

Explicit game capture methods stay on the selected method. Explicit window WGC on Windows 10 shows the system capture border. A generated-window WGC check covers only that route. Gameplay, OBS and display fallback still need hardware qualification. Isolated application-audio capture is deferred.

## Privacy

Recording is opt-in. Capture sources and display permissions must be explicit. Whole-display capture can include other visible content. Clips are stored locally; sharing does not automatically upload them. See [Privacy](PRIVACY.md).

## Development

See [Building Muninn](BUILD.md). Contributions and reproducible bug reports are welcome. Please never include personal recordings, credentials or unredacted diagnostic logs.

## License and credits

GPL-3.0; see [LICENSE](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md). Upstream attribution and dependency notices remain part of the source distribution.
