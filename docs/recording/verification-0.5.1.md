# Muninn 0.5.1 verification

## Test results

The final Windows 11 Personal Release run discovered 4,446 tests. Of these, 4,359 passed, none failed and 87 were skipped. Opt-in checks remain excluded, including real device, account and interactive scenarios. The separate Windows 10 capture selection passed 150 tests. Both systems used disposable data directories.

- **Games settings.** When the first games arrive in an empty list, a small viewport can remain anchored to the end and jump past the new games. Restore the search position when the end was visible. Both 780×480 at 125% and 1050×660 at 100% kept virtualization and allowed scrolling to row 200.
- **Gallery zoom.** Pin the available width for the two-column preview. Test both the constrained 612 preview and the unconstrained 620 preview. Both persisted 620 and only the constrained case required reflow.
- **Auto Fit.** Exercise the requested ultrawide logical layout inside a capped off-screen window. Check actual geometry, the retained crop, and the picture. A separate software rendering test sometimes observed the old 1280-pixel image on the first render after zoom. Wait up to one second for the old geometry to change, then verify the first changed frame. In five paired repeats the letterboxed region enlarged to 1669×707 and the full-frame scene stayed 1280×720.
- **Editor preview.** The solo preview test issued a redundant asynchronous seek after restoring the paused playhead. One previous mpv output file contained the first 65,536 samples per channel twice. The fixture now checks the paused playhead, seek events, one continuous playback, duration and the original audio and export assertions. The new six-second output matched the good reference byte for byte.
- **Replay queue.** One intermediate run timed out waiting for the combination of independent saves while extra media tests were running. The cause was not established. Five runs in isolation completed in 840–990 ms against the unchanged 15-second deadline. No production queue behavior changed.

## Capture

The device checks used synthetic Direct3D 11 motion with the OBS game hook, HEVC, 640×360 at 60 fps and no audio. Each machine ran one competing-caption case and seven more minimize/restore cycles. All 12 replays decoded with increasing timestamps, a maximum step of 17 ms, changing pictures at the tail, and no reported drops. One Windows 11 run reported its first shared texture 21.3 seconds after the test process started during other testing, including 6.4 seconds before admission. Startup timing needs more sampling. These runs do not test voice, exclusive fullscreen or packaged consent. See [the caption race](obs-windowchanged.md) and [audio measurements](obs-restore-and-audio-timing.md).

Native display authority, audio fallback and application audio plan tests passed on Windows 11. Twelve read-only activation queries passed across fresh, STA and MTA threads.

## Distribution

[Build and installation checks](https://github.com/Yosef13103/Muninn/actions/runs/51419574585) used application source `08dca5be19826a3786048361beb45a9c208ab525`. Subsequent changes on the release branch touch tests and documentation only. A disposable Windows runner checked portable contents, the update worker waiting for exit and relaunching, an in-place upgrade from the pinned official 0.5.0 Setup, installation registration, directory permissions, an unrelated file, payload digests, uninstall and a fresh install on a substituted drive.

[A second disposable Windows runner](https://github.com/Yosef13103/Muninn/actions/runs/51421598077) checked the archive digest, both individual file hashes, version numbers, native runtime initialization, libmpv and the bundled OBS host for both packages. The optional host was supported. Certificate trust installation and Windows border permission were not exercised.

| Asset | SHA-256 |
|---|---|
| Muninn-0.5.1-setup.exe | `83cd3e22983bdf35f04441c6356a1a242e99a0e321fbbb644bb705a61065adc8` |
| Muninn-0.5.1-win-x64.zip | `1e36cc97ae5064338a3f076d76ca3fa006bf1e7bad93a5d6b8d63daf3cbd80de` |
