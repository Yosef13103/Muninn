# OBS game capture losing its target after restore

## What failed

In the [initial restore investigation](obs-restore-and-audio-timing.md), one session lost the target after pictures had already resumed. The earlier display check fix addressed frame pacing. This follow-up reproduced a terminal `WindowChanged` with a verified live target and running host. The original incident did not record the detailed reason, so its cause remains unproven.

At `4dab609`, the host checked for conflicting titles by measuring each caption and then reading it into a buffer sized for that measurement. If an unrelated caption grew between calls, Windows could return only its prefix. When that prefix matched the game title, the host reported `SelectorCollision` even though the other window never had that title. The owner was revoked, the replay buffer fell to zero video packets and the final save failed. No crash or actual target change was required. Restore gives a useful test sequence but the race can occur at any selector check.

The host now reads once with space for 2,048 UTF-16 code units, one extra unit to detect overflow, and a terminator. Longer captions cannot match. Ambiguous titles, target lifetime, window class and display checks still apply. Separately, closing the host's diagnostic stream no longer signals target loss. Standard output closure and process exit still retire the owner. There was no evidence of diagnostic stream closure in the reproduced failures.

## Reproduce or verify

1. Run the Personal Release tests filtered to `ObsExactSelectorTests` and `ObsHostProcessTests`. The hidden test window reports a stale length on demand. On the prior host, 18→30, 2048→2049 and 2048→3200 failed. The corrected host returns the full caption or rejects it. Equal lengths including 2048 are controls.
2. In an isolated lab, capture a synthetic moving Direct3D 11 window with the bundled OBS game hook, HEVC 640×360 at 60 fps, audio disabled. Save after four seconds, minimize for three seconds, restore and save after two more seconds.
3. Immediately after the resumed save, rapidly alternate hidden top-level window captions between an unrelated string of the game's title length and the full game title plus a suffix. Use a separate process. Stress runs used up to 12 hidden windows for about 3.7 seconds. Attempt the final save during the changes. Check target identity, host, owner, loss reason and retained packets. Stress intensity varied across runs, so use the deterministic tests above to isolate the cause.
4. As a negative control give one other window the exact title for 2.3 seconds. The source must be revoked and the final save refused. Also run seven minimize/restore cycles without competing titles and check content changes after restore.
5. For each successful run, use ffprobe to check strictly increasing packet PTS. Decode all three saves with FFmpeg `-xerror`, preserve frame cadence, compare decoded count to packet count and sample a fixed pixel after scaling to 16×9 gray over the last 60 pictures. Check native drop counters over the entire session separately. The last replay covers only part of the seven-cycle session.

## Paired measurements

| Platform | False losses before | False losses after | Normal restores after | Genuine duplicate rejected | Saves decoded after | Maximum PTS step |
|---|---:|---:|---:|---:|---:|---:|
| Windows 11, QSV | 1/7 | 0/3 | 7/7 | 1/1 | 12/12 | 17 ms |
| Windows 10, NVENC, secondary display | 2/3 | 0/3 | 7/7 | 1/1 | 12/12 | 17 ms |

Both patched systems completed ten positive restores each with no reported dropped frames or owner loss. The 24 saves exclude the deliberate duplicate controls. All had changing tails, with at least 17 distinct sampled gray levels. Across the seven-cycle sessions the host's cumulative content change counts rose from 16 to 100 and from 16 to 98 respectively. These are synthetic, video-only tests of the actual host and capture engine. They do not estimate field incidence or validate a packaged UI, exclusive fullscreen, Discord voice or new audio behavior.

The Personal Release build produced 123 warnings and no errors. The Windows 11 managed run passed 1,618 tests with 49 skipped. The Windows 10 focused run passed 150 with no skips.

### Tested binaries

SHA-256 of the matching lab binaries on both systems. These are not release package hashes.

| File | SHA-256 |
|---|---|
| Muninn.dll | `1B285960CA09DFFAB4799FF0E48DC2806FEB50629710E89BFF5475F72F2E2AB2` |
| Muninn.ObsHost.dll | `5CE9654D535918645EBEDFBE04A464D09CAE5280B599E0C74EE6CB1AF693873B` |
| MuninnCapture.dll | `861F292C014DF8B4A4AC92DB5975DDB72F9BE367192E38F0AA9B7E6F841F6BFE` |
