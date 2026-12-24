# Capture lab archive for Muninn 0.5.1

This branch preserves the small source files used alongside the [published results](../../../docs/recording/verification-0.5.1.md). The release tag contains the product, native tests, release checks, replay checker and cue measurement tool. The material here is an archive of additional fixtures. Keep working directories, logs, recordings and binaries out of Git.

## Layout

- Pulse.cs is a WinForms test window. Run without arguments for manual use. Space alternates motion and stillness, and Escape closes the window. Automated mode reads mode.txt and uses a local tone.wav.
- obs-test contains the C# test targets, observers, rapid caption probe and packet audit. Use a separate scratch directory with a sibling repo containing the built Personal tests. Compile one observer project at a time, since each produces a test assembly named Muninn.Tests. Never replace the actual test assembly. Use a private app directory containing the matching Muninn assembly, capture engine, FFmpeg and bundled OBS runtime. Set MUNINN_DATA_DIR to the absolute profile directory beside app and isolate all temporary and profile paths.
- The R observer uses Quick Sync and checks RestoreGame.exe. J uses NVENC and checks SideCheck.exe on the secondary display. Long.cs and SideCheck.cs contain the moving Direct3D fixtures. The observers pin their original builds by SHA-256. Independently verify a locally rebuilt target before updating a pin. Never disable the target or profile checks. The default trial is video only. The original Quick Sync observer also has a tone option that enables desktop audio. Use it only with explicit permission on an isolated machine.
- Run the caption control from the scratch directory with a unique log name. See [caption race](../../../docs/recording/obs-windowchanged.md) for timing and the deliberate duplicate control. audit.py reads trusted local logs and invokes ffprobe and FFmpeg on their associated files. Pass log basenames without extensions. Use ordinary Python with assertions enabled.
- sync-lab contains the paired timing probe sources and offset analysis. The probes can play test tones. The offsets scripts expect generated cue media and timing logs as described in [the timing investigation](../../../docs/recording/obs-restore-and-audio-timing.md).
- The archived staging workflow is inert text. It references a historic artifact and draft. Do not use it to publish a new release.

## Checks

[Installer and actual upgrade](https://github.com/Yosef13103/Muninn/actions/runs/51419574585) · [Runtime checks](https://github.com/Yosef13103/Muninn/actions/runs/51421598077) · [Asset verification and transfer](https://github.com/Yosef13103/Muninn/actions/runs/51428434434)

The accompanying CSV records synthetic video-only checks for the final build. The 17 ms column values are maximum packet presentation intervals in each saved range. Tail levels count distinct luma values at a fixed downscaled pixel across the final 60 frames. Raw test media and machine-specific logs stay local.
