namespace Muninn.Recording;

// The native replay source can change within a managed graph (e.g. companion
// composition changes). Readiness is an observation, not the graph's lifetime.
internal sealed class ReplayReadiness
{
    private long _next;
    private (long Session, long Source)? _source;
    private long? _epoch;

    internal long? Observe(bool admitted, CaptureEngine.ReplayPosition? position, long start)
    {
        if (!admitted)
        {
            Reset();
            return null;
        }
        // An unchanged, authorized WGC source can temporarily lack a fresh
        // packet. Withdraw readiness, but do not invent a new source epoch
        // or repeat its start notification when the same native epoch returns.
        if (!Recorder.HasDecodableReplay(position, start)) return null;
        var p = position!.Value;
        return TrackSource((p.Session, p.Source));
    }

    // A short burst can start and finish between two readiness polls. Bind it to its
    // native source without ever publishing it as a fresh frame or a live ready epoch.
    internal QuietReplay? ObserveQuietWindow(bool authorized, CaptureEngine.WindowCaptureStatus? status)
    {
        if (!authorized) { Reset(); return null; }
        if (status is not { Session: > 0, Source: > 0 } window ||
            QuietReplay.From(false, window) is not { } quiet) return null;
        return window.RetainedUs > 0
            ? quiet with { SaveEpoch = TrackSource((window.Session, window.Source)) }
            : quiet;
    }

    private long TrackSource((long Session, long Source) source)
    {
        if (_source != source || !_epoch.HasValue)
        {
            _source = source;
            _epoch = ++_next;
        }
        return _epoch.Value;
    }

    // Called under the recorder gate with the live native replay position.
    internal bool Matches(long epoch, CaptureEngine.ReplayPosition position) =>
        _epoch == epoch && _source == (position.Session, position.Source);

    // The caller holds the recorder gate. Validate before any admission or staging.
    internal void RequireSavePosition(long? requestedEpoch, CaptureEngine.ReplayPosition position, long sourceStartUs)
    {
        if (requestedEpoch is long epoch && !Matches(epoch, position))
            throw new IOException("The recording source changed before the replay could be saved.");
        if (!Recorder.HasDecodableReplay(position, sourceStartUs))
            throw new IOException("The current replay buffer is still filling.");
    }

    internal void Reset() { _source = null; _epoch = null; }
}

internal sealed record ReplaySaveFailure(string Message, bool Inactive)
{
    internal static ReplaySaveFailure? CheckRequest(RecorderState state, bool personal, bool requireReady)
    {
        if (!state.Running || requireReady &&
            (state.Error != null || state.Mode is RecordingMode.Recovering or RecordingMode.Unavailable))
            return FromRequest(state, personal);

        return requireReady && !state.SaveEpoch.HasValue
            ? new(state.AwaitingFrames
                ? NativeUi.UiText.Get("capture.quiet.reason")
                : "The current replay buffer is still filling.", false)
            : null;
    }

    internal static ReplaySaveFailure FromRequest(RecorderState state, bool personal) =>
        new(state.Error ?? (state.Mode switch
        {
            RecordingMode.Off when !state.Running => "Recording is turned off.",
            RecordingMode.Armed when !state.Running => "No recording is active. Start an eligible game or enable Desktop recording in Capture & displays.",
            _ => "No decodable replay is available for the current recording source."
        }),
            personal && !state.Running && state.Error == null && state.Mode is RecordingMode.Off or RecordingMode.Armed);
}

internal sealed record RecorderDiagnosticsSnapshot(bool Busy, bool SamplingRequested, bool SamplingActive,
    bool MasterEnabled, RecorderState? State, string? ActiveEncoder, CaptureEngine.Stats? Stats,
    string? VideoTiming, string? LastSaveTiming, string? Message)
{
    internal RecordingVideoOptions? ActiveVideo { get; init; }
    internal CaptureEngine.ReplayPosition? Position { get; init; }
    internal CaptureEngine.ReplayMemoryStats? ReplayMemory { get; init; }
    internal long? GraphGeneration { get; init; }
    internal Guid? RecordingSession { get; init; }
    internal CaptureEngine.ObsContentHealth? ObsContent { get; init; }
    internal AudioCaptureHealth? AudioPlan { get; init; }
    internal int? LastDiscordGate { get; init; }
    internal string? BackendDescription { get; init; }
    internal IReadOnlyList<EndpointStatus>? Audio { get; init; }
}

internal sealed partial class Recorder
{
    private readonly ReplayReadiness _readiness = new();
    private bool _activeDiagnostics;
    private bool _secondaryRecovering;

    // Display retry state without changing the actual source arbiter's Armed mode.
    internal static RecordingMode ProjectIdleMode(RecordingMode mode, bool master, bool running, bool secondaryRetry, string? error)
    {
        if (!master || running) return mode;
        if (mode == RecordingMode.Armed && secondaryRetry) return RecordingMode.Recovering;
        if (mode == RecordingMode.Off && error != null) return RecordingMode.Unavailable;
        return mode;
    }

    // No enumeration, initialization, capture launch, or private source scan.
    // A contended recorder is reported as busy, never as off or healthy.
    internal Task<RecorderDiagnosticsSnapshot> ReadDiagnosticsAsync(bool includeHistory = false) => Task.Run(() =>
    {
        var settings = AppSettings.Current;
        if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
            return new RecorderDiagnosticsSnapshot(false, settings.RecordingDiagnostics, false,
                settings.RecordingEnabled, null, null, null, null, null, "Live diagnostics are not admitted.");
        if (!Monitor.TryEnter(_gate))
            return new RecorderDiagnosticsSnapshot(true, settings.RecordingDiagnostics, false,
                settings.RecordingEnabled, null, null, null, null, null, "Recorder busy; refresh again.");
        try { return ReadDiagnosticsUnderGate(includeHistory); }
        finally { Monitor.Exit(_gate); }
    });

    private RecorderDiagnosticsSnapshot ReadDiagnosticsUnderGate(bool includeHistory)
    {
        var settings = AppSettings.Current;
        var state = State;
        CaptureEngine.Stats? stats = null;
        string? timing = null;
        string? message = null;
        CaptureEngine.ReplayPosition? position = null;
        CaptureEngine.ReplayMemoryStats? memory = null;
        string? backend = null;
        IReadOnlyList<EndpointStatus>? audio = null;
        CaptureEngine.ObsContentHealth? obsContent = null;
        AudioCaptureHealth? audioPlan = null;
        if (IsRunning)
        {
            try
            {
                var sample = CaptureEngine.GetStats();
                if (sample.Running != 0) stats = sample;
                else message = "Native recorder has not reported running statistics.";
                if (_activeDiagnostics && settings.RecordingDiagnostics && stats.HasValue)
                    timing = CaptureEngine.VideoDiagnostics();
                if (includeHistory)
                {
                    string description = (timing ?? CaptureEngine.VideoDiagnostics()).Split('\n')[0];
                    backend = string.IsNullOrWhiteSpace(description) ? null : description;
                    position = CaptureEngine.GetReplayPosition();
                    if (CaptureEngine.TryGetReplayMemoryStats(out var retained)) memory = retained;
                    if (_obsTrial != null) obsContent = CaptureEngine.ReadObsContentHealth();
                    if (_outputAudio is { } output)
                    {
                        string[] roles = new string[_runningEndpointPlan.Length];
                        for (int i = 0; i < roles.Length; ++i) roles[i] = CaptureHealth.Role(_runningEndpointPlan[i]);
                        audioPlan = new(_audioGeneration, output.AudioTracks, output.SplitChat, AudioInputsMuted,
                            AudioLayoutPending, roles);
                    }
                    audio = CaptureEngine.ReadEndpointStatus();
                }
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Capture, "Could not read recorder diagnostics", ex);
                message = "Native recording statistics are unavailable.";
            }
        }
        return new RecorderDiagnosticsSnapshot(false, settings.RecordingDiagnostics,
            IsRunning && _activeDiagnostics, settings.RecordingEnabled, state, IsRunning ? _activeEncoderId : null,
            stats, timing, LastSaveTiming, message) { ActiveVideo = IsRunning ? _activeVideoOptions : null,
                Position = position, ReplayMemory = memory, GraphGeneration = IsRunning ? _replayGeneration : null,
                RecordingSession = IsRunning ? _replaySession : null, BackendDescription = backend, Audio = audio,
                ObsContent = obsContent, AudioPlan = audioPlan,
                LastDiscordGate = includeHistory && settings.RecordingEnabled && settings.DiscordCaptureEnabled
                    ? _discordGate : null };
    }

    private void TraceRecordingTransition(string stage)
    {
        if (!Log.Enabled || !DiagnosticSession.Current.Active) return;
        try
        {
            // Read existing numeric state only. The caller holds the recorder gate;
            // teardown revocation has already happened before its final observation.
            var snapshot = ReadDiagnosticsUnderGate(includeHistory: true);
            Log.Structured(DiagnosticCategory.Capture, "recording-transition", new { stage,
                recording = DiagnosticSession.RecordingData(snapshot, new { status = "not-sampled-at-transition" }) });
        }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Recording transition diagnostics unavailable", ex); }
    }

    internal Task<RecordingPreferenceResult> SetDiagnosticsAsync(bool expected, bool requested) => Task.Run(() =>
    {
        RecordingPreferenceResult result;
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
                return RecordingPreferenceResult.Rejected("Recording settings are not admitted.");
            var settings = AppSettings.Current;
            if (expected != requested && IsRunning && _discordActive)
                return RecordingPreferenceResult.Rejected("Stop the active Discord recording before changing timing sampling.");
            bool manualDiscord = _discordManualRequested;
            result = ChangeDiagnostics(settings, expected, requested,
                value => settings.TrySave(recordingDiagnostics: value),
                active: IsRunning, restart: () =>
                {
                    StopCore(forgetGame: false);
                    _discordManualRequested = manualDiscord && CanRequestManualDiscord(settings);
                    Error = null;
                    if (!settings.RecordingEnabled) return false;
                    ReconcilePersonal();
                    StartPolling();
                    return IsRunning && Error == null && _activeDiagnostics == settings.RecordingDiagnostics;
                },
                failClosed: () =>
                {
                    StopCore(forgetGame: false);
                    Error = "Could not restore recording diagnostics. Recording stopped; retry recording after reviewing settings.";
                });
            if (result.Accepted && expected != requested) Volatile.Write(ref _lastSaveTiming, null);
        }
        StateChanged?.Invoke(State);
        return result;
    });

    internal static RecordingPreferenceResult ChangeDiagnostics(AppSettings settings, bool expected, bool requested,
        Func<bool, bool> persist, bool active, Func<bool> restart, Action failClosed)
    {
        if (settings.RecordingDiagnostics != expected)
            return RecordingPreferenceResult.Rejected("Diagnostics preference changed; refresh before applying.");
        if (expected == requested) return RecordingPreferenceResult.Success;
        if (!persist(requested))
            return RecordingPreferenceResult.Rejected("Could not save timing sampling preference.");
        if (!active || !settings.RecordingEnabled || Restart()) return RecordingPreferenceResult.Success;
        bool restored = false;
        try { restored = settings.RecordingDiagnostics == requested && persist(expected); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Diagnostics rollback could not be saved", ex); }
        if (restored)
        {
            if (Restart()) return RecordingPreferenceResult.Rejected("Timing sampling change failed; previous preference restored.");
            failClosed();
            return RecordingPreferenceResult.Rejected("Previous timing preference restored, but recording could not restart.");
        }
        failClosed();
        return RecordingPreferenceResult.Rejected("Timing sampling change failed and rollback could not be saved. Recording stopped.");

        bool Restart()
        {
            try { return restart(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Capture, "Diagnostics graph reconfiguration failed", ex);
                return false;
            }
        }
    }

    // Explicit recovery is distinct from a master toggle. Never start or
    // reset a live replay just because a status page requested a retry.
    internal Task<RecordingPreferenceResult> RetryRecordingAsync() => Task.Run(() =>
    {
        RecordingPreferenceResult result;
        lock (_gate)
        {
            var settings = AppSettings.Current;
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled || !settings.RecordingEnabled)
                return RecordingPreferenceResult.Rejected("Enable recording before retrying.");
            if (IsRunning) return RecordingPreferenceResult.Rejected("A recording is already active.");
            bool manualDiscord = _discordManualRequested;
            try
            {
                StopCore(forgetGame: false);
                _discordManualRequested = manualDiscord && CanRequestManualDiscord(settings);
                Error = null;
                ReconcilePersonal();
                StartPolling();
                result = IsRunning ? new(true, "Recording graph started; wait for replay readiness.") :
                    Error != null ? RecordingPreferenceResult.Rejected(Error) :
                    new(true, "Recorder armed; waiting for an authorized source.");
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Capture, "Explicit recording retry failed", ex);
                StopCore(forgetGame: false);
                Error = "Recording retry failed. Review recording settings.";
                result = RecordingPreferenceResult.Rejected(Error);
            }
        }
        StateChanged?.Invoke(State);
        return result;
    });
}
