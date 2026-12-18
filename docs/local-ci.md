# Local CI (no remote runner)

`scripts/local-ci.ps1` is the single local entrypoint. It calls the canonical `Workspace.ps1` wrapper (per-checkout lease,
pinned SDK/dependencies, isolated profile) and python contract tests; it installs no hook, job, service or global setting,
never commits/pushes/publishes, and needs no network. Run from the checkout:

    pwsh -NoProfile -File scripts\local-ci.ps1 -Preset <fast|full|qualification|package> [options]

| Preset | Stages | Typical time |
|---|---|---|
| `fast` | preflight, PowerShell parse, wrapper Test with a targeted save/replay/feedback filter (override with `-Filter`) | ~1.5 min |
| `full` | preflight, parse, wrapper Test of the whole suite including in-memory startup registration. The disposable HKCU adapter test skips under CI. | ~10 min |
| `qualification` | preflight, parse, python contract tests (`tools/native-e2e`), `run_e2e.py --verify --candidate <pin>` (needs the pinned project-local `psutil` and an explicit `-Candidate`; without one the stage is BLOCKED), optional `-Candidate ... -AllowPreviewWindow` UIA smoke, optional `-ContainedPhysical` (one contained same-volume fact, `Physical_saves_reach_the_gallery_only_after_exact_placement`, ~1.5 min; the kill/resume/decode facts stay manual via the C1 runner) | ~20 s base |
| `package` | preflight, parse, wrapper Test of Menu/Manifest/Updater/Profile tests, python audit contracts, `release_package_audit.py` on `-Bundle <dir> -ManifestSha256 <hex>` | ~2 min |

Options: `-Only a,b` (run named stages), `-Reuse` (reuse a PASS stage only when HEAD, overlay fingerprint, SDK, script hashes, stage
parameters, python interpreter hash/version, pinned python dependency tree, pwsh version, dependency-recipe pin, the inherited
`MUNINN_*`/`QUICKCLIP_*`/`DOTNET*`/`NUGET_*`/`MSBUILD*`/`PYTHON*`/`PIP_*`/`PATH`/`TEMP` environment and the gitignored non-build inputs
(path|size|mtime of everything `git ls-files --others --ignored` lists outside bin/obj/TestResults) are identical and the stored log hash
still matches; UI/physical/bundle-audit stages are never reused and an unbounded ignored-input set disables reuse; fresh runs are always the default), `-RequireAll`, `-LockWaitSeconds N`, `-StageTimeoutSeconds N`,
`-OutRoot`, `-RunId`, `-BaselineFile`. Default output: `7. Evidence\local-ci\<checkout>\<RunId>\{report.json,summary.md,<stage>.log}`.

## Exit codes
0 PASS | 1 FAIL (stage failed, stage timed out and its process tree was killed, user PATH drifted) | 2 invalid environment/arguments (preflight)
| 3 inputs changed during the run (HEAD or overlay fingerprint differs at start vs end: stale) | 4 INCOMPLETE (a required stage is BLOCKED or
SKIPPED, e.g. no reviewed bundle, `psutil` missing; or any gap under `-RequireAll`) | 75 lock busy (CI lock or the Workspace.ps1 lease; nothing is forced) | 130 interrupted (reports are still written).

Stage statuses: PASS, FAIL, BLOCKED (cannot run here), SKIPPED (opt-in, not requested), KNOWN_BASELINE (python failures all listed in
`scripts/local-ci-known-baseline.json`; never counted as pass, listed in the summary), LOCK_BUSY, reused flag. A PASS verdict means only
that required stages passed; read the "Labeled skips / gaps" section for what was not exercised.

## Report contents
`report.json` (schema `muninn-local-ci/1`): command, HEAD, dirty paths with SHA-256, overlay fingerprint (sha256 over sorted `path:SHA256-UPPER\n`; also
the value excluding the CI tooling files so it stays comparable to pre-CI baselines) at start and end, SDK/script/python pins, Muninn.dll,
QuickClip.Tests.dll and QuickClipCapture.dll hashes before/after, user PATH length/hash before/after, per stage: command, exit code, seconds,
pass/fail/skip counts, failed test names, log path + hash, input key. Raw logs stay local.

## Rerun
Failed or blocked stages are listed in `summary.md` with a ready `-Only '<stage>'` suffix. Reuse is opt-in (`-Reuse`) so a gate run is fresh by default.

## Verified behaviors and self-test
`pwsh -NoProfile -File scripts\test-local-ci.ps1` (about 5 s, no build) checks pass path, fingerprint stability, lock contention (75),
missing evidence (4), a real failing command (1), unknown stage (2).

## Limits / not covered
Real SSD->HDD physical writes, hotkey/packaged live saves, pixel parity and screenshots are never run by a preset (no destination or capture-desktop
authorization). `full` skips opt-in gated facts because the wrapper forces QUICKCLIP_CI=1. Skip reasons per test are not in the wrapper console output; the
report carries the count and labeled categories. The wrapper has no logger option, so counts come from the console summary line (no TRX).
Remote workflows: none exist in this checkout (no `.github`); other refs/remotes were not inspected or changed.

## Python dependencies (project-local, hash-pinned)
`run_e2e.py` imports `psutil`. The contract and e2e stages run `python -s -B` (user site-packages dropped, so a global/user install can neither
satisfy nor mask the dependency) with `PYTHONPATH=4. Shared\Dependencies\python-e2e\site`. That directory is installed only by
`scripts\get-python-e2e-deps.ps1` (`pip --require-hashes --only-binary=:all: --no-deps --target`, hashes in `scripts\python-e2e-requirements.txt`, official
PyPI retrieval, no global install, no PATH/settings edit) and must match the tree hash in `scripts\local-ci-python-deps.json`; preflight imports psutil and requires it
to resolve inside that directory, otherwise the e2e stages are BLOCKED with the exact reason (never PASS). Earlier "psutil missing" reports came from
`python -I`, which also hides user site-packages where psutil 5.9.8 happens to be installed; that copy is deliberately not trusted.

## Qualification flow with a current candidate
1. Strict build: `Workspace.ps1 -Action Build -Checkout <name> *> <evidence>\build-strict.log` (log must show `Build succeeded.`, 0 errors, this checkout's Muninn.dll, `Native cache` key).
2. `python -s -B tools\native-e2e\package_overlay.py --checkout <path> --head <sha> --build-log <log> --output <evidence>\candidate-N` -> `candidate-N.pin.json` (overlay-qualification kind; never a clean-integrated or historical pin).
3. `local-ci.ps1 -Preset qualification -Candidate <pin> -AllowPreviewWindow` runs `run_e2e.py --verify` and the owned UIA smoke. The full semantic suite is
   `run_e2e.py --owned --allow-preview-window --candidate <pin> --suite full --evidence <new dir>` (14 semantic cases; no screenshots, physical input or live capture).
4. `-Preset package` additionally needs a reviewed disposable release bundle (`release_package_audit.py`: manifest, payload, portable.zip, installer.exe, installer-payload, evidence archives). None exists; the audit never builds or fabricates one, so `bundle-audit` stays BLOCKED (exit 4) until the owner authorises a real release build and review.

## Python contract baseline
`scripts\local-ci-known-baseline.json` lists only failures caused by historical evidence that no longer exists under `7. Evidence` / `5. Data\Fixtures`
(9 ids, re-verified with the pinned psutil). They are reported KNOWN_BASELINE, never PASS. The `audit_skips.py` GATES now declare the four
`MUNINN_TEST_PHYSICAL_ARCHIVE*` gates (category `physical-archive`, owner IDs R-01/R-03), which fixed two registry contract tests.
