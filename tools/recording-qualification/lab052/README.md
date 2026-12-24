# Muninn 0.5.2 capture test archive

[Release verification](../../../docs/recording/verification-0.5.2.md) covers the Windows installer, upgrade, playback fix and capture checks. [The release](https://github.com/Yosef13103/Muninn/releases/tag/v0.5.2) contains the two packages identified in [the receipt](results/package-receipt.json). The [0.5.1 archive](https://github.com/Yosef13103/Muninn/tree/lab/evidence-v0.5.1/tools/recording-qualification/lab051) contains the original Pulse and window churn probes.

## Rechecking measurements

Use a private working copy outside the source checkout. Run the Python 3 scripts from that copy. The archived analyzers expect FFmpeg and ffprobe under `deps/ffmpeg` on Windows. The card classification and stereo controls also require NumPy. The analyzers write local reports alongside inputs. Never commit recordings, paths, settings, raw logs or chat content.

- `packet_timing.py CLIPS timings.csv --ffprobe deps/ffmpeg/ffprobe.exe` reads MKV packet timestamps in sorted file order without exporting names. End time includes the last packet duration if supplied. Packet order can differ from display order on other encoders.
- For the other replay analyzers place each trial in `runs/TAG` with MKVs under `data/clips`. The fixture uses 60 fps, video first, millisecond timestamps and one save per output. `analyze.py TAG` measures timing and motion. Black-frame heuristics are scene dependent.
- `Stamp.cs` is a Windows Forms test window. Build with the .NET Framework C# compiler and System.Drawing and System.Windows.Forms references. Run in an empty lab directory. The automated mode takes a nonempty argument, an existing lab reference file named tone.wav and a local mode.txt containing motion, still, typing, min or exit. For 640×360 capture, place windows.log and paints.log under the trial's game directory. `read-stamp.py TAG` decodes the 20-bit elapsed millisecond marks. Keep each trial below 1,048 seconds. `check-levels.py TAG` compares the first audio stream to game/tone.wav. `qa/verify-wgc.py` cross-checks the five named trials against diagnostic timing records. See [window measurements](results/wgc-summary.json) and [audio levels](results/audio.json).
- `cadence.py TAG` uses the matching data/local/diagnostics/development.log to align overlapping saves. `check-restore.py restoreets restoreats` classifies the third and fifth saves. `restore-pts.py` then replaces estimated times with measured video packet times. The card thresholds apply only to the test scenes.
- In a disposable checkout of v0.5.2, run `hiccup.py` from the repository root to copy the OBS host into qa/pacing-test and omit one callback and a pair every 180 callbacks. Build the copied host separately for the omission test only. Never ship that host. [Game measurements](results/gameplay.json) compare Truck Town (action), Freedoom (doom) and controlled omissions (paceold and pacenew). Times are in seconds except maxStep in milliseconds. The mono field checks timestamp monotonicity.

## Audio controls

`control-stereo.py` expects the four named local MKVs and UTF-16 meter logs in the working directory. The fixture used separate Game and Chat tracks at stream indices 2 and 3. Both channels had to stay at or below 3/32768 for at least 10 ms.

| Case | Window schedule | Quiet start (s) | Duration (s) |
|---|---|---:|---:|
| steady052 | No minimize | 30.859 | 1.777 |
| early052 | Restores near 7, 15 and 24 s | 30.851 | 1.775 |
| late052 | Restores near 11, 22 and 38 s | 30.832 | 1.776 |
| shift052 | No minimize, recording started 6 s later | 24.830 | 1.777 |

The quiet section followed game playback and was already present at the input. The reference remained active. These lab controls do not certify live remote speech. Separate reconnect observations detected call sounds, which cannot establish voice sync. The experimental Windows 10 audio build and private call material are excluded.
