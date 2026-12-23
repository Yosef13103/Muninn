# Game capture and replay continuity

Base v0.5.0 (`7326cf4`). The code under test is `1f07aae`. Both machines used the same isolated native binary (SHA-256 `9F644FF46181572D1BE307FF5939210751FE55518EB7506FF8B42DE727BCBA9C`). Tests used disposable profiles and directly exercised the native graph. No deployed package was updated.

## Final test results

[Per-stream measurements for all 28 generated recordings](continuity.csv) include packet counts, last presentation time plus packet duration, largest packet step, AAC skip samples, quiet lead and interior quiet interval count. Group rows by encoder, scenario and run to reconstruct each recording. Times are rounded to milliseconds.

| Check | Windows 11, Intel QSV | Windows 10 build 19045, NVIDIA NVENC |
|---|---:|---:|
| Selected tests passed / skipped / failed | 1218 / 36 / 0 | 1218 / 36 / 0 |
| Rapid minimize and restore | 80/80 | 80/80 |
| Short pause and expired grace | 2/2 | 2/2 |
| Genuine off-screen loss invalidated buffer | yes | yes |
| Largest absolute A/V end difference, 6 manual stops | 15 ms | 21 ms |
| 2 full replays | 6 ms | 9 ms |
| 2 replays with 40 pause cycles each | 8 ms | 14 ms |
| 3 mid-session range saves | 5 ms | 15 ms |
| 2 stems plus playback mix | 7 ms | 5 ms |

The solution build had 121 warnings and zero errors. The test selection did not cover the whole solution. FFmpeg decoded the final files. Packet times increased, with steps up to 17 ms for video and 22 ms for AAC. No signaled AAC skip or interior quiet run of at least 10 ms was found. Some files beginning at capture startup had 16–45 ms of quiet at the beginning. All six mid-session saves were clear. End differences alone cannot establish lip sync.

## Reproduction and controls

1. Use a disposable data directory and a moving game window with a continuous 660 Hz tone. Capture the exact window with Windows Graphics Capture (WGC) at 640×360, 60 fps, HEVC without B-frames and 48 kHz AAC. Start replay buffering. Stop manual recordings while moving, while minimized and after restoring. Save the full replay. Repeat once.
2. Minimize and restore 40 times per run, twice. Check real frames resume and the owner and display remain bound. Move the window genuinely off screen and separately exceed the configured grace period. Both conditions must retire the graph. Never substitute a desktop picture.
3. Save three ranges after encoder startup. Use two generated sources at 660 and 880 Hz to test the playback mix and each stem separately. This fixture does not enable production process capture on unsupported OS versions.
4. From the repository root with FFmpeg and ffprobe on PATH, run `python tools/recording-qualification/check_replay.py first.mkv second.mkv`. The checker emits JSON lines in argument order and returns nonzero for a failure. It reads short fixtures into memory. It counts consecutive mono signed 16-bit samples of magnitude at most 3 for at least 480 samples. It flags quiet runs after sample zero, lead-ins over 50 ms and end differences over 22 ms. These are fixture thresholds. Real speech, game pauses, reordered video and other frame rates require different checks.
5. For the shutdown regression, query border access in a temporary WinRT apartment, start capture of a continuously presenting Direct3D 11 window, then restore or stop. Repeat with the caller holding an initialized STA or MTA and with the query omitted. Run the native lifetime probe and verify clean shutdown.

## Earlier comparisons and interpretation

- **Shutdown.** The release DLL faulted in 5/5 Direct3D variants, including tests without audio or saving. Removing the probe or retaining the apartment prevented the fault in controls. Uncached activation avoids keeping a factory beyond teardown. Five restore/stop variants passed with the earlier fix. A native access violation does not explain a historical UI hang without a crash.
- **Quiet pictures.** With no new WGC pictures, two original saves after 10 and 30 seconds ended at 4.871 seconds. An earlier patched run reached 15.034 and 35.339 seconds with decoded audio through the tail. The encoder can repeat the authorized picture without counting it as a new source frame.
- **Minimize and restore.** Earlier runs lost several seconds of audio. Keep the last game image and configured audio through the grace period. Delayed packets may complete dependencies without reopening publication. Require the original target, valid permission and a fresh keyframe on resume. A failed restore on cycle 30 showed a non-iconic window still parked at (-32000, -32000) with no monitor. Only an already paused and bound game may wait through that transient state. The cause of an older uninstrumented loss remains uncertain.
- **Stop and AAC.** Waiting for the mixer while admitting more pictures left 199 ms of extra video in one control. Freeze the stop boundary first and wait up to one second for encoded audio on every track. Copying encoder startup padding into a midstream file signaled another 1024-sample skip. Clear the copied AAC padding for the mix and stems.
- **Desktop audio.** The Windows 10 process-loopback input delivered zero-valued blocks before encoding, with 15–31 ms gaps in earlier recordings. The endpoint control eliminated the empty blocks in that run. Simple Desktop uses the default playback endpoint below build 20348. This can include audible recorder previews and omit sound routed elsewhere. Application-specific capture retains its original restrictions.
- **Review.** A delayed publication could cancel a pending refresh after combining three of seven cards. A controlled interleaving reproduced stale results before the fix. Defer and coalesce publication during recovery so the refreshed view shows five cards. The original intermittent incident had no trace establishing the precise ordering.

Two earlier windowed Freedoom demos retained the picture for about 2.42 seconds and resumed. These runs were video-only. Earlier Discord group probes delivered one drawable main tile through WGC and DWM. They provide no evidence about intelligibility, packaged consent, other participants or exclusive fullscreen. Keep recordings, raw logs, machine identifiers and private diagnostics out of this directory.

See the [follow-up audio, game, Discord and OBS measurements](audio-and-game-probes.md) for additional tests and remaining limitations.
