# Permanent native application acceptance

This is the repository-local successor to the PhaseIV external runner. Its
scenario schema is Core38, not an assertion that every package is Core38.
The historical runner/package and all prior evidence are immutable.

## Build and run

Use the shared SDK with a **locked** restore from the existing pinned FlaUI
package cache, into an isolated QA package/CLI/temp directory. No product
build is performed by this project. Use the workspace wrapper and existing
locks for the application. Python 3.12, psutil, and (only for offline video
oracles) numpy/cv2 are existing prerequisites.

From this directory, replace <evidence> with a new absolute run directory
beneath the workspace's 7. Evidence directory. The default reviewed pin refers
to the containment-only app commit, retained for reproducing its root-admission
failure. For new packages pass --candidate <reviewed candidate.json>.
Never infer or trust a "latest" package by directory date.

    python -B -m unittest -v test_qa_contracts
    python -B run_e2e.py --verify --evidence <evidence>
    python -B run_e2e.py --self-test --evidence <evidence>
    python -B run_e2e.py --candidate <pin> --owned --allow-preview-window --suite smoke --evidence <evidence>
    python -B run_e2e.py --candidate <pin> --owned --allow-preview-window --suite focused --case recording.preview-isolation --trace-resources --evidence <evidence>
    python -B run_e2e.py --candidate <pin> --owned --allow-preview-window --suite full --evidence <evidence>
    python -B owner_coverage.py --out <new-owner-coverage.json>
    python -B reconcile_acceptance.py --run <full-run> --source <native-UI-source> --out <new-report.json> --release

The full mode is the current thirteen semantic scenarios, NOT full application
qualification. Focused/smoke intentionally omit the aggregate full-run media
and backend oracle. First failures are preserved. Geometry is UIA, not actual
pointer input or pixel parity. Screenshots are deliberately disabled without
a leased capture desktop. No physical input, real capture, owner app
coexistence or mutation, arbitrary output directory or historical launcher is
admitted. Full semantic execution may open an owned preview window; no owner
app may already be running. Settings persistence/hardware and visible-video
qualification remain separate. Full-suite backend verifies actual export,
index, seed and settings integrity.

## Agent semantic plans

Use this bounded plan tool from DeskMCP, Codex, Claude or a local terminal.
It reuses the existing exclusive candidate/fixture admission, exact process
and HWND identity, profile-scoped shutdown, and independent post-exit oracles.
No extra server or desktop-control permission required. Build NativeE2E first,
then provide an explicitly reviewed candidate pin and a new evidence directory.
Plan JSON must already live under 7. Evidence, <=16 KiB and 1–32 steps:

    {"schema":1,"steps":[{"op":"navigate","id":"NavGames"},{"op":"assert-visible","id":"GameSearch"},{"op":"geometry","label":"games"},{"op":"navigate","id":"NavClips"}]}

    python -B run_e2e.py --owned --allow-preview-window --candidate <pin> --suite focused --case agent.semantic-plan --semantic-plan <plan.json> --evidence <new-run>

Operations: navigate (NavClips/NavGames/NavSettings/NavJobs/CloseJobs),
category (supported Settings key), search (only four workspace search fields),
assert-visible/assert-disabled/assert-absent (AutomationId), assert-value
(AutomationId and value), assert-text (visible text), geometry (safe unique label).
For shortcut search, navigate to NavSettings, select hotkeys and set SettingsSearch
to "Shortcut guide" to bring KeysSearch into view. Search and category only change
disposable session navigation. They never trigger capture or save changes. No arbitrary invoke, PID, HWND, foreground fallback,
physical input, screenshots, or paths. The plan is copied and parsed before
launch; exact bytes are rechecked after admission. The independent oracle checks
plan SHA, all ordered step receipts, expected geometry files, seed/settings
integrity, SQLite, and graceful shutdown. Failure preserves first evidence.
Geometry describes actual native UIA bounds, not screenshot parity.

    MuninnNativeE2E.exe --semantic-plan-selftest

This tool is focused-only, never part of the full default suite or parallel mode.
Use leased physical/screenshot qualification separately; this is not desktop isolation.

## Candidate packaging

Run the ordinary strict build/test of the exact clean worktree under its
workspace lock. Review its output and log; in the same owner's transaction
invoke package_candidate.py with checkout, exact head, build-log path and
reviewed log/app/capture SHA256 hashes, and a fresh output directory under
7. Evidence. It copies and verifies 74 binaries + eight pinned fixture seeds,
creates a manifest and a preparation-only launcher, and emits candidate.json.
Changed dependency counts require review rather than automatic relaxation.
Check the pin independently before executing. Both Python and C# verify
manifest/launcher SHA and source head; C# additionally checks all file hashes,
counts and reparse boundaries before any owned launch. package_containment.py
is the one-off reproducer of the initial known baseline. Preserve every
previous package/first-failure run. Candidate head describes **application
source**, and QA runner source must be recorded separately in task evidence.

## Coverage and performance

The 39 broad feature contracts remain in acceptance_registry.json. The
owner_coverage.py executable validates the exact 87 stable IDs against the
live checklist; every requirement has linked contracts, modalities and a
blocker. This first ledger intentionally records zero individual acceptances:
broad scenario passes and historical checkboxes cannot qualify specific owner
requirements. Future per-ID outcome evidence and candidate-scoped approval
must be added explicitly. Reconciliation finds missing/duplicate/unclassified
control IDs, disabled-without-help and unmatched source literals; it is not a
complete call graph. Release remains fail-closed.

--trace-resources collects an opt-in exploratory process-only JSONL time
series for the owned app, including monotonic elapsed time, CPU seconds,
one-core and machine-normalized CPU, private bytes, working set, handles and
threads. startup_window measures launch to UIA window, not first painted
frame or loaded Gallery. No forced GC or working-set trim. No claim of
matched workload, GPU/VRAM, frame pacing, retained memory or release
performance from these samples. Use repeated, controlled workloads and
matching Muninn/WebView candidates for actual comparison.

## Recording-content oracle (not a hardware runner)

The inherited fixture generates a synthetic window with a 16-bit 10-Hz
phase pattern and distinguishable 440/880/1320 Hz tones. Offline
--pattern-calibration plus verify_recording_pattern.py verifies the pattern
and PCM. The authorized-synthetic-output mode requires separately authorized
capture isolation; it must never be run as ordinary semantic QA. Real
recording journeys, hardware routing, Save Clip, hotkeys, restart persistence,
migration, visible video, motion, physical and matched performance all remain
separate qualification work.

## Targeted requirement and controlled performance probes
Full semantic suite includes preset geometry, favorite identity/selection/filter continuity, store filter independence, and gain controls. Focused cases run via --suite focused --case <id>. All owned runs now independently verify fixture hashes, settings, database, scenario completion and exact package identity; requirement evidence is attached as subchecks only. No automatic owner checkbox changes. The performance.native-controlled case is separate: 136 indexed clips, fixed viewport, repeated navigation, editor open/scrub/playback, timed idle and shutdown; use --trace-resources. performance_report.py requires matching runner/source hashes and fixtures. UIA latency is not frame pacing. Native comparisons are not Muninn/WebView comparisons. audit_skips.py ties observed skips to immutable Git source; never enables capture or other gated tests.

## Concurrent branch-local semantic runs

Default owned execution is still exclusive. Opt in only with an explicit
reviewed contained candidate pin and an allowlisted focused scenario:

    python -B run_e2e.py --candidate <branch-A-pin> --owned --allow-preview-window --parallel-semantic --suite focused --case concurrent.isolation-a --evidence <fresh-A-evidence>
    python -B run_e2e.py --candidate <branch-B-pin> --owned --allow-preview-window --parallel-semantic --suite focused --case concurrent.isolation-b --evidence <fresh-B-evidence>

Run from each independently built worktree in separate shells. No shared
integration lock is required for these branch-local runs. The two candidates
must have distinct source SHAs and package paths; same-package parallel runs
are intentionally refused. Each run prepares its own GUID profile, settings,
media, database, temp directory, and profile-keyed named pipe/mutex. Do not
reuse a profile or launch the package manually. A pin certifies exact reviewed
bytes, not arbitrary source safety: the feature owner must review preview
startup/IPC, no-recording/no-global-hotkey behavior, data roots and the
specific scenario at that candidate. This is cooperative same-user testing,
not a sandbox for untrusted executables.

The shared runtime lease is **4. Shared/Locks/native-preview-runtime.lock**:
shared readers for opt-in semantics; FileShare.None for exclusive runs.
The short native-preview-admission.lock serializes only admission and
registration. Live peer records are accepted only with a retained record
handle, exact PID/start time, verified direct runner parent and runner
binary identity, exact contained package/source pin, and distinct profile,
media, database, pipe and evidence. Unregistered Muninn and legacy recorder processes
(including owner apps), stale records, unknown identities and collisions are
rejected. Never delete a lock or treat a JSON record as proof of ownership.
UIA is HWND/PID-scoped, never foreground/global mouse/keyboard; startup and
quit independently verify the owned pipe server PID. Older runners and
manual previews do not participate in this protocol and must not coexist.
The dedicated isolation probes use only Invoke/RangeValue and ordinary
navigation; the focused allowlist is intentionally small. Extend it only
after source review, no-focus action review and paired runtime evidence.

The two isolation cases mutate opposite favorites, export independently
trimmed 4s/3s clips from fixture-a, then check the mutation after navigation.
The B case waits and rechecks after A can shut down. Each run independently
reopens its disposable DB read-only and probes actual exported media.
After both exit:

    python -B verify_concurrent.py --run <A-evidence> --run <B-evidence> --out <fresh-pair-report.json>
    python -B -m unittest -v test_qa_contracts test_parallel_contracts

Pair verification refuses sequential-only evidence, mismatched identities,
shared physical data files, incorrect favorite inheritance, foreign UIA
actions, missing live-peer admission or missing post-peer-shutdown outcome.
Export-window overlap is reported only if observed; concurrency is not
a performance result. No owner checklist item is automatically accepted.

All other owned scenarios, full suite, text entry/focus, modal/resize,
self-test and resource traces remain exclusive. Physical/foreground,
actual recording/capture/global hotkeys and matched performance owners must
take the same runtime lock exclusively before launching their authorized
external workflow, retain its open handle through cleanup, and obey the
separate capture/desktop/physical authorization. Example (PowerShell; do not
launch ordinary owned runner inside an already-held exclusive lease):

    $runtime = [IO.File]::Open("$root\4. Shared\Locks\native-preview-runtime.lock",'OpenOrCreate','ReadWrite','None')
    try {
        # Verify no other app, obtain separate physical/capture authorization,
        # run only approved isolated external workflow, clean up owned processes.
    } finally { $runtime.Dispose() }

Standalone authorized synthetic-output fixture now also takes an exclusive
runtime lease. Multi-source live capture must be orchestrated inside one
separately authorized exclusive session; this runner does not yet provide
a multi-source capture-session supervisor. Offscreen pattern calibration
does not emit sound/capture. No physical or real capture qualification is
implied. External legacy tools must cooperate with this lock; it cannot
prevent an unrelated/manual owner app from launching outside the protocol.

### Bounded H5 runner extension (pending clean integrated application)

The supplemental hands_on_registry.json links H5-01..22 to the existing owner IDs and scopes each evidence gate. Historical G0-05/A-06 acceptance is preserved separately; a new run does not inherit candidate-specific passes. Existing legacy commands remain unchanged.

Use run_e2e.py with an explicit reviewed candidate JSON, --reviewed-integrated-head <full SHA>, --strict-build-log <contained log>, and --evidence <new contained directory>. The new H5 journeys refuse parallel semantics and resource tracing. The app must be a reviewed clean canonical dev descendant of 45b92be, not the old ff4c810 package or arch-r1 overlay; matching manifest build-log hash and completed zero-failure regression are required. The reviewed applicable baseline is >=3340 pass / exactly 65 individually classified opt-in skips from d89f1c9; the exact test+gate inventory digest, no unreviewed conditional returns, successful strict build and matching immutable source/log are required. The excluded registry-writing startup test remains outside this run. Changed skip inventory requires explicit review, not a count-only adjustment. This gate is an evidence consistency check, not proof that every test was invoked by an unfiltered runner. The review arguments are operator attestations, not cryptographic authorization.

For the Library, use --owned --allow-preview-window --suite focused --case gallery.badge-cohorts or gallery.metadata-restart. Each journey owns a disposable profile and reacquires an exclusive runtime lease for restart. The badge journey incorporates the no-match stable-toolbar check rather than duplicating a probe. The independent post-exit oracle verifies actual SQLite rows and unchanged seed bytes. Do not use the historical donor profile.

For Editor H5-01/12 use --offscreen-continuity (not ordinary visible --owned). The pending Editor producer must emit one moving-resize-v1 record per Watch, Quick Edit, Advanced in result.json records:
- stage, mode, source=fixture-a.mp4, decoderInstance, decoderEntry, hwnd (positive stable actual identities); hideBefore/After and showBefore/After equal; nonempty hideReasons all zero; audio, audioFilter, mute, volume actual decoder values.
- samples: step 0..15 covering all sixteen steps, monotonic ms, actual decoderTime, decoderInstance/Entry, hwnd, visible=true, paused=false, seeking=false, reason=0, expectedRect and mandatory successful actualRect {X,Y,Width,Height} equal, outputW=1280/outputH=720, audio/audioFilter/mute/volume unchanged. At least four distinct actual rectangle sizes, >=0.5 s advance, >=8 distinct positions and <=250 ms sample/progress gap (proposed bounded oracle, not an observed latency benchmark).
- frames: at least three different steps, including <=2 and >=13, actual decoderInstance/Entry/hwnd/time at matching sample (within .15 s), file (simple PNG basename), sha256. Only synthetic fixture decoder pixels, inside disposable local/native-qualification. No screen capture. The verifier independently decodes fixture frames using the pinned FFmpeg at actual decoder times; requires changing pixels and scaled MAE <=15.
- Existing crop-pixels records quick-crop and advanced-crop: region {X,Y,W,H}, actual decoder diagnostics (requested, output, status, vf, source, outputParams, pause, seeking, position); PNGs quick-crop.png, advanced-crop.png, exported-crop.png. The oracle independently decodes source-coordinate crop and wrong-origin comparison, checks actual dimensions/MAE <=12 and wrong-origin error >5 above correct error, plus draft readback and exact-byte undo. Exported PNG is compared; Wave 9 also independently decodes retained edited media (below).

Editor owns that producer and any product fix; the current paused ResizeContinuity output is deliberately rejected. Preserve failure JSON and diagnostics even on nonzero exit. These are sampled offscreen decoder/placement and fixture pixel checks, not monitor cadence, physical input, legitimate hide paths, splitter/DPI, capture, hardware, or quiet-host performance qualification. All those gates remain separate.

### Wave 9 independent evidence and C-18 service route

Legacy moving-resize records with actual motion are schema-incompatible, not
proof of paused playback. Each moving-resize-v1 frame must additionally carry
ms, decoderPts, sourceSha256, width=1280 and height=720. Bind time to matching
step within .15 s and elapsed sample within 150 ms; source PTS must independently
match within .001 s and decoder position within .05 s. Frame paths and digests
cannot be reused within a mode; paths cannot be reused across modes. Decode the
actual PNG geometry and exact source frame index, not merely seek-time guesses.
Temporal discrimination compares first/last frames against both references.
These are bounded oracle tolerances, not display latency measurements.
For crop, the actual coded size can remain 1280x720; crop-x/y/w/h and dw/dh
must agree with the requested region. Undo must restore the source bytes and
leave the matching completed replacement journal and retained edited media.
Probe the retained clip and compare three spread decoded PTS to source crops.

Use run_e2e.py --library-c18 --core 38 --candidate <reviewed pin>
--reviewed-integrated-head <full SHA> --strict-build-log <log>
--evidence <new directory>. Do not use ordinary visible preview or the
historical dirty package. The dedicated supervisor takes exclusive runtime
and workspace build locks, copies the exact reviewed package to fresh
evidence, builds the friend-assembly harness against its DLL, and runs eight
remove/restore restart boundaries plus separate ordered montage and positive
overlap/targeted Undo service cases. It uses only generated files and offline
packet-proof muxing, not a recording session. Post-exit C18 proof checks
original bytes, receipt state, SQLite, decoded ordered output/soundtrack and
continuous overlap frame/PCM equivalence. No owner ID or H5 gate is marked
accepted merely by this scoped proof. Overlay UI/preview and physical gates
remain separate. The positive full-package route has not been executed;
Architecture must provide the clean integrated commit, strict regression
log and reviewed package pin, and owner authorization must permit runtime.
Historical donor revalidation is read-only and never an acceptance result.
