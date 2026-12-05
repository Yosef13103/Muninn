# Owned video-only window fixture

The normal runner refuses `--capture-pattern-fixture`. The optional
`OwnedWindowCaptureAdapter.csproj` compiles the direct Personal recorder seam.
Its default startup also refuses that switch. A reviewed launcher supplies a
statically compiled startup class and a live `OwnedWindowCaptureAdapterBroker`.

## Deterministic checks

Run from the worktree with the .NET 10 SDK and existing locked packages.
`$reviewedBin` is the absolute bin directory for the reviewed Personal package
built from the exact candidate and owner overlay, including the owned recorder seam.

```powershell
dotnet run --project tools/native-e2e/NativeE2E.csproj -c Release -- --owned-window-capture-adapter-selftest
dotnet build tools/native-e2e/OwnedWindowCaptureAdapter.csproj -c Release "-p:PackageBin=$reviewedBin"
$harness = 'tools/native-e2e/bin/OwnedWindowCaptureAdapter/Release/net10.0-windows/MuninnNativeE2E.dll'
dotnet $harness --owned-window-capture-admission-selftest
dotnet $harness --capture-pattern-fixture
```

The final command must exit 1 with `Live fixture refused`. Both self-tests
are deterministic and use zero capture windows, audio endpoints or runtime locks.

## Isolated run

The reviewed machine-side broker, its authenticated endpoint and trust anchor,
and the pre-provisioned graphical session with a qualifying GPU and display
are infrastructure prerequisites. The broker must use an authenticated live lease
for a dedicated graphical session, window station, input desktop, and physical
display, with no private surfaces or audio and no host desktop sharing. It must
bind the launched host and source to its owned job, pin their application and
dependency images, and signal `Revoked` on loss. `RequireCurrent` must be bounded,
thread-safe, and fail closed. Desktop names and session IDs are checked against
Windows and are only bindings to the broker's proof.
The adapter enforces its local 45-second deadline before and after each
verification using a monotonic clock, including when timer cancellation is delayed.
The broker owns independent lease expiry and keeps the source contained even if
the host exits or fails before the launcher returns a process handle.

Stage the reviewed Personal runtime and harness under a dedicated Muninn
workspace inside the assigned worktree. The closest ancestor `WORKSPACE.md`
identifies it. Pre-stage its `4. Shared/Locks` directory for the normal runtime
lock protocol. Keep that same workspace's executable, disposable profile and
media under `3. Branches` and `5. Data/Fixtures`. Run the harness from the staged
runtime tree with its native libraries and managed dependency metadata available.

```powershell
dotnet build tools/native-e2e/OwnedWindowCaptureAdapter.csproj -c Release "-p:PackageBin=$reviewedBin" "-p:OwnedCaptureBrokerSource=$reviewedBrokerSource" "-p:OwnedCaptureBrokerStartup=$reviewedBrokerStartup"
```

The broker's startup calls `OwnedWindowCaptureAdapter.RunAsync(broker, token)`
in the fresh host. Its source launcher starts the pinned apphost as a direct
child in the same isolated graphical session and returns its retained process
and HWND from the owned child's redirected `OWNED_PATTERN_READY` record. The
child startup independently authenticates the broker lease and calls
`OwnedWindowCaptureAdapter.RunSyntheticSource(broker, sourceCode)` on its STA.
Use the intended physical display for the source window. The adapter refuses
a window located on a different display or an ambiguous display identity.
Broker disposal must terminate and drain its owned source, including failures
before readiness, and release the isolation lease after recorder cleanup.

The result supplies the generated clip path, recorder readiness epoch and
pattern source code. Inspect generated media for an advancing matching pattern,
one video stream and zero audio streams before recording fixture evidence.
Live WGC, HEVC NVENC, and real-game or visual approval require separate evidence.
