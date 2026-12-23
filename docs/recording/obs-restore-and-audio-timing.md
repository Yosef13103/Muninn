# OBS restore and audio timing

Code under test was `b9bffa4` on the [capture continuity branch](capture-replay-continuity.md). Both systems used matching native, managed and bundled host binaries. The native DLL SHA-256 was `861F292C014DF8B4A4AC92DB5975DDB72F9BE367192E38F0AA9B7E6F841F6BFE`.

## What changed

The native OBS display check treated a momentary absence of a monitor as a reason to wait up to another 250 ms. After a restore, the window could be back on the correct screen for most of that interval. In a controlled run the producer kept publishing, the consumer logged over 100 waits for display verification in individual five-second intervals and the producer reported no unhooks or pending hook checks. A scripted display probe reproduced the delay without a graphics device.

On the first monitor return, the worker can now repeat the full check immediately. It still verifies the specific granted physical display and rejects clones. A second transition inside the interval cannot trigger repeated extra enumerations. Capture waits while no monitor is available. The worker ends the lease on a confirmed display mismatch or expired grace. No synthetic video packets fill the gap.

The managed observer can defer one check for a previously minimized, verified OBS game still parked at the Windows minimized coordinates during restore. The existing display grant must still be valid and the owner, host and native source must be current. There is no new authority to start a graph or save a clip.

A previous cold run lost its source with `WindowChanged` after showing motion again. That terminal loss did not recur here. It cannot be attributed to the frame delay alone. New diagnostics report owner state, revocation, host exit and a fixed failure category when available. No target titles or process paths are needed. A test also checks that startup deadlines cannot expire a held owner.

## Reproduction

1. Run a disposable Direct3D 11 flip-discard window on one explicitly granted screen. Use the bundled OBS 33.0.3 trial host with pacing diagnostics. Encode 640×360 HEVC at 60 fps, keep 30 s in the replay ring, and request 25 s on each save.
2. Record motion for four seconds and save. Minimize for three seconds, restore and save two seconds later. After another three seconds, repeat six times with two seconds minimized and three seconds restored. Save again. Check target lifetime, host state, session continuity, missed slots and resumed visual changes.
3. For the forced case, place the **test window only** at (−32000, −32000) for 16 ms immediately after the normal restore call, then return it to its original position. Compare with a normal run without that move. Also run `tests/Native/ObsDisplayAuthorityTests.cpp` to check recovery, rapid oscillation, grace expiry, identity replacement, ungranted displays, cloned displays and detachment.
4. Use ffprobe to read packet PTS and duration, decode every picture with FFmpeg error checking, and sample the last second of each replay for resumed motion. For continuous tone runs, check every AAC track for skip metadata and decoded quiet intervals. Confirm a new real picture after restore separately from timestamp continuity.

## Results

Drop counts cover all seven cycles in a run. The maximum step refers to the last saved replay, which covers only the tail of the run.

| System and condition | Drops before | Drops after | Maximum video step before | Maximum video step after |
|---|---:|---:|---:|---:|
| Windows 11 QSV, normal | 40 | 0 | 250 ms | 17 ms |
| Windows 10 NVENC, normal | 5 | 0 | 66 ms | 17 ms |
| Windows 11 QSV, forced | 82 | 5 | 234 ms | 50 ms |
| Windows 10 NVENC, forced | 61 | 7 | 250 ms | 34 ms |

The four final runs retained their sources across 28 restores. All 12 before, resumed and final saves decoded with increasing presentation times and changing pictures at the tail. The forced case still misses slots during actual off-screen time. The comparison includes video-only baselines, a 660 Hz playback reference on Windows 11 in the final runs, and a separate display on Windows 10 with audio disabled. The final forced runs used the hook rate limiter. A separate pass without that limiter using the same fixed native DLL dropped 4 and 7 frames respectively. These small samples do not establish a universal failure rate.

The final Windows 11 normal and forced replays had absolute A/V end differences of 15 and 3 ms. Maximum AAC step was 22 ms. No skip samples or interior quiet intervals of 10 ms or longer were found. The shorter startup saves had 106 and 126 ms quiet leads. The tests drove the managed trial host and native capture engine directly. Full packaged UI polling and exclusive fullscreen were outside this test.

Windows 11 passed 1,612 selected tests with 49 skipped. Windows 10 passed 129 focused tests using the existing lab test assembly with the updated product DLLs. The new native display test passed on both machines. The new managed tests ran on Windows 11.

## Where the apparent 45 ms offset arose

The [earlier player test](audio-and-game-probes.md) included the player and audio device. To isolate the recorder, a generated process scheduled a GDI rectangle and 125 ms, 1 kHz waveOut pulses at one-second intervals. The process logged drawing and flush times on the performance-counter clock. Two diagnostic runs logged the recorder's WASAPI input sample times and mixer placement. The saved origin used the engine clock plus the selected replay span. Decoded 48 kHz PCM and the raw stream used the same threshold of 0.002 full scale.

| Measured difference | Traced run A | Traced run B |
|---|---:|---:|
| Median raw WASAPI onset minus visual submission | +44.492 ms | +35.373 ms |
| Saved AAC onset minus raw WASAPI onset, seven pulses each | −0.342 ms | +0.325 ms |
| Median saved beep minus recorded picture transition | +36.021 ms | +27.875 ms |

Two independent process-loopback listeners on the same generated source differed by 23.820 ms on nine shared pulses. On the final uninstrumented build the median end-to-end offset was +37.729 ms over seven pulses. Rechecking two earlier Windows 10 recordings gave −5 and +5 ms. There was no fresh desktop-audio capture on that machine during these tests.

The recorder preserved its input to within 0.35 ms in the traced runs. The measurements do not separate device buffers, renderer scheduling and Windows loopback timing, or measure physical sound and light. A global video timestamp correction would change every recording based on one playback path. No such correction was applied.

See the [follow-up on terminal OBS target loss](obs-windowchanged.md) for a reproduced caption race and duplicate-title controls on both systems.
