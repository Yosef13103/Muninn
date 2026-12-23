# Startup audio, game capture and preview isolation

Follow-up to [the continuity tests](capture-replay-continuity.md) on the same code and hardware. The measurements below keep startup silence, audiovisual offset, and gaps during capture separate.

## Startup versus sync

An independent FFplay process played a continuous 660 Hz tone before recording began. The moving fixture's own audio was silent. The quiet lead persisted, so the original tone player is not required to reproduce it. The WGC worker signals video readiness before starting the selected audio sources. The mixer emits zeros for samples it has not received. These facts fit the observed startup behavior. They do not apportion delay between device activation, source buffering and the first valid packet.

| Route | First decoded sample above magnitude 3, ms after audio starts | Audio stream start relative to picture, ms | Median beep minus picture, two separate runs |
|---|---|---|---|
| Windows 11, WGC, Simple Desktop | 45.6, 51.1, 58.8 | 0, 11, 0 | +45, +46 ms |
| Windows 10, WGC, Simple Desktop | 9.4, 14.5, 20.1 | 17, 13, 1 | −5, +5 ms |
| Windows 11, experimental 100 ms startup wait | 0.21, 0.38, 0.27 | 19, 2, 21 | +44, +29 ms |

The experimental build waited once after the initial WGC startup signal and before the first read. It left the clock unchanged. It shortened each three-second save by roughly 100 ms and still left up to 21 ms before the first audio packet. This experiment is excluded from production code. A global video timestamp shift would also change the timing of already synchronized cues. Prefer a bounded startup check against real input timestamps if tighter first-frame alignment is required. Do not use loudness as a readiness test. Silence can be intentional.

To reproduce the cue test, launch this generated target in PowerShell and capture its window and playback for about seven seconds starting two seconds into playback. Use the same 60 fps WGC and AAC settings as the continuity test.

```powershell
ffplay -window_title LabCue -autoexit -loglevel error -f lavfi -i 'color=c=0x182738:s=640x360:r=60:d=14,drawbox=x=180:y=100:w=280:h=160:color=0x66bbaa:t=fill:enable=lt(mod(t\,1)\,0.22)[out0];aevalsrc=0.01*sin(2*PI*1000*t)*lt(mod(t\,1)\,0.22):s=48000:d=14[out1]'
python -B tools/recording-qualification/measure_cues.py cue.mkv
```

The checker matches center-patch transitions to 1 kHz onset in 5 ms blocks and ignores the first 100 ms to avoid partial cues. It requires short files with video first and continuous AAC second. Positive offsets mean sound arrived later. The player, compositor, device and capture graph all contribute. These are end-to-end measurements, with one frame of visual granularity. A direct endpoint control on the muted Windows 11 output had seven picture cues, 346 audio packets reported in the ring near stop, and no detected beep. The mute state was unchanged. This control cannot establish which stage produced the Windows 11 offset.

## Can the recorder subtract its own playback?

A 997 Hz preview surrogate played inside the recorder process alongside a separate 660 Hz source. On Windows 11 the source measured about −40 dBFS and the preview stayed below −100 dBFS. On Windows 10 the source remained near −40 dBFS while the preview measured −28.4 dBFS. Stopping the preview removed the extra tone. This exercises process identity, not a particular gallery player.

A fitted 997 Hz sinusoid from a 250 ms reference interval reduced that frequency to about −81 to −93 dBFS in other steady intervals. A one-sample timing error left about −46 dBFS. A 24-sample error (0.5 ms) raised the residual to −22.4 dBFS, louder than the original. Subtraction continuing after playback stopped would add the tone back. These are projections of a known single frequency in decoded audio. Real clip playback has changing level, seeks, resampling and device effects. Reversing time cannot cancel the mix. Even polarity inversion needs an aligned reference and gain.

Muninn's existing canceller can use separately captured reference streams. A reliable independent process reference is precisely what the legacy endpoint route lacks. Prefer supported process exclusion. For mixed-endpoint fallback, expose the capture route and offer session-local preview mute or a separate playback device. Avoid changing system volume, silently changing selected tracks or subtracting unverified samples.

## Game and Discord evidence

| WGC on Windows 10 at 3440×1440, encoded at 640×360 | Video / AAC packets | Absolute end difference | Largest video / audio step |
|---|---:|---:|---:|
| Commercial DX11 game, manual | 567 / 444 | 9 ms | 17 / 22 ms |
| Commercial DX11 game, replay | 627 / 490 | 9 ms | 17 / 22 ms |
| Freedoom demo, manual | 566 / 443 | 7 ms | 17 / 22 ms |
| Freedoom demo, replay | 626 / 489 | 7 ms | 17 / 22 ms |

The commercial game's fullscreen setting was enabled and the window covered the monitor. A minimize request produced a 2.467 s held image, then motion resumed. The sampled window was not iconic during the pause. The replay had 4.384 s of initial silence and the manual file 3.402 s. Their audio began at the same session time during the hold. The source had no reference signal, so the cause remains unknown. Neither exclusive presentation nor a gameplay audio pass can be inferred. A custom game home directory may still load a cloud profile. Use a disposable account for future runs.

In the fullscreen Freedoom demo Windows reported an iconic window. A separate 660 Hz reference remained measurable in every full second including the minimized interval. The replay had a 12 ms quiet lead and no subsequent quiet runs of 10 ms or longer. The test demonstrates desktop audio continuity even when the game may stop rendering or producing sound.

The live Discord main-window group returned one drawable main tile without placeholders or reported loss over WGC and DWM mirror. Each video-only run delivered 601 packets in ten seconds. With synthetic desktop playback both seven-second runs reached 421 video and 334 audio packets. No Discord file was saved. Packet counts cannot verify voice, call membership, visual accuracy or speech sync.

## Bundled OBS on Windows 11

OBS 33.0.3 targeted a generated Direct3D 11 window through the managed trial host. A steady run saved 543 frames in 9.05 s. In the first four restore tests one cold run lost the lease with WindowChanged after two seconds of renewed motion. Three saved, with largest video steps of 17, 200 and 250 ms. A further video-only repeat saved with one dropped frame. The initial failure lacked a target liveness trace. It remains unresolved.

Two additional tests captured the independent 660 Hz tone through a three-second minimize. Both saved after restoring motion. The first had a 200 ms video step and 11 reported drops. The second, with hook rate limiting enabled, had a 17 ms step and zero reported drops. Both had 22 ms maximum AAC steps, no skip samples, no interior quiet intervals and A/V end differences of 3 and 7 ms. First sound was 121 and 116 ms after the first picture including stream offsets. Rate limiting did not consistently prevent gaps across all runs. These tests exercised the bundled host, without an external OBS installation or a commercial game hook.

See [OBS restore and audio timing](obs-restore-and-audio-timing.md) for the subsequent display fix and input timestamp measurements.
