# Muninn 0.5.2 verification

## Windows packages

[Windows qualification run](https://github.com/Yosef13103/Muninn/actions/runs/51591291515) built commit `541752f737f1c4bfdec3ab72b486f9191ecdd685`. The only subsequent change on the release branch is this report.

1. The first disposable Windows machine verified both official 0.5.1 download hashes and checked the update worker's exit, upgrade and restart sequence with a fixture. It installed the real 0.5.1 Setup and upgraded that installation with 0.5.2. Registration, the destination's permissions, an unrelated file and the installed payload hashes matched expectations. Uninstall preserved the unrelated file. A fresh install on a substituted drive also passed.
2. A second disposable machine downloaded the archived files, verified the archive digest, receipt, source revision, version and both file hashes, then tested the portable and installed runtimes. Native capture initialization, libmpv and bundled OBS 33.0.3 preflight passed for both. The tests did not install optional certificate trust or grant Windows capture permissions.
3. A separate local check verified the archive and the two file hashes below. The capture DLL used for the final test runs matched the portable ZIP entry byte for byte.

| Asset | SHA-256 |
|---|---|
| Muninn-0.5.2-setup.exe | `65c5307d9e8b216d6ce00faeb88cc5c59aaeeb561f49249f00d09391d181d3bc` |
| Muninn-0.5.2-win-x64.zip | `032321998a044e353e027b02eebcb63a227295915ac225879d6aafe704a02e0c` |

## Personal Release regression suite

The final Windows 11 run covered all 4,468 discovered cases. **4,381 passed, none failed and 87 were skipped**. The opt-in hardware, interactive and account checks remained excluded. Nine UI and timing-sensitive classes ran serially (131 passed). The remainder ran with up to three test groups in parallel (4,250 passed and 87 skipped). Both groups used the same binaries and disposable data directories. Comparing test names and counts, including repeated names, showed no omissions or additional skips.

Earlier runs hit timeouts under concurrent UI and media workloads. A keyboard test also observed the 64-pixel Shift step instead of the ordinary 16-pixel step. The control reads live modifier state. That test passed on three separate repeats. No Windows crash or hang event explained the initial timeouts.

**Editor seek.** After reaching the end of a selected part, seek to an interior position and immediately press Play. An old decoder endpoint could make Play replace an accepted seek with a restart at the beginning of the part. In a 2–4 second selection with a seek to 3.1 seconds, 7 of 18 trials resumed near 2 seconds. After the fix all 18 resumed at the requested position. The ordinary restart at the next endpoint also worked in all 18. Three new cases cover stale decoder state with targets inside, before and exactly at the end of the selection.

Separately, a test could observe the previous frame before the decoder even started a queued seek. The playback test now observes a new restart event before checking position. The Auto Fit overlay test inspects the first changed geometry if the software renderer initially presents the previous geometry. Both retain their position or pixel assertions.

## Capture checks before packaging

These tests used isolated development builds. The measurements describe the tested hardware and scenes. They do not establish a latency guarantee.

- **Windows Graphics Capture on Windows 11.** A bordered test window painted a timestamp into each image. The first paint found in a saved replay after restore improved from a median of 1,348 ms over three trials to 43 ms over six trials. All six post-change saves succeeded. With a 14-second timeout, a save within the grace period succeeded and a save after expiration was refused. Restoring then started a new session. The packaged borderless route was outside this test.
- **Audio while held.** A continuous test signal remained present through a held image lasting about 9.6 seconds. The three overlapping saves ended within 5 ms of video. The early saves still contained about 42 ms of quiet at startup. A continuous signal cannot measure perceptual lip sync.
- **OBS game capture on Windows 10.** Truck Town and Freedoom ran at 3440×1440 with NVENC output at 2576×1080 and 60 fps. Ten final gameplay replays, including four saved while minimized, decoded with increasing timestamps, a maximum step of 17 ms and no detected black frames. Both games resumed motion after both restores. These runs used video only. Separately, four restores in two Steam truck simulator menus showed no short black flash with the 100 ms card extension. The menu tests did not exercise commercial gameplay or anti-cheat.
- **OBS pacing.** A separate test host deliberately missed one or two callbacks at a time. With the same omission schedule, missing slots in the saved video fell from 15 to zero, and the largest timestamp step fell from 50 to 17 ms. Both sessions still reported 20 missed source slots. A repeated picture preserves cadence but cannot recover unseen motion.
- **Discord.** Development checks covered a game-to-Discord window handoff during a call. The release retains the existing Windows audio requirements. The diagnostics indicate capture decisions and input activity. They cannot certify remote speech or voice synchronization. Experimental Windows 10 application-audio changes were excluded.

Only aggregate observations are included here. Clips, private diagnostics and profiles remain local.
