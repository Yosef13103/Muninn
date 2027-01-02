using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Win32;
using Muninn.Discovery;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.Shell;

namespace Muninn.Recording;

public sealed record SavedClip(string Path, string Folder, int Seconds)
{
    internal bool ArchivePending { get; init; }
}

/// <summary>What the recorder is currently doing, for the UI.</summary>
public sealed record RecorderState(bool Running, string? Error, string Summary, IReadOnlyList<string> ChatApps, IReadOnlyList<string> MusicApps)
{
    public RecordingMode Mode { get; init; }
    internal long? ReadyEpoch { get; init; }
    internal bool DisplayDenied { get; init; }
    /// <summary>The window is quiet. Only an earlier, verified replay may be available.</summary>
    internal bool AwaitingFrames { get; init; }
    internal long? RetainedWindowEpoch { get; init; }
    internal long? SaveEpoch => ReadyEpoch ?? (Running && AwaitingFrames && Mode == RecordingMode.GameTriggered &&
        !DisplayDenied && Error == null ? RetainedWindowEpoch : null);
}

internal sealed record ReadyCapture(long Epoch, RecordingMode Mode, string Device, string Summary, long StartedAt, string[] Microphones,
    string? SourceLabel = null)
{
    /// <summary>The game or app being recorded, when there is one.</summary>
    internal string? Subject { get; init; }
}

/// <summary>Instant-replay service: keeps the capture engine running per the settings and saves clips on demand.</summary>
internal sealed partial class Recorder
{
    public static Recorder Instance { get; } = new();

    private readonly object _gate = new();
    private readonly ReplaySaveGate _saveGate = new();
    private Library.ReplayStagingRuntime? _archive;

    internal void StartReplayArchive(Action<string?, IReadOnlyList<Guid?>> attention, Action<ReplaySaveReceipt> cleanupCompleted)
    {
        _archive ??= Library.ReplayStagingRuntime.Create(receipt =>
        {
            var clip = new SavedClip(receipt.Path, receipt.Game, (int)(receipt.ActualVideoDuration?.TotalSeconds ?? 0));
            NotifySaved((clip, receipt));
        }, attention, cleanupCompleted);
        _archive.Start();
    }

    internal Task StopReplayArchiveAsync() => _archive?.StopAsync() ?? Task.CompletedTask;
    internal Library.ArchiveRetryState ArchiveRetryState => _archive?.RetryState ?? Library.ArchiveRetryState.None;
    internal Library.ArchiveRetryOutcome RetryReplayArchive() => _archive?.RetryNow() ?? Library.ArchiveRetryOutcome.NothingPending;
    internal void ResumePendingArchive()
    {
        if (_archive is { RetryState: Library.ArchiveRetryState.Retryable } archive) archive.Wake();
    }
    private readonly Library.RecordingCollectionLookup _collectionLookup = new(TimeSpan.FromMilliseconds(150));
    private readonly ReplaySaveActivityTracker _saveActivity = new();
    private RecordingBufferStatus? _bufferStatus;
    internal ReplaySaveActivity? SaveActivity => _saveActivity.Current;
    internal RecordingBufferStatus? BufferStatus
    {
        get
        {
            var sample = Volatile.Read(ref _bufferStatus);
            return sample != null && Feedback?.Epoch == sample.ReadyEpoch ? sample : null;
        }
    }
    private readonly QuietWindowWatch _quietWindow = new();
    private QuietReplay? _quietReplay;
    internal QuietReplay? QuietReplay => IsRunning ? Volatile.Read(ref _quietReplay) : null;
    internal int ReplayBufferTargetSeconds => IsRunning ? Volatile.Read(ref _replayBufferSeconds) : 0;
    private Voice.VoiceClipping? _voiceClipping;
    private Obs.ObsTrialSession? _obsTrial;
    private volatile bool _obsGameMinimized;
    private readonly MinimizedGameSuspension _minimizedGame=new();
    private volatile string? _minimizedStatus;
    private readonly ReplayMarkers _replayMarkers = new();
    private Guid _replaySession;
    private long _replayGeneration;
    private long _audioGeneration;
    // Guarded by _gate: ordered, cheap enqueue only; admission runs on the queue worker.
    private readonly ReplayAdmissionOrder _admission = new(ReplayAutoConsolidation.Current);
    // Exact completed native snapshots only; never a license to capture new media.
    private readonly Dictionary<Guid, CompletedReplayPublication> _completedPublications = [];
    private Guid _ordinaryStopSession;
    private int _replayBufferSeconds;
    private RecordingVideoOptions? _activeVideoOptions;
    private ImmutableArray<EndpointTrack> _runningEndpointPlan = [];
    private AppAudioSelection? _runningApps;
    private const string AppAudioUnavailable = "A selected audio source is unavailable. Check the running apps and microphone in Audio settings.";

    private bool AudioRouteCurrent(AppSettings settings) =>
        _runningApps == null ? !settings.AppAudio.Enabled :
        _runningApps == settings.AppAudio && (_outputAudio?.Apps is not { Empty: false } || CaptureEngine.AppAudioCurrent());
    private readonly GameDetector _games = new();
    private readonly ForegroundGameHandoff _gameHandoff = new();
    private Timer? _poll;
    private int _pollPeriod;
    private int _pollGeneration;
    private readonly RecordingLifecycle _lifecycle;
    private GameCaptureObservation? _observedGame;
    private string? _manualDisplay;
    private int _manualConsentRevision;
    private long _manualRequestSequence;
    private long _manualAppliedSequence; // guarded by _gate
    private readonly HashSet<string> _manualAuthorized = new(StringComparer.OrdinalIgnoreCase);
    private string? _sessionGameId;
    private string? _sessionGameExecutable;
    private WindowOwner? _sessionCollectionOwner;
    private string? _sessionGame;
    private string? _sessionDisplay;
    private string? _actualMonitorName;
    private string? _captureDevice;
    private string? _captureDisplayIdentity;
    private ReadyCapture? _readyCapture;

    private string[] _captureMicrophones = [];
    private long _captureStartedAt;
    internal bool ManualDesktopRequested => Volatile.Read(ref _manualDisplay) != null
        && AppSettings.Current.AllowsManualDesktop(Volatile.Read(ref _manualConsentRevision));
    private IReadOnlyList<string> _chatApps = [], _musicApps = [];
    private string _summary = "";
    private int? _routingError;
    private string? _lastSaveTiming;

    internal string? LastSaveTiming => AppSettings.Current.RecordingDiagnostics ? Volatile.Read(ref _lastSaveTiming) : null;
    private readonly Dictionary<uint, string> _audioProcesses = [];  // running processes that have had audio
    private string _family = "h264";
    private GameWindowTarget? _captureTarget;
    private string _monitorTarget = "";
    private ReplayDesktopSource? _desktopSource;
    private bool _gameWindowSource;
    private string? _gameFallbackReason;
    private AutomaticObsFallback? _appliedObsFallback;
    // Per verified game/display/settings session: ordered route attempts, sticky refusals and retirements.
    private readonly GameCaptureSessions _gameRoutes = new();
    private readonly CaptureHealthSignal _routeHealth = new();
    private string? _captureNotice;
    private string? _gameWindowLoss;
    private (int Width, int Height) _captureWindowSize;

    public bool IsRunning { get; private set; }
    public string? Error { get; private set; }
    public int VideoKbps { get; private set; }
    public int AudioTracks { get; private set; }
    /// <summary>The currently active graph's target, including per-game FPS overrides.</summary>
    // Snapshot only: presentation must not wait on the recorder's native start/stop lock.
    internal int? PreviewTargetFps => Volatile.Read(ref _activeVideoOptions)?.Fps;
    internal int ActiveTargetFps
    {
        get { lock (_gate) return _activeVideoOptions?.Fps ?? AppSettings.Current.RecordFps; }
    }

    /// <summary>Raised (on a worker thread) when recording starts, stops, fails or chat or music apps change.</summary>
    public event Action<RecorderState>? StateChanged;
    public event Action<SavedClip>? ClipSaved;
    public event Action<ReplaySaveReceipt>? ReplaySaved;
    internal event Action<ReplaySaveFailure>? SaveFailed;

    internal RunningEndpointLane[] ReadRunningEndpointAudio()
    {
        lock (_gate)
        {
            return !IsRunning || _runningEndpointPlan.IsEmpty ? [] :
                EndpointAudio.RunningLanes(_runningEndpointPlan, CaptureEngine.ReadEndpointStatus());
        }
    }

    // Never waits for a start or stop in progress: a busy recorder yields no reading.
    internal AudioGraphReading? ReadAudioGraph()
    {
        if (!Monitor.TryEnter(_gate)) return null;
        try
        {
            var lanes = ReadRunningEndpointAudio();
            return new(lanes.Length == 0 || !IsRunning ? null : _audioGeneration, lanes)
                { AppAudio = IsRunning ? _runningApps : null };
        }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>The active source and its actual capture scope.</summary>
    internal static string CaptureStatusLabel(RecordingMode mode, string? game, string? display, string fallback,
        bool gameWindow = false, string? gameFallback = null, AutomaticObsFallback? obsFallback = null) =>
        mode switch
        {
            RecordingMode.GameTriggered when obsFallback == AutomaticObsFallback.GameWindow =>
                $"Game: {game} · Game window only · Windows Graphics Capture fallback (Windows border). OBS game capture unavailable.",
            RecordingMode.GameTriggered when obsFallback == AutomaticObsFallback.WholeDisplay =>
                $"Game: {game} · Entire display {DisplayLabel(display)} · Desktop Duplication fallback. OBS game capture unavailable.",
            RecordingMode.GameTriggered when gameWindow =>
                $"Game: {game} · Game window only · Windows Graphics Capture (Windows border)",
            RecordingMode.GameTriggered when gameFallback != null =>
                $"Game: {game} · Entire display {DisplayLabel(display)} · Desktop Duplication fallback. {gameFallback}",
            RecordingMode.GameTriggered when !string.IsNullOrWhiteSpace(game) =>
                $"Game: {game} · Entire display {DisplayLabel(display)} · Desktop Duplication",
            RecordingMode.Companion => "Discord",
            RecordingMode.Utility => $"Application: {game} - window only",
            RecordingMode.ManualDesktop => $"Desktop recording · {DisplayLabel(display)}",
            _ => fallback,
        };

    // Discord captures independent HWNDs, but the optional HUD needs a real
    // monitor device. Resolve only from already-authorized source windows;
    // never invent a display or treat "Discord" as a Windows monitor.
    internal static string? ResolveFeedbackDisplay(IReadOnlyList<WindowOwner>? companion,
        string? monitorDevice, Func<WindowOwner, string?> forWindow)
    {
        if (companion == null) return monitorDevice;
        foreach (var owner in companion)
            if (forWindow(owner) is { Length: > 0 } device) return device;
        return null;
    }

    private static string DisplayLabel(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return "(unknown display)";
        const string prefix = @"\\.\DISPLAY";
        return display.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? "Display " + display[prefix.Length..] : display;
    }

    public RecorderState State => ReadState(QuietReplay);
    private RecorderState ReadState(QuietReplay? quiet) => new(IsRunning, Error,
        IsRunning
            ? AppProfile.IsPersonal
                ? _minimizedStatus ?? (_obsTrial is not null ? $"Game: {_sessionGame} - Game window only - OBS hook" +
                    (_obsGameMinimized ? " - Game is minimized; recording continues" : "")
                : CaptureStatusLabel(_discordActive ? RecordingMode.Companion : _utilityActive != null ? RecordingMode.Utility : _lifecycle.Mode,
                    _sessionGame, _sessionDisplay,
                    $"{_summary} · {_captureTarget?.Game ?? _monitorTarget}", _gameWindowSource, _gameFallbackReason, _appliedObsFallback))
                : $"{_summary} · {_captureTarget?.Game ?? _monitorTarget}"
            : _minimizedStatus??_summary, _chatApps, _musicApps)
    {
        Mode = AppProfile.IsPersonal ? (_discordActive ? RecordingMode.Companion : _utilityActive != null ? RecordingMode.Utility :
            ProjectIdleMode(_lifecycle.Mode, AppSettings.Current.RecordingEnabled, IsRunning, _secondaryRecovering, Error)) :
            IsRunning ? RecordingMode.ManualDesktop : RecordingMode.Off,
        ReadyEpoch = Feedback?.Epoch,
        DisplayDenied = AppProfile.IsPersonal && _lifecycle.DisplayDenied,
        AwaitingFrames = quiet != null,
        RetainedWindowEpoch = quiet?.SaveEpoch,
    };

    internal ReadyCapture? Feedback => IsRunning && AppSettings.Current.RecordingEnabled ? Volatile.Read(ref _readyCapture) : null;

    // Automatic conversion waits for saves already in progress before it replaces a clip.
    internal Task WhenSavesIdleAsync() => _saveGate.WhenIdleAsync();

    internal bool IsRecordingSession(Guid session)
    {
        lock (_gate) return session != Guid.Empty && session == _replaySession;
    }

    internal bool TryWithAutomaticRemuxIdle(
        (long Capture, long Save)? expected,
        Func<(long Capture, long Save), bool> action)
    {
        if (!Monitor.TryEnter(_gate))
            return false;

        try
        {
            // Lets the scheduler start between saves, on a settled capture generation.
            return _saveGate.TryWithRemuxIdleVersion(save =>
            {
                var idle = (Capture: _replayGeneration, Save: save);
                return (!expected.HasValue || expected.Value == idle) && action(idle);
            });
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private Recorder()
    {
        _lifecycle = new(StartPersonalGraph, StopGraph, canRetry: () => CaptureEngine.IsAvailable);
        // A display change (a resolution change, a game switching modes) or a sleep can leave the screen capture
        // stale, sending black frames or none; start it again. The replay buffer is kept.
        SystemEvents.DisplaySettingsChanged += (_, _) => RestartCapture();
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == PowerModes.Resume) RestartCapture(resumed: true);
        };
    }

    private void RestartCapture(bool resumed = false)
    {
        Interlocked.Increment(ref _displayTopologyRevision);
        _ = Task.Run(() =>
        {
            RecorderState before, after;
            lock (_gate)
            {
                before = State;
                Guid session = _replaySession;
                if (_ownedFixture is { } fixture)
                {
                    fixture.Revoke();
                    StopCore();
                    Error = "Owned fixture stopped after a display or power event.";
                }
                else if (AppProfile.IsPersonal && _poll != null)
                {
                    if (_utilityActive != null) StopGraph();
                    else if (IsRunning && !_discordActive && (_obsTrial == null || resumed)) CaptureEngine.RestartVideo();
                    // A companion restart needs a fresh window observation.
                    ResetDiscordObservation(stop: true);
                    ReconcilePersonal();
                }
                else if (IsRunning && _replaySession == session)
                {
                    Log.Event(DiagnosticCategory.Capture, "Restarting screen capture after a system event");
                    CaptureEngine.RestartVideo();
                }
                after = State;
            }
            if (after != before) StateChanged?.Invoke(after);
        });
    }

    /// <summary>(Re)starts recording from the current settings, or stops it if recording is turned off.</summary>
    public Task ApplySettingsAsync() => Task.Run(() =>
    {
        lock (_gate) ApplySettingsCore();
        StateChanged?.Invoke(State);
    });

    private void ApplySettingsCore()
    {
        bool enabled = AppSettings.Current.RecordingEnabled;
        if (!enabled) _ownedFixture?.Revoke();
        StopCore(forgetGame: !enabled);
        Error = null;
        if (enabled)
        {
            if (AppProfile.IsPersonal) ReconcilePersonal();
            else StartCore();
            StartPolling();
        }
        else
        {
            _manualDisplay = null;
            _manualAuthorized.Clear();
            _observedGame = null;
        }
    }

    internal Task<bool> SetGameCaptureSourceAsync(AutomaticGameCaptureSource source, string? confirmedDisplay = null) => Task.Run(() =>
    {
        lock (_gate)
        {
            var settings = AppSettings.Current;
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled || confirmedDisplay != null ||
                !CaptureSourcePolicy.CanSelectGameSource(source, CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable))
                return false;
            var previous = settings.AutomaticGameCaptureSource;
            if (previous == source) return true;
            settings.AutomaticGameCaptureSource = source;
            if (!settings.TrySave())
            {
                settings.AutomaticGameCaptureSource = previous;
                return false;
            }
            ApplyGameCaptureSelection();
        }
        StateChanged?.Invoke(State);
        return true;
    });

    internal Task<bool> SetAutomaticObsFallbackAsync(AutomaticObsFallback fallback) => Task.Run(() =>
    {
        lock (_gate)
        {
            var settings = AppSettings.Current;
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled ||
                (fallback != AutomaticObsFallback.None && (fallback == AutomaticObsFallback.Unknown ||
                    CaptureSourcePolicy.ResolveAutomaticObsFallback(fallback, CaptureSourcePolicy.GameWindowOptionsAvailable) != fallback)))
                return false;
            if (settings.AutomaticObsFallback == fallback) return true;
            if (!settings.TrySave(automaticObsFallback: fallback)) return false;
            if (CaptureSourcePolicy.EffectiveGameSource(settings.AutomaticGameCaptureSource, Obs.ObsTrialSession.Requested) ==
                AutomaticGameCaptureSource.Automatic)
                ApplyGameCaptureSelection();
        }
        StateChanged?.Invoke(State);
        return true;
    });

    private void ApplyGameCaptureSelection()
    {
        _gameWindowLoss = null;
        if (_lifecycle.Mode is RecordingMode.GameTriggered or RecordingMode.Recovering or RecordingMode.Unavailable &&
            _manualDisplay == null)
        {
            _lifecycle.Reset(forgetGame: false);
            ReconcilePersonal();
        }
        else if (_lifecycle.Mode == RecordingMode.Armed) Error = null;
    }

    // A saved profile edit may restart only the current authorized game graph.
    // Re-read its effective settings under the same gate as source transitions.
    internal Task RefreshActiveProfileAsync() => Task.Run(() =>
    {
        RecorderState before, after;
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || !AppSettings.Current.RecordingEnabled ||
                _lifecycle.Mode != RecordingMode.GameTriggered || !IsRunning || _sessionGameId == null) return;
            before = State;
            try
            {
                var settings = AppSettings.Current;
                var next = RecordingVideoOptions.Resolve(settings, RecordingVideoOptions.LoadPolicy(_sessionGameId, settings));
                if (next == _activeVideoOptions) return;
                // Invalidate only the graph, preserving handoff and polling state.
                _lifecycle.InvalidateGraph();
                ReconcilePersonal();
            }
            catch (Exception ex)
            {
                // Do not continue recording silently with a rejected profile.
                _lifecycle.FailActive("The current game's recording profile could not be applied.");
                Error = _lifecycle.Error;
                Log.Essential(DiagnosticCategory.Capture, "Applying game recording profile failed", ex);
            }
            after = State;
        }
        if (after != before) StateChanged?.Invoke(after);
    });

    // Permission changes re-evaluate the active source without unconditionally
    // restarting a still-authorized game or a separately confirmed manual capture.
    internal Task<bool> UpdateDisplayPermissionsAsync(Action<AppSettings> update) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            IReadOnlyList<MonitorInfo> connected;
            try { connected = Monitors.List(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Could not enumerate displays for permission change", ex);
                connected = [];
            }
            if (!TryUpdateDisplayPermission(AppSettings.Current, update,
                settings => CaptureSourcePolicy.TryNormalizeManualDefault(settings, connected, s => s.TrySave(), persistUnchanged: true),
                connected: () => connected))
                return false;
            ReconcilePersonal();
            if (AppSettings.Current.RecordingEnabled && _poll == null) StartPolling();
        }
        StateChanged?.Invoke(State);
        return true;
    });

    internal static bool TryUpdateDisplayPermission(AppSettings settings, Action<AppSettings> update, Func<AppSettings, bool> save,
        Func<IReadOnlyList<MonitorInfo>>? connected = null)
    {
        var previous = (settings.AllowedRecordingDisplays, settings.ExcludedGameDisplays, settings.AllowRecordingDisplaysByDefault);
        try
        {
            update(settings);
            // Retiring a broad legacy default must not manufacture exact consent.
            if (previous.AllowRecordingDisplaysByDefault && !settings.AllowRecordingDisplaysByDefault)
                settings.AllowedRecordingDisplays = previous.AllowedRecordingDisplays;
            bool valid = true;
            if (connected != null)
            {
                var added = (settings.AllowedRecordingDisplays ?? []).Where(identity =>
                    CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity) &&
                    (!(previous.AllowedRecordingDisplays ?? []).Contains(identity, StringComparer.OrdinalIgnoreCase) ||
                     (previous.ExcludedGameDisplays ?? []).Contains(identity, StringComparer.OrdinalIgnoreCase))).ToArray();
                if (added.Length > 0)
                {
                    var live = connected();
                    valid = added.All(identity => Monitors.FindPhysicalDisplay(live, identity) != null);
                }
            }
            if (valid && save(settings))
            {
                if (previous.AllowRecordingDisplaysByDefault != settings.AllowRecordingDisplaysByDefault ||
                    !(previous.AllowedRecordingDisplays ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase)
                        .SetEquals(settings.AllowedRecordingDisplays ?? []) ||
                    !(previous.ExcludedGameDisplays ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase)
                        .SetEquals(settings.ExcludedGameDisplays ?? []))
                    settings.InvalidateManualDesktopIntents();
                return true;
            }
        }
        catch
        {
            (settings.AllowedRecordingDisplays, settings.ExcludedGameDisplays, settings.AllowRecordingDisplaysByDefault) = previous;
            throw;
        }
        (settings.AllowedRecordingDisplays, settings.ExcludedGameDisplays, settings.AllowRecordingDisplaysByDefault) = previous;
        return false;
    }

    internal Task<bool> ChangeRecordingEnabledAsync(bool? enabled = null) => Task.Run(() =>
    {
        bool accepted;
        lock (_gate)
        {
            var settings = AppSettings.Current;
            accepted = TryChangeMaster(settings, enabled, value => settings.TrySave(value), ApplySettingsCore);
        }
        if (accepted) StateChanged?.Invoke(State);
        return accepted;
    });

    // Persist and reconcile without releasing the recorder gate between them.
    // Repeating an explicit master setting must not discard the active buffer.
    internal static bool TryChangeMaster(AppSettings settings, bool? enabled, Func<bool, bool> save, Action apply)
    {
        bool requested = enabled ?? !settings.RecordingEnabled;
        // An explicit master command is consent; the guide is optional.
        // Persist migration acknowledgement and the master state in the same save.
        bool legacy = settings.LegacyMigrationReview;
        bool acknowledge = requested && settings.RequiresLegacyMigrationReview;
        if (!acknowledge && requested == settings.RecordingEnabled) return true;
        if (acknowledge) settings.LegacyMigrationReview = false;
        try
        {
            if (!save(requested))
            {
                settings.LegacyMigrationReview = legacy;
                Log.Essential(DiagnosticCategory.Settings, "Could not persist instant replay preference");
                return false;
            }
        }
        catch
        {
            settings.LegacyMigrationReview = legacy;
            throw;
        }
        apply();
        return true;
    }

    internal static bool HasDecodableReplay(CaptureEngine.ReplayPosition? position, long sourceStartUs) =>
        position is { Session: > 0, Source: > 0 } p && sourceStartUs >= 0 && p.FrameUs > sourceStartUs;

    internal async Task CloseReplayIntakeAsync()
    {
        // The native ring retains two seconds beyond the configured buffer.
        // Never keep capture running indefinitely for a hung filesystem.
        try { await _saveGate.CloseIntake().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { Log.Essential(DiagnosticCategory.Capture, "Snapshot drain timed out before stop"); }
    }

    internal Task FinishReplayAdmissionsAsync()
    {
        _archive?.FinishRetries();
        return ReplayAutoConsolidation.Current.FinishAsync(_saveGate.WhenIdleAsync());
    }

    public Task StopAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            lock (_cameraConsent) EndSettingsCameraLocked();
            if (OrdinaryStopAllowed()) _ordinaryStopSession = _replaySession;
            _ownedFixture?.Revoke();
            _manualDisplay = null;
            _manualAuthorized.Clear();
            _observedGame = null;
            if (AppProfile.IsPersonal && !IsRunning) CaptureEngine.DrainAudioOnShutdown();
            try { StopCore(); }
            finally { _ordinaryStopSession = Guid.Empty; }
            Error = null;
        }
        StateChanged?.Invoke(State);
    });

    // Reserve at dispatch, so a queued stop or replacement supersedes an older
    // start even before the recorder worker has entered its serialization gate.
    internal long ReserveManualRequest() => Interlocked.Increment(ref _manualRequestSequence);

    internal Task<bool> SetManualDesktopAsync(long sequence, string? confirmedDisplay, int consentRevision = -1,
        bool onlyIfActive = false, string? expectedDevice = null, AppHost.ManualDesktopIntent? intent = null)
    {
        return Task.Run(() =>
        {
            lock (_gate)
            {
                if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
                var requested = string.IsNullOrWhiteSpace(confirmedDisplay) ? null : confirmedDisplay;
                if (requested == null)
                {
                    // A queued stop is a safety boundary. A newer start may
                    // follow it, but must not erase it before fresh admission.
                    if (!ManualStopCurrent(sequence, Volatile.Read(ref _manualRequestSequence),
                        _manualAppliedSequence)) return false;
                    if (AppSettings.Current.PersistentDesktopEnabled &&
                        !AppSettings.Current.TrySave(persistentDesktopDisplay: "")) return false;
                    _manualAppliedSequence = sequence;
                    if (_manualDisplay == null) return true;
                    if (_lifecycle.Mode == RecordingMode.ManualDesktop && OrdinaryStopAllowed())
                        _ordinaryStopSession = _replaySession;
                    _manualAuthorized.Clear();
                }
                else
                {
                    var settings = AppSettings.Current;
                    if (!ManualRequestCurrent(sequence, Volatile.Read(ref _manualRequestSequence),
                            onlyIfActive, ManualDesktopRequested) ||
                        !settings.AllowsManualDesktop(consentRevision) ||
                        !CaptureSourcePolicy.SupportsManualDesktop(settings.CaptureBackend) ||
                        !CanAdmitManualDisplay(settings, requested, expectedDevice,
                            consentRevision, intent, Monitors.List(), onlyIfActive) ||
                        !ManualRequestCurrent(sequence, Volatile.Read(ref _manualRequestSequence),
                            onlyIfActive, ManualDesktopRequested)) return false;
                    _manualAppliedSequence = sequence;
                    if (!ManualDesktopRequested) _manualAuthorized.Clear();
                    else if (StringComparer.OrdinalIgnoreCase.Equals(requested, _manualDisplay)) return true;
                    _manualConsentRevision = consentRevision;
                    _manualAuthorized.Add(requested);
                }
                _persistentDesktopActive = false;
                _manualDisplay = requested;
                _gameHandoff.Reset();
                try { ReconcilePersonal(); }
                finally { _ordinaryStopSession = Guid.Empty; }
            }
            StateChanged?.Invoke(State);
            return true;
        });
    }

    internal static bool ManualRequestCurrent(long sequence, long latest, bool onlyIfActive, bool active) =>
        sequence == latest && (!onlyIfActive || active);

    internal static bool ManualStopCurrent(long sequence, long latest, long applied) =>
        sequence > applied && sequence <= latest;

    internal static bool CanAdmitManualDisplay(AppSettings settings, string identity, string? expectedDevice,
        int revision, AppHost.ManualDesktopIntent? intent, IReadOnlyList<MonitorInfo> connected, bool onlyIfActive = false) =>
        settings.AllowsManualDesktop(revision) && CaptureSourcePolicy.SupportsManualDesktop(settings.CaptureBackend) &&
        CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity) &&
        (onlyIfActive ? intent == null : intent != null && intent.IsCurrent(settings) && intent.AllowsTarget(identity)) &&
        Monitors.FindPhysicalDisplay(connected, identity) is { } display &&
        !string.IsNullOrWhiteSpace(expectedDevice) &&
        StringComparer.OrdinalIgnoreCase.Equals(display.DeviceName, expectedDevice) &&
        (intent == null || AppHost.CanRequestManualDisplay(settings, display, revision));

    internal Task<bool> CycleManualDisplayAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || !ManualDesktopRequested || _manualDisplay == null) return false;
            var allowed = _manualAuthorized.Where(identity => CaptureSourcePolicy.HasExplicitDisplayPermission(AppSettings.Current, identity))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? next = CaptureSourcePolicy.NextAuthorizedDisplay(Monitors.List(), allowed, _manualDisplay);
            if (next == null) return false;
            _manualDisplay = next;
            ReconcilePersonal();
        }
        StateChanged?.Invoke(State);
        return true;
    });

    private void StartPolling()
    {
        int generation = ++_pollGeneration;
        _pollPeriod = PollPeriodMs(_discordActive);
        _poll = new Timer(_ => Poll(generation), null, _pollPeriod, _pollPeriod);
    }

    private void ReconcilePersonal(bool submitDiscordProbe = true)
    {
        var s = AppSettings.Current;
        _secondaryRecovering = false;
        if (_ownedFixture is { } fixture)
        {
            ReconcileOwnedFixture(s, fixture);
            return;
        }
        // A saved profile can come from a newer OS. Never replace its app
        // selection with desktop audio or retry an unsupported native start.
        if (s.RecordingEnabled && AudioRouting.RequiresUnavailableAppAudio(s.AppAudio, AudioRouting.AppAudioSupported))
        {
            if (_discordActive || _utilityActive != null) StopGraph();
            _lifecycle.Reset(forgetGame: false);
            ClearDiscordRetry();
            Error = AudioRouting.AppAudioUnsupportedMessage;
            return;
        }
        // Resume through normal source/permission checks, never directly
        // start the last target. StopGraph clears pending on retirement.
        if (IsRunning && AudioLayoutPending)
            TryRetireAudioLayout(_saveGate, _directDesktop != null || App.Host?.FullRecordingStatusNow.Active == true, RetireAudioLayout);
        if (IsRunning && !AudioRouteCurrent(s))
        {
            if (_utilityActive is { } failedUtility) { MarkUtilityFailed(failedUtility); StopGraph(); }
            else if (_discordActive) { ScheduleDiscordRetry(); StopGraph(); }
            else _lifecycle.FailActive(AppAudioUnavailable);
            Error = AppAudioUnavailable;
            return;
        }
        if (!MayContinueAppliedObsFallback(s)) _lifecycle.InvalidateGraph();
        IReadOnlyList<MonitorInfo>? displays = null;
        IReadOnlyList<MonitorInfo> Displays() => displays ??= Monitors.List();
        bool AllowsDisplay(string identity) => CaptureSourcePolicy.HasExplicitDisplayPermission(s, identity);
        bool AllowsGameDisplay(string identity) => CaptureSourcePolicy.AllowsGameDisplay(s, identity,
            CaptureSourcePolicy.GameWindowOptionsAvailable, Obs.ObsTrialSession.Requested || _obsTrial != null,
            CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable) &&
            (!IsRunning || _gameFallbackReason == null ||
                !StringComparer.OrdinalIgnoreCase.Equals(identity, _captureDisplayIdentity) ||
                CaptureSourcePolicy.HasExplicitDisplayPermission(s, identity));
        var obsOwner = _obsTrial?.Owner;
        // A previously minimized OBS game can be non-iconic but still parked
        // while Windows restores its coordinates. Defer only this observation.
        // The native display gate still blocks all reads until fully verified.
        if (_obsGameMinimized && IsRunning && _gameWindowSource && s.RecordingEnabled &&
            _manualDisplay == null && _obsTrial is { Current: true } restoring &&
            !GameDetector.IsMinimizedOwner(restoring.Owner) && GameDetector.IsParkedForRestore(restoring.Owner) &&
            CanDeferObsRestore(restoring.Owner, _lifecycle.ActiveGame, _observedGame,
                Win32ObsVerdict(restoring), CaptureEngine.VideoSourceLoss()) &&
            _captureDisplayIdentity is { } previousDisplay && AllowsGameDisplay(previousDisplay) &&
            Monitors.FindPhysicalDisplay(Displays(), previousDisplay) != null)
        {
            _obsGameMinimized = false;
            return;
        }
        // Keep the same verified minimized HWND while suspended, without
        // authorizing another window or automatically starting a new graph.
        var retainMinimized = obsOwner ?? _minimizedGame.RetainOwner(s, _manualDisplay, _lifecycle.ActiveGame);
        // Defer this observation only for a graph already paused by native
        // capture. Its independent deadline and physical-display checks remain
        // active. Never substitute a guessed monitor for an off-screen window.
        if (IsRunning && _gameWindowSource && obsOwner == null &&
            retainMinimized is { } parked && parked == _lifecycle.ActiveGame &&
            _observedGame?.VerifiedTarget?.Owner == parked &&
            GameDetector.IsParkedForRestore(parked) &&
            _captureDisplayIdentity is { } parkedDisplay && AllowsGameDisplay(parkedDisplay) &&
            Monitors.FindPhysicalDisplay(Displays(), parkedDisplay) != null &&
            CaptureEngine.VideoSourceLoss() == CaptureEngine.VideoLoss.WindowPaused)
            return;
        string? WindowDisplay(WindowOwner owner) => retainMinimized == owner && GameDetector.IsMinimizedOwner(owner)
            ? Monitors.ForWindow(owner, out _, includeHidden: true) : Monitors.ForWindow(owner);
        string? AuthorizedDisplay(GameCaptureObservation game) =>
            CaptureSourcePolicy.ResolveGameDisplay(game, Displays(), WindowDisplay)?.CaptureIdentity is { } identity &&
                AllowsGameDisplay(identity) ? identity : null;

        if (s.RecordingEnabled)
            _observedGame = _games.ObserveEligibleGame(_observedGame, (retained, foreground) =>
                _gameHandoff.PreferForeground(retained, foreground, AuthorizedDisplay), retainMinimized);
        else
        {
            _observedGame = null;
            _gameHandoff.Reset();
            _gameWindowLoss = null;
        }

        // An exclusion revokes the current manual grant and any remembered cycle target.
        _manualAuthorized.RemoveWhere(identity => !CaptureSourcePolicy.HasExplicitDisplayPermission(s, identity));
        if (_manualDisplay != null && (!ManualDesktopRequested || !CaptureSourcePolicy.HasExplicitDisplayPermission(s, _manualDisplay)))
        {
            _manualDisplay = null;
            _manualAuthorized.Clear();
        }

        // Persistent desktop is the idle source. Explicit manual sessions retain
        // their prior priority; a saved target cannot silently retarget a display.
        var persistent = _observedGame == null && s.RecordingEnabled && s.PersistentDesktopEnabled
            ? PersistentDesktopTarget(s, Displays()) : null;
        if (_persistentDesktopActive && (_observedGame != null || persistent?.CaptureIdentity != _manualDisplay))
        {
            _manualDisplay = null;
            _manualAuthorized.Clear();
            _persistentDesktopActive = false;
        }
        if (_manualDisplay == null && persistent?.CaptureIdentity is { } persistentId)
        {
            _manualDisplay = persistentId;
            _manualConsentRevision = s.RecordingDisableRevision;
            _manualAuthorized.Add(persistentId);
            _persistentDesktopActive = true;
        }

        if (_directDesktop is { } direct && (_manualDisplay != null || !direct.Current(s) ||
            Monitors.FindPhysicalDisplay(Displays(), direct.Display.CaptureIdentity) != direct.Display))
        {
            _directDesktop = null;
            _lifecycle.InvalidateGraph();
        }
        bool higherPriority = _directDesktop != null || _manualDisplay != null || _observedGame != null;
        if (_utilityActive != null && (higherPriority || !s.RecordingEnabled)) StopGraph();
        if (_discordActive && (higherPriority || !s.DiscordCaptureEnabled))
            StopGraph();
        bool trackMinimized = s.RecordingEnabled && s.SuspendMinimizedGames && _manualDisplay == null && _directDesktop == null &&
            MinimizedGameSuspension.AppliesTo(_observedGame) && _observedGame?.Owner == retainMinimized;
        bool minimized = trackMinimized && retainMinimized is { } owner && GameDetector.IsMinimizedOwner(owner);
        int timeout = MinimizedGameSuspension.TimeoutSeconds(s);
        bool suspend = _minimizedGame.Observe(_observedGame?.Owner, minimized, trackMinimized,
            Environment.TickCount64, timeout);
        _minimizedStatus = null;
        if (suspend || (minimized && obsOwner == null))
        {
            // Do not start a new graph (including a display fallback) from a
            // minimized window. Native keeps only a previously admitted WGC epoch.
            bool paused = !suspend && IsRunning && _gameWindowSource &&
                _lifecycle.CanKeepPaused(_observedGame!, Displays(), WindowDisplay, AllowsGameDisplay) &&
                CaptureEngine.VideoSourceLoss() == CaptureEngine.VideoLoss.WindowPaused;
            if (!paused) _lifecycle.Reconcile(true, null, null, [], WindowDisplay, AllowsGameDisplay);
            _minimizedStatus = paused ? "Game minimized — holding the last frame with audio. Replays can still be saved."
                : "Game minimized — recording suspended. Restore the game to resume.";
            _gameWindowLoss = null;
            Error = null;
            ApplyCamera();
            ObservePersonalReadiness(s);
            return;
        }
        if (_obsTrial is { } closingObs && !GameDetector.IsCurrent(closingObs.Owner))
        {
            var verdict = Win32ObsVerdict(closingObs);
            _gameWindowLoss = ObsDepartureNeedsNoRetry(verdict, _observedGame?.Owner == closingObs.Owner)
                ? null : ObsLossDescription(verdict, false);
        }
        var loss = IsRunning ? CaptureEngine.VideoSourceLoss() : CaptureEngine.VideoLoss.None;
        if (loss == CaptureEngine.VideoLoss.WindowPaused)
        {
            // Managed admission must succeed before the native worker can resume.
            // A different owner, manual priority or changed permission retires it.
            if (!trackMinimized || !_lifecycle.CanKeepPaused(_observedGame!, Displays(), Monitors.ForWindow, AllowsGameDisplay))
                _lifecycle.InvalidateGraph();
            else
            {
                lock (_cameraConsent) { _appliedCamera = null; _cameraConfigured = false; }
                CaptureEngine.SetGameWindowGrace(timeout);
            }
        }
        else if (loss != CaptureEngine.VideoLoss.None && _obsTrial is { } departedObs &&
            ObsDepartureNeedsNoRetry(Win32ObsVerdict(departedObs), _observedGame?.Owner == departedObs.Owner))
        {
            // The eligible game ended; no graph remains to recover. Retire the
            // old replay and let reconciliation choose the next eligible source.
            _gameWindowLoss = null;
            _lifecycle.InvalidateGraph();
        }
        else if (loss != CaptureEngine.VideoLoss.None)
        {
            Log.Essential(DiagnosticCategory.Capture, $"Active capture source was lost ({loss})");
            if (_obsTrial is { } lostTrial)
                Log.Essential(DiagnosticCategory.Capture, $"OBS source status {lostTrial.LeaseDiagnostics}");
            if (_discordActive) { ScheduleDiscordRetry(); StopGraph(); }
            else if (_utilityActive is { } lostUtility) { MarkUtilityFailed(lostUtility); StopGraph(); }
            else if (_gameWindowSource && _obsTrial == null && _lifecycle.RetireHiddenWindow(loss))
            {
                // Target visibility is not an encoder failure. Never reuse the old buffer.
                _gameWindowLoss = null;
            }
            else
            {
                if (_obsTrial is { } failedObs)
                    _gameWindowLoss = ObsLossDescription(Win32ObsVerdict(failedObs),
                        _observedGame?.Owner == failedObs.Owner && AuthorizedDisplay(_observedGame) != null);
                else if (_gameWindowSource || _gameFallbackReason != null || _appliedObsFallback != null)
                    _gameWindowLoss = loss switch
                    {
                        CaptureEngine.VideoLoss.WindowChanged => "The game window closed, moved, or changed.",
                        CaptureEngine.VideoLoss.WindowMinimized => "The game window is minimized.",
                        CaptureEngine.VideoLoss.WindowOccluded => "The game window is covered by another window.",
                        CaptureEngine.VideoLoss.WindowHidden => "The game window is hidden or has no visible content.",
                        CaptureEngine.VideoLoss.DisplayChanged => "The captured display changed or was disconnected.",
                        _ =>_gameWindowSource ? "Windows Graphics Capture stopped delivering game-window video."
                            : "Display fallback stopped delivering video.",
                    };
                _lifecycle.FailActive(_gameWindowLoss ?? $"The display capture was interrupted. {AppProfile.Name} will retry.");
            }
        }
        else if (IsRunning && ObserveUndeliveredRoute(s))
        {
            if (s.AutomaticGameCaptureSource == AutomaticGameCaptureSource.ObsGameHook)
            {
                const string message = "OBS game capture stopped delivering video. Retrying OBS.";
                Log.Essential(DiagnosticCategory.Capture, message);
                _lifecycle.FailActive(message);
            }
            else
            {
                Log.Essential(DiagnosticCategory.Capture, "Capture method retired after sustained frame delivery loss; trying the next permitted method");
                _lifecycle.InvalidateGraph(); // Stop already reset the replay buffer; reconciliation below starts the next route.
            }
        }
        else if (IsRunning && RetireStaleObsContent(s))
            _lifecycle.InvalidateGraph(); // The frozen replay was reset; reconciliation tries the next permitted capture method.
        else if (IsRunning && WindowCaptureDied(s))
        {
            const string message = "Windows Graphics Capture stopped delivering game-window video.";
            Log.Essential(DiagnosticCategory.Capture, "Window capture received nothing while its window kept changing; restarting it");
            if (_utilityActive is { } deadUtility) { MarkUtilityFailed(deadUtility); StopGraph(); }
            else _lifecycle.FailActive(_gameWindowLoss = message);
        }
        else if (IsRunning && Environment.TickCount64 - _captureStartedAt >= 15_000 && CaptureEngine.HasVideoOutput())
            _lifecycle.MarkHealthy();
        var desktop = _manualDisplay ?? _directDesktop?.Display.CaptureIdentity;
        _lifecycle.Reconcile(s.RecordingEnabled, desktop, _observedGame,
            s.RecordingEnabled && (_observedGame != null || desktop != null) ? Displays() : [],
            WindowDisplay, desktop != null ? AllowsDisplay : AllowsGameDisplay,
            retainGameAcrossDisplays: _obsTrial is not null);
        if (_obsTrial is { } retainedObs && _observedGame?.Owner == retainedObs.Owner &&
            CaptureSourcePolicy.ResolveGameDisplay(_observedGame, Displays(), WindowDisplay) is { CaptureIdentity: { } currentIdentity } currentDisplay &&
            AllowsGameDisplay(currentIdentity))
        {
            _captureDisplayIdentity = currentIdentity;
            _captureDevice = currentDisplay.DeviceName;
            _sessionDisplay = currentDisplay.Label;
            if (_readyCapture is { } ready && ready.Device != currentDisplay.DeviceName)
                Volatile.Write(ref _readyCapture, ready with { Device = currentDisplay.DeviceName });
        }
        _obsGameMinimized = _obsTrial?.Owner is { } activeObs && GameDetector.IsMinimizedOwner(activeObs);
        Error = _lifecycle.Error ?? (_lifecycle.Mode == RecordingMode.Armed ? _gameWindowLoss : null);
        bool primaryBusy = higherPriority || _lifecycle.Mode != RecordingMode.Armed;
        var rules = UtilityRecordingPolicy.Get(s);
        var (utility, utilityCoolingDown) = ChooseUtility(s,primaryBusy,rules,Displays);
        if (_utilityActive != null && _utilityActive != utility) StopGraph();
        ReconcileDiscord(s, primaryBusy || UtilityRecordingPolicy.BeforeDiscord(rules,utility), submitDiscordProbe);
        bool utilityFailed = !_discordActive && !primaryBusy && ReconcileUtility(s,utility);
        _secondaryRecovering = s.RecordingEnabled && !primaryBusy && !IsRunning &&
            (utilityCoolingDown || utilityFailed || _discordGate == 5);
        if (_secondaryRecovering)
            Error ??= _discordGate == 5 ? "Discord capture was interrupted; retrying automatically." :
                "Application capture was interrupted; retrying automatically.";
        ApplyCamera();
        ObservePersonalReadiness(s);
    }

    private void ObservePersonalReadiness(AppSettings s)
    {
        long retainedStart = -1;
        var position = IsRunning ? CaptureEngine.GetReplayEpochStatus(out _, out retainedStart) : null;
        bool admitted = IsRunning && s.RecordingEnabled && _captureDevice != null;
        // Revalidate the publication boundary only when a ready interval exists.
        // No extra window/device discovery while the buffer is empty.
        if (admitted && HasDecodableReplay(position, retainedStart))
            admitted = _discordActive ? MaySaveDiscord(s, _discordEvidence.SaveGrant) : MaySaveActiveDisplay(s);
        long? epoch = _readiness.Observe(admitted, position, retainedStart);
        if (!epoch.HasValue) Volatile.Write(ref _readyCapture, null);
        else if (_readyCapture?.Epoch != epoch && _captureDevice is { } device)
            Volatile.Write(ref _readyCapture, new(epoch.Value,
                _discordActive ? RecordingMode.Companion : _utilityActive != null ? RecordingMode.Utility : _lifecycle.Mode, device, State.Summary,
                _captureStartedAt, _captureMicrophones, _obsTrial is not null ? "Game window - OBS hook" : _utilityActive != null ? "Application window" :
                    _appliedObsFallback == AutomaticObsFallback.GameWindow ? "Game window (WGC) · OBS unavailable" :
                    _appliedObsFallback == AutomaticObsFallback.WholeDisplay ? "Entire display (DDA) · OBS unavailable" :
                    _gameWindowSource ? "Game window · WGC" :
                    _gameFallbackReason != null ? "Display (DDA) · WGC unavailable" :
                    _lifecycle.Mode == RecordingMode.GameTriggered ? "Display · DDA" : null) { Subject = _sessionGame });
        Volatile.Write(ref _bufferStatus, RecordingBufferStatus.Create(epoch, position, retainedStart, _replayBufferSeconds));
        QuietReplay? quiet = null;
        if (admitted && !epoch.HasValue && _gameWindowSource && _obsTrial == null && !_discordActive)
        {
            var status = CaptureEngine.ReadWindowCaptureStatus();
            if (status.HasValue)
                quiet = _utilityActive != null ? Muninn.Recording.QuietReplay.From(false, status)
                    : _readiness.ObserveQuietWindow(MaySaveActiveDisplay(s), status);
        }
        Volatile.Write(ref _quietReplay, quiet);
        // How far the replay buffer has moved on, in capture time: overlap groups it has left behind
        // can be combined and converted without waiting for the session to end. Hold the save
        // admission gate so a pinned old snapshot cannot pass it.
        if (epoch.HasValue &&
            s.OverlapMode == ReplayOverlapMode.CombineAfterRecording && position is { } buffered)
            _saveGate.TryWithRemuxIdleVersion(_ =>
                _admission.Advance(new(_replaySession, buffered.Source, retainedStart, buffered.FrameUs)));
        UpdatePollCadence();
    }

    internal static bool CanDeferObsRestore(WindowOwner owner, WindowOwner? active, GameCaptureObservation? observed,
        Obs.TargetVerdict verdict, CaptureEngine.VideoLoss loss) =>
        owner == active && observed?.VerifiedTarget?.Owner == owner &&
        MinimizedGameSuspension.AppliesTo(observed) && verdict == Obs.TargetVerdict.Admitted &&
        loss == CaptureEngine.VideoLoss.None;

    private static Obs.TargetVerdict Win32ObsVerdict(Obs.ObsTrialSession trial) =>
        Obs.ObsTargetAdmission.Evaluate(trial.Target, Obs.Win32TargetProbe.Instance, 0);

    // A vanished, no-longer-observed target is not proof of a crash.
    // An active eligible target failing to deliver video still needs recovery.
    internal static bool ObsDepartureNeedsNoRetry(Obs.TargetVerdict verdict, bool stillObserved) =>
        !stillObserved && verdict is Obs.TargetVerdict.ProcessGone or Obs.TargetVerdict.NoWindow;

    internal static string ObsLossDescription(Obs.TargetVerdict verdict, bool displayAllowed) => verdict switch
    {
        Obs.TargetVerdict.ProcessGone or Obs.TargetVerdict.NoWindow => "The game window closed.",
        Obs.TargetVerdict.Admitted when !displayAllowed => "The game's display is not allowed or could not be verified.",
        Obs.TargetVerdict.Admitted => "OBS game capture was interrupted.",
        _ => "The game window was replaced or could no longer be verified.",
    };

    private static GameCaptureObservation? RefreshEligible(GameCaptureObservation observation) =>
        CaptureSourcePolicy.RefreshEligibleGame(observation with { IsForeground = GameDetector.IsForegroundOwner(observation.Owner) },
            GameDetector.IsObservableOwner, GameCatalogRuntime.Match);

    private string? StartPersonalGraph(CaptureActivation activation)
    {
        var game = activation.GameOwner is { } owner && _observedGame?.Owner == owner ? _observedGame : null;
        var s = AppSettings.Current;
        string? Validate()
        {
            var settings = AppSettings.Current;
            bool permitted = settings.RecordingEnabled && CaptureSourcePolicy.AllowsRecordingDisplay(settings, activation.Display.Identity);
            if (activation.GameOwner == null)
                return permitted && (ManualDesktopRequested || _directDesktop?.Current(settings) == true) &&
                    CaptureSourcePolicy.HasExplicitDisplayPermission(settings, activation.Display.Identity) &&
                    StringComparer.OrdinalIgnoreCase.Equals(_manualDisplay ?? _directDesktop?.Display.CaptureIdentity, activation.Display.Identity) &&
                    Monitors.FindPhysicalDisplay(Monitors.List(), activation.Display.Identity) is { } selected &&
                    (_directDesktop == null || selected == _directDesktop.Display) &&
                    StringComparer.OrdinalIgnoreCase.Equals(selected.DeviceName, activation.Display.Device)
                    ? null : "Manual desktop permission or physical display identity has expired.";
            if (!permitted || !CaptureSourcePolicy.AllowsGameDisplay(settings, activation.Display.Identity,
                CaptureSourcePolicy.GameWindowOptionsAvailable, Obs.ObsTrialSession.Requested, CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable))
                return "Choose an allowed display for automatic game capture.";
            if (game == null || RefreshEligible(game) is not { } current)
                return "The eligible game window is no longer available.";
            return CaptureSourcePolicy.MatchesGameActivation(activation, current, Monitors.List(), Monitors.ForWindow)
                ? null : "The game's verified owner, catalog identity or authorized physical display changed.";
        }
        CaptureEngine.StartResult Start(CaptureEngine.MonitorBackend backend)
        {
            if (Validate() is { } denied) return new(denied);
            if (activation.GameOwner != null &&
                CaptureSourcePolicy.RequiresIndividualGameDisplay(backend) &&
                !CaptureSourcePolicy.HasExplicitDisplayPermission(AppSettings.Current, activation.Display.Identity))
                return new("This capture source requires individual permission for the game's physical display.");
            if (backend == CaptureEngine.MonitorBackend.GameWindowGraphics &&
                !CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable)
                return new("Window capture needs Windows permission. Review Capture & displays.");
            return StartCore(activation.Display.Device, backend, activation.Display.Identity, activation.GameOwner, activation.GameId);
        }
        var source = CaptureSourcePolicy.EffectiveGameSource(s.AutomaticGameCaptureSource, Obs.ObsTrialSession.Requested);
        var fallbackChoice = s.AutomaticObsFallback;
        var fallback = CaptureSourcePolicy.ResolveAutomaticObsFallback(fallbackChoice, CaptureSourcePolicy.GameWindowOptionsAvailable);
        GameCaptureStart result;
        if (activation.GameOwner is null)
        {
            result = CaptureSourcePolicy.StartManualDesktop(s.CaptureBackend, Validate, Start);
        }
        else if (activation.GameOwner is { } routedOwner && GameCaptureRouting.Routes(source, Obs.ObsTrialSession.Requested))
        {
            result = StartRoutedGame(activation, routedOwner, source, fallbackChoice, Validate, Start);
        }
        else if (source == AutomaticGameCaptureSource.Automatic)
        {
            string? ValidateAutomatic() => AppSettings.Current.AutomaticGameCaptureSource != AutomaticGameCaptureSource.Automatic ||
                AppSettings.Current.AutomaticObsFallback != fallbackChoice || Obs.ObsTrialSession.Requested
                ? "Automatic game capture selection changed." : Validate();
            result = Obs.ObsAutomaticAdmission.Start(fallbackChoice, CaptureSourcePolicy.GameWindowOptionsAvailable, ValidateAutomatic,
                () => CaptureSourcePolicy.AutomaticDisplayRefusal(AppSettings.Current, activation.Display.Identity),
                backend => ValidateAutomatic() is { } changed ? new(changed) : Start(backend),
                () => CaptureSourcePolicy.AllowsRecordingDisplay(AppSettings.Current, activation.Display.Identity) ? null :
                    "Game window display permission changed.");
            if (fallback == AutomaticObsFallback.None && fallbackChoice != AutomaticObsFallback.None &&
                result.HookRefusal is { } refusal && result.Error == refusal)
                result = result with { Error = refusal + " Choose a supported Automatic fallback in Capture & displays." };
        }
        else result = CaptureSourcePolicy.StartGame(source, Validate, Start);
        if (result.Error != null)
        {
            if (result.HookRefusal != null) Log.Event(DiagnosticCategory.Capture, "Borderless game capture refused: " + result.HookRefusal);
            return result.Error;
        }
        if (!IsRunning) return "The selected source could not be recorded.";
        var currentSettings = AppSettings.Current;
        if (activation.GameOwner != null && (source != CaptureSourcePolicy.EffectiveGameSource(
                currentSettings.AutomaticGameCaptureSource, Obs.ObsTrialSession.Requested) ||
            source == AutomaticGameCaptureSource.Automatic && fallbackChoice != currentSettings.AutomaticObsFallback))
        {
            StopGraph();
            return "Game capture selection changed during startup.";
        }
        bool needsIndividualPermission = _obsTrial != null || result.FallbackReason != null ||
            result.AppliedObsFallback == AutomaticObsFallback.WholeDisplay ||
            result.AppliedObsFallback != null && fallbackChoice != null;
        if ((Validate() ?? (activation.GameOwner != null && needsIndividualPermission
                ? CaptureSourcePolicy.AutomaticDisplayRefusal(currentSettings, activation.Display.Identity) : null)) is { } invalid)
        {
            StopGraph();
            return invalid;
        }
        _gameFallbackReason = result.FallbackReason;
        _appliedObsFallback = result.AppliedObsFallback;
        if (_appliedObsFallback != null)
            Log.Event(DiagnosticCategory.Capture, "Automatic used the selected fallback because OBS game capture was unavailable");
        _gameWindowLoss = null;
        _sessionGame = game?.VerifiedTarget?.Game;
        _sessionGameId = activation.GameId;
        _sessionGameExecutable = game?.Executable;
        _sessionCollectionOwner = activation.GameOwner;
        if (_gameWindowSource && _obsTrial == null && MinimizedGameSuspension.AppliesTo(game) &&
            currentSettings.SuspendMinimizedGames)
        {
            CaptureEngine.SetGameWindowGrace(MinimizedGameSuspension.TimeoutSeconds(currentSettings));
            if (game is not null) WatchRestore(game.Owner);
        }
        _sessionDisplay = _actualMonitorName ?? activation.Display.Device;
        _captureStartedAt = Environment.TickCount64;
        return null;
    }

    // Automatic and explicit OBS use a per-session attempt. Automatic fallback stays within the verified
    // window unless its saved setting permits an individually allowed display; the legacy OBS
    // fixture trial keeps its fail-closed route. Every start re-verifies owner, display, settings and route permission.
    private GameCaptureStart StartRoutedGame(CaptureActivation activation, WindowOwner owner, AutomaticGameCaptureSource source,
        AutomaticObsFallback? fallbackChoice, Func<string?> validate, Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> start)
    {
        var configured = AppSettings.Current.AutomaticGameCaptureSource;
        bool SettingsCurrent()
        {
            var current = AppSettings.Current;
            return current.RecordingEnabled && current.AutomaticGameCaptureSource == configured &&
                (source != AutomaticGameCaptureSource.Automatic || current.AutomaticObsFallback == fallbackChoice) &&
                !Obs.ObsTrialSession.Requested;
        }
        bool Authorized(CaptureEngine.MonitorBackend route)
        {
            var current = AppSettings.Current;
            var identity = activation.Display.Identity;
            return SettingsCurrent() && route switch
            {
                CaptureEngine.MonitorBackend.ObsGame => CaptureSourcePolicy.AutomaticDisplayRefusal(current, identity) == null,
                CaptureEngine.MonitorBackend.GameWindowGraphics => source == AutomaticGameCaptureSource.Automatic &&
                    CaptureSourcePolicy.GameWindowOptionsAvailable &&
                    CaptureSourcePolicy.AllowsRecordingDisplay(current, identity),
                CaptureEngine.MonitorBackend.MonitorOnlyDuplication => GameCaptureRouting.MayWiden(source, fallbackChoice) &&
                    CaptureSourcePolicy.HasExplicitDisplayPermission(current, identity),
                _ => false,
            };
        }
        var key = new GameCaptureKey(owner, activation.GameId, activation.Display.Identity, activation.Display.Device, source,
            source == AutomaticGameCaptureSource.Automatic ? fallbackChoice : null);
        var run = _gameRoutes.Run(key, CaptureSourcePolicy.GameWindowOptionsAvailable,
            () => SettingsCurrent() && validate() == null, Authorized, start, _ => StopGraph());
        if (run.Error != null) return new(run.Error, HookRefusal: run.HookRefusal);
        if (GameCaptureRouting.NoticeText(run.Notice, run.Preferred, run.Adopted) is { } notice)
        {
            Volatile.Write(ref _captureNotice, notice);
            Log.Event(DiagnosticCategory.Capture, "Preferred capture method did not latch; a permitted alternative is recording");
        }
        return new(null, HookRefusal: run.HookRefusal,
            AppliedObsFallback: run.Adopted switch
            {
                CaptureEngine.MonitorBackend.GameWindowGraphics => AutomaticObsFallback.GameWindow,
                CaptureEngine.MonitorBackend.MonitorOnlyDuplication => AutomaticObsFallback.WholeDisplay,
                _ => null
            });
    }

    /// <summary>A one-shot, nonmodal fallback notice for the shell; null when nothing new needs saying.</summary>
    internal string? TakeCaptureNotice() => Interlocked.Exchange(ref _captureNotice, null);

    private bool ObserveUndeliveredRoute(AppSettings s)
    {
        if (_gameRoutes.Active is null || _sessionCollectionOwner is not { } owner || _captureDisplayIdentity is not { } display)
            return false;
        var stats = Stats();
        long now = Environment.TickCount64;
        _routeHealth.Observe(_gameRoutes.Graph, now, stats.Running != 0, stats.Fps, PreviewTargetFps ?? 0, stats.DroppedFrames);
        bool drawable = GameDetector.IsObservableOwner(owner) && !GameDetector.IsMinimizedOwner(owner);
        return _gameRoutes.ObserveDelivery(now, _routeHealth.State, _routeHealth.LastReading, drawable,
            s.RecordingEnabled && MaySaveActiveDisplay(s), owner, display) is not null;
    }

    // A hook that keeps publishing an identical picture while the same authorized game window keeps changing is
    // retired once per game session; static content, a missing or unauthorized window route, or a refused probe keeps OBS.
    private bool RetireStaleObsContent(AppSettings s)
    {
        if (!CaptureSourcePolicy.GameWindowOptionsAvailable || _gameRoutes.Active != CaptureEngine.MonitorBackend.ObsGame || !s.RecordingEnabled || !MaySaveActiveDisplay(s) ||
            _sessionCollectionOwner is not { } owner || _captureDisplayIdentity is not { } display)
            return false;
        bool drawable = GameDetector.IsObservableOwner(owner) && !GameDetector.IsMinimizedOwner(owner);
        if (_gameRoutes.ObserveContent(Environment.TickCount64, drawable, owner, display,
                () => CaptureEngine.ReadObsContentHealth() is { } health ? (Environment.TickCount64 * 1000, health) : null,
                target => CaptureEngine.ProbeWindowMotion(target, GameCaptureSessions.ContentProbeDurationMs)) is null)
            return false;
        Volatile.Write(ref _captureNotice, "OBS game capture stopped updating the game picture. Trying the next permitted capture method.");
        Log.Essential(DiagnosticCategory.Capture, "OBS game capture retired after confirmed stale content; trying the next permitted method");
        return true;
    }

    // An unchanged window and a dead capture session are equally silent. Only motion seen in the same authorized window
    // retires the graph; it then restarts on the same route, never a wider one.
    private bool WindowCaptureDied(AppSettings s)
    {
        if (!_gameWindowSource || _obsTrial != null || (_utilityActive?.Owner ?? _sessionCollectionOwner) is not { } owner ||
            _captureDisplayIdentity is not { } display || CaptureEngine.ReadWindowCaptureStatus() is not { } status) return false;
        bool permitted = status.QuietUs >= QuietWindowWatch.ProbeAfterQuietUs && s.RecordingEnabled &&
            GameDetector.IsObservableOwner(owner) && MaySaveActiveDisplay(s);
        return _quietWindow.Observe(Environment.TickCount64, status, permitted, owner, display,
            target => CaptureEngine.ProbeWindowMotion(target, GameCaptureSessions.ContentProbeDurationMs, quietWindow: true));
    }

    // An explicit OBS request is never reinterpreted as desktop capture.
    internal static GameCaptureStart StartRequestedObsGame(Func<string?> validate,
        Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> start)
    {
        var error = validate();
        if (error != null) return new(error);
        return new(start(CaptureEngine.MonitorBackend.ObsGame).Error);
    }

    private CaptureEngine.StartResult StartCore(string? display = null, CaptureEngine.MonitorBackend? fixedBackend = null,
        string? displayIdentity = null, WindowOwner? gameOwner = null, string? gameId = null,
        Companion.DiscordGroupDecision? companion = null, Companion.DiscordCompositionOptions? discordComposition = null, bool utility = false)
    {
        var s = AppSettings.Current;
        Error = null;
        var backend = fixedBackend ?? s.CaptureBackend;
        var fixture = _ownedFixture;
        if (fixture != null && (!s.RecordingEnabled || !FixtureCurrent(fixture, s) ||
            !OwnedUtilityFixtureScope.MatchesNativeTarget(fixture.Target, backend, display, displayIdentity, gameOwner, utility, companion != null)))
            return new("Owned fixture scope denies this capture source.");
        if (!CaptureEngine.IsAvailable)
        {
            Error = "The recording engine (MuninnCapture.dll) is missing.";
            return new(Error);
        }
        Obs.ObsTrialSession? pendingObs=null;
        CaptureDisplay[]? obsDisplays = null;
        try
        {
            var policy = AppProfile.IsPersonal && gameOwner != null && !utility ? RecordingVideoOptions.LoadPolicy(gameId, s) : null;
            var videoOptions = RecordingVideoOptions.Resolve(s, policy);
            CaptureEngine.Initialize();
            var monitor = companion == null
                ? CaptureSourcePolicy.SelectMonitor(Monitors.List(), display ?? s.RecordMonitor, AppProfile.IsPersonal)
                : null;
            if (companion == null && (monitor == null || (displayIdentity != null &&
                !string.Equals(monitor.CaptureIdentity, displayIdentity, StringComparison.OrdinalIgnoreCase))))
            {
                Error = "The selected monitor is unavailable. Choose a connected display to start recording.";
                return new(Error);
            }

            var available = VideoEncoders.GetAvailableAsync().GetAwaiter().GetResult();
            string? encoder = fixture != null && !CaptureSourcePolicy.UtilityWindowAvailable
                ? OwnedUtilityFixtureScope.SelectWin10Encoder(videoOptions, available)
                : videoOptions.SelectEncoder(available, policy?.EncoderId is { Length: > 0 });
            if (fixture != null && !CaptureSourcePolicy.UtilityWindowAvailable && encoder == null)
                return new("The qualified Win10 owned-window route requires the available HEVC NVENC encoder.");
            if (encoder == null)
            {
                Error = policy?.EncoderId is { Length: > 0 } || policy?.Codec is GameRecordingCodec.H264 or GameRecordingCodec.Hevc or GameRecordingCodec.Av1
                    ? "The game profile encoder is unavailable. Choose another encoder or reset its override."
                    : "No graphics card video encoder works on this PC (NVIDIA, AMD or Intel). Updating the graphics driver may help.";
                return new(Error);
            }

            // The aspect ratio is for the monitor: a game recorded by its window is taken as it is.
            string aspect = videoOptions.Aspect;
            bool obsGame=backend==CaptureEngine.MonitorBackend.ObsGame;
            bool gameWindow = backend == CaptureEngine.MonitorBackend.GameWindowGraphics || obsGame;
            if (obsGame && (!AppProfile.IsPersonal || gameOwner is null || companion is not null))
                return new("Bundled OBS game capture is not authorized.");
            bool cloakedMirror = companion != null && s.DiscordCloakedMirror;
            var (sourceWidth, sourceHeight) = companion == null ? (monitor!.Width, monitor.Height)
                : (discordComposition ?? Companion.DiscordCompositionOptions.Default).InitialCanvas(companion,
                    videoOptions.Resolution, Companion.ActivityProbe.IsDrawable,
                    owner => Companion.ActivityProbe.DrawableDimensions(owner, cloakedMirror));
            if (gameWindow && gameOwner is { } owner)
            {
                (sourceWidth, sourceHeight) = GameDetector.WindowSize(owner.Handle);
                sourceWidth &= ~7;
                sourceHeight &= ~1;
            }
            if (companion != null || gameWindow) aspect = "";
            var area = RecordingPresets.Area(sourceWidth, sourceHeight, aspect);
            bool cropped = aspect != "" && (area.Width != sourceWidth || area.Height != sourceHeight);
            var (w, h) = RecordingPresets.OutputSize(area.Width, area.Height, videoOptions.Resolution);
            if (w < 16 || h < 16)
            {
                Error = gameWindow ? "The game window is minimized or too small to record." : "The configured capture area is too small for this display.";
                return new(Error);
            }
            bool scaled = w != area.Width || h != area.Height;
            int captureFps = companion == null ? videoOptions.Fps : Math.Min(60, videoOptions.Fps);
            string family = VideoEncoders.Find(encoder)?.Family ?? "h264";
            VideoKbps = RecordingPresets.VideoKbps(videoOptions.Quality, w, h, captureFps, family, videoOptions.TargetKbps);
            // The scoped fixture cannot enumerate or substitute a microphone
            // or a default playback endpoint even if settings drift.
            var audioPlan = fixture == null ? AudioSourcePlan.Create(s, CaptureEngine.EnumMicrophones)
                : new AudioSourcePlan([], [], false, false, false, 0);
            var (endpoints, mics, separateMics, splitChat, splitMusic, audioTracks) = audioPlan;
            if (audioPlan.Apps is { } apps && !apps.IsCurrent()) return new(Error = AppAudioUnavailable);
            AudioTracks = audioTracks;

            if (companion != null && (!_discordEvidence.IsCurrent(_discordEvidence.VerifiedAt) ||
                _discordTopologyRevision != Volatile.Read(ref _displayTopologyRevision)))
                return new("The Discord capture authorization has expired.");
            if (obsGame)
            {
                var obsOwner = gameOwner!.Value;
                if (_observedGame is not { } observed || observed.Owner != obsOwner ||
                    RefreshEligible(observed) is not { } admitted || admitted.Match.Entry?.Id != gameId ||
                    string.IsNullOrEmpty(gameId) || displayIdentity == null || monitor == null ||
                    !CaptureSourcePolicy.HasExplicitDisplayPermission(s, displayIdentity) ||
                    Obs.ObsTargetAdmission.Describe(obsOwner.Handle.ToInt64(), Obs.Win32TargetProbe.Instance) is not { } target)
                    return new("The exact OBS game and display are no longer authorized.");
                var source = CaptureSourcePolicy.EffectiveGameSource(s.AutomaticGameCaptureSource, Obs.ObsTrialSession.Requested);
                obsDisplays = Monitors.List().Where(m => m.CaptureIdentity is { } id &&
                    CaptureSourcePolicy.HasExplicitDisplayPermission(s, id))
                    .Select(m => new CaptureDisplay(m.DeviceName, m.CaptureIdentity!)).ToArray();
                bool Current()
                {
                    var current = AppSettings.Current;
                    if (!current.RecordingEnabled ||
                        source is not (AutomaticGameCaptureSource.Automatic or AutomaticGameCaptureSource.ObsGameHook) ||
                        CaptureSourcePolicy.EffectiveGameSource(current.AutomaticGameCaptureSource, Obs.ObsTrialSession.Requested) != source ||
                        Obs.ObsTargetAdmission.Describe(obsOwner.Handle.ToInt64(), Obs.Win32TargetProbe.Instance) != target)
                        return false;
                    var fresh = RefreshEligible(admitted);
                    if (fresh == null || fresh.Match.Entry?.Id != gameId ||
                        !StringComparer.OrdinalIgnoreCase.Equals(fresh.Executable, admitted.Executable)) return false;
                    var physical = Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(obsOwner));
                    return physical != null && StringComparer.OrdinalIgnoreCase.Equals(physical.Identity, displayIdentity) &&
                        StringComparer.OrdinalIgnoreCase.Equals(physical.Device, monitor.DeviceName) &&
                        CaptureSourcePolicy.HasExplicitDisplayPermission(current, physical.Identity);
                }
                int adapter = CaptureEngine.qc_obs_display_adapter(monitor.DeviceName);
                if (adapter < 0) return new("The OBS display adapter is unavailable.", ObsUnavailable: true);
                try
                {
                    pendingObs = Obs.ObsTrialSession.StartBundled(obsOwner, target, Current, w, h, captureFps, adapter, s.CaptureCursor);
                }
                catch (Obs.ObsGameUnavailableException ex)
                {
                    return new(ex.Message, ObsUnavailable: true);
                }
            }
            bool diagnostics = s.RecordingDiagnostics;
            if (fixture != null && (!s.RecordingEnabled || !FixtureCurrent(fixture, s) ||
                !OwnedUtilityFixtureScope.MatchesNativeTarget(fixture.Target, backend, display, displayIdentity, gameOwner, utility, companion != null) ||
                endpoints is not { Count: 0 } || mics.Count != 0 || splitChat || splitMusic || separateMics ||
                s.CaptureCursor || captureFps is < 10 or > 60 || videoOptions.ReplaySeconds is < 2 or > 30 ||
                w > 1280 || h > 720 || !fixture.TryBeginNativeStart()))
                return new("Owned fixture native capture admission refused.");
            var result = CaptureEngine.StartWithStatus(monitor?.DeviceName ?? "", aspect, captureFps,
                companion != null || gameWindow || scaled ? w : 0, companion != null || gameWindow || scaled ? h : 0, encoder, VideoKbps,
                RecordingPresets.AudioKbps, videoOptions.ReplaySeconds, fixture == null && s.CaptureCursor, splitChat, splitMusic, mics, separateMics, endpoints,
                new() { Backend = cloakedMirror ? CaptureEngine.MonitorBackend.DiscordDwmMirror : backend,
                    Preset = videoOptions.NvencPreset, Diagnostics = diagnostics ? 1 : 0 },
                displayIdentity, gameOwner, companion, discordComposition,
                companion == null ? 0 : _discordEvidence.GrantUntil, _discordDisplays.Monitor, pendingObs,
                obsDisplays: obsDisplays, showDiscordBorder: s.DiscordShowCaptureBorder, appAudio: audioPlan.Apps);
            Error = result.Error;
            if (Error != null)
            {
                Log.Essential(DiagnosticCategory.Capture, "Capture engine failed to start");
                return result;
            }
            // Adopt the successful native graph before any subsequent work can throw.
            _obsTrial=pendingObs; pendingObs=null;
            ++_audioGeneration;
            _outputAudio = audioPlan;
            _runningApps = audioPlan.Apps;
            _mixerOutputs = audioPlan.Apps?.Mixer is { Enabled: true } mix ? mix.Layout() : null;
            _refreshLiveMixer = _mixerOutputs != null;
            AudioLayoutPending = AudioInputsMuted = false;
            IsRunning = true;
            if (_runningApps?.Mixer is { Enabled:true } mixer && fixture == null)
            {
                try { CaptureEngine.RefreshMixer(mixer); }
                catch { StopGraph(); return new(Error = AppAudioUnavailable); }
            }
            if (!AudioRouteCurrent(s))
            {
                StopGraph();
                return new(Error = AppAudioUnavailable);
            }
            if (fixture != null && !FixtureCurrent(fixture, s))
            {
                StopGraph();
                return new("Owned fixture authorization expired during start.");
            }
            if (mics.Count > 0 || endpoints?.Count > 0)
                Log.Event(DiagnosticCategory.Audio, "Capture audio tracks configured");

            _runningEndpointPlan = audioPlan.Lanes?.ToImmutableArray() ?? [];
            _replaySession = Guid.NewGuid();
            Interlocked.Increment(ref _replayGeneration);
            _replayBufferSeconds = videoOptions.ReplaySeconds;
            _activeVideoOptions = videoOptions;
            _activeEncoderId = encoder;
            _activeDiagnostics = diagnostics;
            _family = family;
            _captureTarget = null;
            _gameWindowSource = gameWindow;
            _desktopSource = companion == null ? backend switch
            {
                CaptureEngine.MonitorBackend.MonitorOnlyDuplication or CaptureEngine.MonitorBackend.GameDisplayFallback =>
                    new(monitor!.DeviceName, ReplayCaptureBackend.DesktopDuplication),
                CaptureEngine.MonitorBackend.MonitorOnlyGraphics => new(monitor!.DeviceName, ReplayCaptureBackend.WindowsGraphicsCapture),
                _ => null,
            } : null;
            // Discord captures windows rather than monitors, but the optional
            // recording HUD is placed on a physical display. Never pass "Discord"
            // as its device name: ClipNotificationOverlay requires a real GDI
            // display such as \\.\DISPLAY2.
            _captureDevice = ResolveFeedbackDisplay(companion?.Targets, monitor?.DeviceName, Monitors.ForWindow);
            _captureDisplayIdentity = displayIdentity;
            _captureMicrophones = fixture == null ? Muninn.Shell.MicrophoneIndicatorSignal.SelectedMicrophones(s) : [];
            _actualMonitorName = companion != null ? "Discord" :
                string.IsNullOrWhiteSpace(monitor!.FriendlyName) ? monitor.DeviceName : monitor.FriendlyName;
            _monitorTarget = obsGame ? "Game window · OBS Game Capture" : gameWindow ? "Application window" :
                cloakedMirror ? "Discord (window mirror)" :
                companion != null ? "Discord" : _desktopSource?.Backend switch
            {
                ReplayCaptureBackend.DesktopDuplication => $"Desktop · {monitor!.Label} · Desktop Duplication",
                ReplayCaptureBackend.WindowsGraphicsCapture => $"Desktop · {monitor!.Label} · Windows Graphics Capture (capture border may appear)",
                _ => monitor!.Label,
            };
            _captureWindowSize = default;
            if (endpoints != null) (_chatApps, _musicApps) = ([], []);
            lock (_audioProcesses) _audioProcesses.Clear();
            _summary = $"{h}p{captureFps}{(cropped ? $" {aspect}" : "")} · {family.ToUpperInvariant()} · {RecordingPresets.Label(videoOptions.Quality)}" +
                       (_runningApps != null ? $" · App audio ({audioTracks})" :
                        endpoints == null ? "" : endpoints.Count == 0 ? " · video only" : $" · {endpoints.Count} endpoint audio tracks");
            Log.Event(DiagnosticCategory.Capture, "Recorder started");
            TraceRecordingTransition("started");
            Volatile.Read(ref _voiceClipping)?.Connect();
            return default;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Essential(DiagnosticCategory.Capture, "Starting the recorder failed", ex);
            if (IsRunning) StopGraph();
            return new(Error);
        }
        finally
        {
            // Includes a returned native startup error as well as an exception:
            // never release a pending host before native consumption has stopped.
            if (pendingObs is { } unadopted)
                Obs.ObsTrialSession.ReleaseOrdered(unadopted.Revoke, CaptureEngine.Stop, unadopted.Dispose);
        }
    }

    private void StopCore(bool forgetGame = true)
    {
        Volatile.Write(ref _lastSaveTiming, null);
        ++_pollGeneration;
        _poll?.Dispose();
        _poll = null;
        _minimizedGame.Reset();_minimizedStatus=null;
        _gameHandoff.Reset();
        ResetDiscordObservation(stop: true);
        if (_utilityActive != null) StopGraph();
        _utilityRetry.Clear();
        _secondaryRecovering = false;
        _discordManualRequested = false;
        if (AppProfile.IsPersonal)
        {
            _lifecycle.Reset(forgetGame);
            if (forgetGame) _gameWindowLoss = null;
        }
        else StopGraph();
    }

    private bool OrdinaryStopAllowed()
    {
        if (!AppProfile.IsPersonal || !IsRunning || _ownedFixture != null || _utilityActive != null ||
            _discordActive || !_completedPublications.Values.Any(p => p.Boundary.Session == _replaySession))
            return false;
        try
        {
            return MaySaveActiveDisplay(AppSettings.Current) && AppliedFallbackTargetCurrent() &&
                (_sessionCollectionOwner is not { } owner || GameDetector.IsCurrent(owner)) &&
                !CaptureEngine.VideoSourceLost();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Essential(DiagnosticCategory.Capture, "Could not verify the retiring recording source", ex);
            return false;
        }
    }

    private void StopGraph()
    {
        _directDesktop = null;
        WatchRestore(null);
        // The ordinary-stop disposition applies only to the exact retiring graph.
        // A disappeared OBS process is positively checked; unreadable/reused targets
        // and all generic reconfiguration, loss or privacy revocation fail closed.
        bool ordinaryStop = _ordinaryStopSession != Guid.Empty && _ordinaryStopSession == _replaySession ||
            _sessionCollectionOwner is { } retiringGame && _observedGame?.Owner != retiringGame &&
            _utilityActive == null && !_discordActive && GameProcessExited(retiringGame);
        _ordinaryStopSession = Guid.Empty;
        _gameRoutes.Detach();
        _ownedFixture?.Revoke();
        // Before the recording (and its microphone stem) goes away: nothing more is heard or saved by voice.
        Volatile.Read(ref _voiceClipping)?.Disconnect();
        _readiness.Reset();
        Volatile.Write(ref _readyCapture, null);
        Volatile.Write(ref _bufferStatus, null);
        Volatile.Write(ref _quietReplay, null);
        Guid endingSession;
        // Same gate as the save boundary: once the generation moves, no save of this
        // session can enqueue, so End/Abort below is the session's last queue item.
        lock (_gate)
        {
            endingSession = _replaySession;
            if (IsRunning) TraceRecordingTransition("stopping-after-revocation");
            Interlocked.Increment(ref _replayGeneration);
        }
        bool released = false;
        bool stopNative = IsRunning;
        IsRunning = false;
        lock (_cameraConsent)
        {
            _appliedCamera = null;
            _cameraConfigured = false;
        }
        if (_discordActive)
        {
            _discordEvidence.Revoke();
            _discordLeaseTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        _discordActive = false;
        _utilityActive = null;
        _discordDisplays.Clear();
        var obsTrial=_obsTrial; _obsTrial=null; _obsGameMinimized=false;
        try
        {
            if (obsTrial != null)
                Obs.ObsTrialSession.ReleaseOrdered(obsTrial.Revoke, CaptureEngine.Stop, obsTrial.Dispose);
            else if (stopNative) CaptureEngine.Stop();
            released = true;
        }
        finally
        {
            try { EndAdmission(endingSession, released, ordinaryStop); }
            finally { ClearGraphState(); }
        }
    }

    // A successful stop ends the session once; a stop that threw aborts it so no
    // group is combined from a graph whose native shutdown was not verified.
    private static bool GameProcessExited(WindowOwner owner)
    {
        try
        {
            using var process = Process.GetProcessById(checked((int)owner.ProcessId));
            return process.HasExited;
        }
        catch (ArgumentException) { return true; } // No running process with that PID.
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or OverflowException)
        { return false; }
    }

    private void EndAdmission(Guid session, bool stopped, bool ordinary)
    {
        try
        {
            lock (_gate)
            {
                foreach (var pending in _completedPublications.Values.Where(p => p.Boundary.Session == session))
                    pending.Retire(ordinary, stopped);
                _admission.Ended(session, stopped, drainPending: ordinary);
                Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "publication-session-end",
                    session, stopped, ordinary, pending = _completedPublications.Values.Count(p => p.Boundary.Session == session) });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Failure(DiagnosticCategory.Library, "Automatic replay combination left clips separate", ex);
        }
    }

    private void ClearGraphState()
    {
        _runningEndpointPlan = [];
        _runningApps = null;
        _outputAudio = null;
        _mixerOutputs = null;
        _refreshLiveMixer = false;
        AudioLayoutPending = AudioInputsMuted = false;
        _replaySession = Guid.Empty;
        _activeVideoOptions = null;
        _activeEncoderId = null;
        _activeDiagnostics = false;
        Volatile.Write(ref _lastSaveTiming, null);
        _replayMarkers.Clear();
        (_sessionGame, _sessionGameId, _sessionDisplay, _desktopSource) = (null, null, null, null);
        (_gameWindowSource, _gameFallbackReason) = (false, null);
        _appliedObsFallback = null;
        _sessionGameExecutable = null;
        _sessionCollectionOwner = null;
        _actualMonitorName = null;
        _captureDevice = null;
        _captureDisplayIdentity = null;
        _captureMicrophones = [];
        (_chatApps, _musicApps) = ([], []);
        _summary = "";
    }

    // The native window worker may resume only after managed re-admission. A
    // targeted WinEvent wakes the normal poll instead of waiting up to two seconds.
    // Keep install/removal on the same message-pumping thread and never take the
    // recorder gate there. The periodic poll remains the fallback if hooks fail.
    private sealed record RestoreWatch(WindowOwner Owner);
    private RestoreWatch? _restoreWatch;
    private IntPtr _restoreHook;
    private const uint MinimizeEnd = 0x0017;
    private delegate void RestoreProc(IntPtr hook, uint kind, IntPtr hwnd, int obj, int child, uint thread, uint time);
    private static readonly RestoreProc RestoreCallback = OnRestore;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, RestoreProc callback,
        uint process, uint thread, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    private void WatchRestore(WindowOwner? target)
    {
        if (_restoreWatch?.Owner == target) return;
        var watch = target is { } owner ? new RestoreWatch(owner) : null;
        Volatile.Write(ref _restoreWatch, watch);
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(Volatile.Read(ref _restoreWatch), watch)) return;
            if (_restoreHook != IntPtr.Zero) UnhookWinEvent(_restoreHook);
            _restoreHook = watch == null ? IntPtr.Zero : SetWinEventHook(MinimizeEnd, MinimizeEnd,
                IntPtr.Zero, RestoreCallback, watch.Owner.ProcessId, watch.Owner.ThreadId, 0);
        });
    }

    private static void OnRestore(IntPtr hook, uint kind, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        var recorder = Instance;
        if (hook != recorder._restoreHook || kind != MinimizeEnd ||
            Volatile.Read(ref recorder._restoreWatch) is not { } watch || watch.Owner.Handle != hwnd) return;
        _ = recorder.WakeAfterRestore(watch);
    }

    private async Task WakeAfterRestore(RestoreWatch watch)
    {
        // MinimizeEnd may precede a usable client rectangle. Bound retries for
        // parked Windows 11 surfaces and a busy save gate.
        foreach (int delay in new[] { 40, 100, 200 })
        {
            await Task.Delay(delay).ConfigureAwait(false);
            if (!ReferenceEquals(Volatile.Read(ref _restoreWatch), watch)) return;
            Poll(Volatile.Read(ref _pollGeneration), watch);
            lock (_gate)
                if (!ReferenceEquals(_restoreWatch, watch) || !IsRunning ||
                    CaptureEngine.VideoSourceLoss() != CaptureEngine.VideoLoss.WindowPaused) return;
        }
    }

    private void Poll(int generation, RestoreWatch? restore = null)
    {
        // Wait briefly instead of skipping a whole cycle when a save or status
        // read holds the gate; a skipped cycle ages the Discord observation.
        if (!Monitor.TryEnter(_gate, PollGateWaitMs)) return;
        var before = State;
        try
        {
            if (generation != _pollGeneration || (restore != null &&
                (!ReferenceEquals(_restoreWatch, restore) || _lifecycle.ActiveGame != restore.Owner ||
                 !_gameWindowSource || _obsTrial != null || !IsRunning))) return;
            var s = AppSettings.Current;
            if (AppProfile.IsPersonal) ReconcilePersonal();
            if (!IsRunning) return;
            if (!AppProfile.IsPersonal)
            {
                _games.Poll();
                if (s.PreferGameWindow) UpdateCaptureWindow(s);
            }
            if (_ownedFixture == null && _refreshLiveMixer && _runningApps?.Mixer is { Enabled:true } mixer && _runningApps == s.AppAudio)
                CaptureEngine.RefreshMixer(mixer, _mixerOutputs);
            if (_ownedFixture != null || _runningApps != null || s.AppAudio.Enabled || s.UseAudioEndpoints) return;

            var processes = ProcessScan.Snapshot();
            var chat = ChatApps.Find(processes);
            var music = MusicApps.Find(processes);
            List<uint> chatPids = RecordingPresets.SplitChat(s) ? [.. chat.Select(c => c.Pid)] : [];
            List<uint> musicPids = RecordingPresets.SplitMusic(s) ? [.. music.Select(m => m.Pid)] : [];
            var plan = PlanAudio(processes, chatPids, musicPids);
            CaptureEngine.SetAudioProcesses(plan);
            var chatNames = chat.Select(c => c.Name).Distinct().ToList();
            var musicNames = music.Select(m => m.Name).Distinct().ToList();
            if (!chatNames.SequenceEqual(_chatApps) || !musicNames.SequenceEqual(_musicApps))
            {
                (_chatApps, _musicApps) = (chatNames, musicNames);
            }
        }
        catch (Exception ex)
        {
            Log.Essential(DiagnosticCategory.Capture, "Recorder poll failed", ex);
            if (AppProfile.IsPersonal)
            {
                if (_utilityActive is { } failedUtility) { MarkUtilityFailed(failedUtility); StopGraph(); }
                else if (_discordActive) { ScheduleDiscordRetry(); StopGraph(); }
                else _lifecycle.FailActive("Capture stopped because the current source could not be verified.");
                Error = _lifecycle.Error ?? "Capture stopped because the current source could not be verified.";
            }
        }
        finally
        {
            var after = State;
            Monitor.Exit(_gate);
            if (after != before) StateChanged?.Invoke(after);
        }
    }

    /// <summary>
    /// "Prefer game window capture": the game in the foreground is recorded by its window, still when you tab out of
    /// it, until it closes; the monitor otherwise. Only starting or leaving a game switches, so the replay buffer
    /// isn't cut short by tabbing out.
    /// </summary>
    private void UpdateCaptureWindow(AppSettings s)
    {
        var target = GameDetector.SelectTarget(_captureTarget, _games.ForegroundGame, GameDetector.IsCurrent);
        IntPtr window = target?.Owner.Handle ?? IntPtr.Zero;
        var size = window != IntPtr.Zero ? GameDetector.WindowSize(window) : default;
        if (window != IntPtr.Zero && (size.Width < 64 || size.Height < 64)) return; // minimized: carry on as it was
        if (target?.Owner == _captureTarget?.Owner && size == _captureWindowSize) return;
        _captureTarget = target;
        _captureWindowSize = size;
        if (window == IntPtr.Zero)
        {
            CaptureEngine.SetCaptureWindow(IntPtr.Zero, 0, 0, 0);
            Log.Event(DiagnosticCategory.Capture, "Recording the monitor again after the game window closed");
            StateChanged?.Invoke(State);
            return;
        }
        var options = _activeVideoOptions ?? RecordingVideoOptions.Resolve(s, null);
        var (w, h) = RecordingPresets.OutputSize(size.Width & ~7, size.Height & ~1, options.Resolution);
        int kbps = RecordingPresets.VideoKbps(options.Quality, w, h, options.Fps, _family, options.TargetKbps);
        CaptureEngine.SetCaptureWindow(window, w, h, kbps);
        Log.Event(DiagnosticCategory.Capture, "Recorder switched to game window capture");
        StateChanged?.Invoke(State);
    }

    private AudioRouting.Plan PlanAudio(IReadOnlyList<ProcessScan.Entry> processes, List<uint> chat, List<uint> music)
    {
        uint self = (uint)Environment.ProcessId;
        try
        {
            lock (_audioProcesses)
            {
                // Without chat or music apps, Desktop is simply everything else.
                if (chat.Count + music.Count > 0) AudioRouting.Remember(_audioProcesses, processes, CoreAudio.SessionProcessIds());
                else _audioProcesses.Clear();
                var plan = AudioRouting.Make(processes, chat, music, () => _audioProcesses.Keys.ToHashSet(), ProcessScan.ExePath, self);
                _routingError = null;
                return plan;
            }
        }
        catch (Exception ex)
        {
            // Can't list the apps with audio: leave out just the first separated app, as with only one.
            if (ex.HResult != _routingError) Log.Failure(DiagnosticCategory.Audio, "Listing the apps with audio failed", ex);
            _routingError = ex.HResult;
            return new AudioRouting.Plan(chat.Concat(music).DefaultIfEmpty(self).First(), [], chat, music);
        }
    }

    public CaptureEngine.Stats Stats() => IsRunning ? CaptureEngine.GetStats() : default;

    /// <summary>Marks the most recent encoded frame. A marker alone does not keep footage in the replay buffer.</summary>
    public LiveReplayMarker? TryAddReplayMarker(string? label = null)
    {
        lock (_gate)
        {
            if (!IsRunning || (AppProfile.IsPersonal && !AppSettings.Current.RecordingEnabled) ||
                CaptureEngine.GetReplayPosition() is not { } position) return null;
            var game = _discordActive ? "Discord" : _utilityActive?.Rule.Name ?? _captureTarget?.Game;
            return _replayMarkers.Add(position, _replaySession, game ?? "Desktop", game ?? _monitorTarget, label);
        }
    }

    /// <summary>
    /// Voice clipping connected to each recording's selected microphone stem from start to stop. None by default:
    /// only an explicit opt-in attaches one. Replacing or removing it disconnects the previous one.
    /// </summary>
    internal void AttachVoiceClipping(Voice.VoiceClipping? clipping)
    {
        if (_ownedFixture != null && clipping != null) return;
        var previous = Interlocked.Exchange(ref _voiceClipping, clipping);
        if (ReferenceEquals(previous, clipping)) return;
        previous?.Disconnect();
        if (clipping != null && IsRunning) clipping.Connect();
    }

    /// <summary>Voice clipping on the native recording's selected microphone stem that saves through <see cref="SaveClipAsync"/>.</summary>
    internal Voice.VoiceClipping CreateVoiceClipping(Voice.VoiceTrigger trigger, Action<string>? diagnostic = null) =>
        new(trigger, new Voice.NativeVoiceMicSource(), () => SaveClipAsync(), diagnostic, ownsTrigger: true);

    /// <summary>Saves the buffer to the clips folder, under the game being played.</summary>
    public async Task<SavedClip?> SaveClipAsync(long? receivedTick = null) => (await SaveCoreAsync(null, CancellationToken.None, receivedTick))?.Clip;

    /// <summary>Saves the available portion of a requested replay. Cancellation is honored until publication.</summary>
    public async Task<ReplaySaveReceipt?> SaveReplayAsync(int requestedSeconds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestedSeconds);
        return (await SaveCoreAsync(requestedSeconds, cancellationToken))?.Receipt;
    }

    private sealed record SaveRequest(CaptureEngine.ReplayPosition Position, long SourceStartUs,
        int Seconds, Guid SessionId, ReplayAdmissionOrder.Boundary Admission, ReplayMarkers.Candidate[] Markers,
        DateTimeOffset RequestedAt, long PositionAtTick, double SaveGateWaitMs);

    internal event Action<int>? SaveAccepted;
    // Raised only for a direct save to a known hard drive, where the durable result takes a while.
    internal event Action<int>? SaveProgress;
    internal event Action<ReplaySaveReceipt>? ReplayPublished;

    private async Task<(SavedClip Clip, ReplaySaveReceipt Receipt)?> SaveCoreAsync(int? requestedSeconds, CancellationToken cancellationToken, long? receivedTick = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long enteredTick = Stopwatch.GetTimestamp();
        long requestTick = receivedTick is > 0 && receivedTick <= enteredTick ? receivedTick.Value : enteredTick;
        long frequency = Stopwatch.Frequency;
        long requestClockUs = requestTick / frequency * 1_000_000L + requestTick % frequency * 1_000_000L / frequency;
        var settings = AppSettings.Current;
        long? requestedAtTick = settings.RecordingDiagnostics ? requestTick : null;
        if (requestedAtTick.HasValue)
            Log.Event(DiagnosticCategory.Capture, FormattableString.Invariant($"Replay dispatch: receipt to recorder {Stopwatch.GetElapsedTime(requestTick, enteredTick).TotalMilliseconds:F1} ms."));
        DateTimeOffset requestedAt = DateTimeOffset.Now - Stopwatch.GetElapsedTime(requestTick);
        long generation = Volatile.Read(ref _replayGeneration);
        var state = State;
        bool personal = AppProfile.IsPersonal;
        bool requireReady = personal && requestedSeconds == null;
        if (ReplaySaveFailure.CheckRequest(state, personal, requireReady) is { } failure)
        {
            Log.Structured(DiagnosticCategory.Capture, "save", new
            {
                stage = "request-rejected", graph = generation, reason = "capture-not-ready",
                mode = state.Mode.ToString(), state.Running, readyEpoch = state.ReadyEpoch,
                state.AwaitingFrames, state.RetainedWindowEpoch, state.DisplayDenied
            });
            SaveFailed?.Invoke(failure);
            return null;
        }

        long? readyEpoch = requireReady ? state.SaveEpoch : null;
        int seconds = requestedSeconds ?? Volatile.Read(ref _replayBufferSeconds);
        var capturedBoundary = _admission.Capture(Guid.Empty, generation, settings, personal) with
        {
            Topology = Volatile.Read(ref _displayTopologyRevision)
        };
        Log.Structured(DiagnosticCategory.Capture, "save", new
        {
            stage = "request-admission", saveId = capturedBoundary.DiagnosticId, graph = generation, seconds
        });
        // The legacy capture path retains its immediate native position.
        var legacyPosition = personal ? null : CaptureEngine.GetReplayPosition();
        long gateRequestedAt = requestedAtTick.HasValue ? Stopwatch.GetTimestamp() : 0;
        async Task<(SavedClip Clip, ReplaySaveReceipt Receipt)?> SaveRetained(ReplaySaveGate.SnapshotLease lease)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double saveGateWaitMs = requestedAtTick.HasValue ? Stopwatch.GetElapsedTime(gateRequestedAt).TotalMilliseconds : 0;
            SaveRequest request;
            if (!Monitor.TryEnter(_gate, TimeSpan.FromMilliseconds(500)))
            {
                Log.Structured(DiagnosticCategory.Capture, "save", new
                {
                    stage = "request-rejected", saveId = capturedBoundary.DiagnosticId, graph = generation,
                    reason = "recorder-gate-expired", saveGateWaitMs
                });
                SaveFailed?.Invoke(new("The recording source is still busy; the replay request expired.", false));
                return null;
            }
            try
            {
                var current = AppSettings.Current;
                bool discord = _discordActive;
                if (!IsRunning || generation != _replayGeneration ||
                    !capturedBoundary.Current(current) ||
                    (personal && !(discord ? MaySaveDiscord(current, _discordEvidence.SaveGrant) : MaySaveActiveDisplay(current))))
                    throw new IOException("The recording session or permission changed.");
                long sourceStart = 0;
                if ((personal ? CaptureEngine.GetReplayEpochPositionAt(requestClockUs, out sourceStart) : legacyPosition) is not { } position)
                    throw new IOException("The requested replay interval is no longer available.");
                long positionTick = Stopwatch.GetTimestamp();
                // Explicit-duration calls historically bypass live readiness. They must
                // never gain access to an older WGC endpoint without its observed epoch.
                if (personal && _gameWindowSource && _obsTrial == null && !discord &&
                    position.EventUs - position.FrameUs > Muninn.Recording.QuietReplay.MinimumQuietUs)
                    readyEpoch = state.SaveEpoch ?? throw new IOException(NativeUi.UiText.Get("capture.quiet.reason"));
                if (personal) _readiness.RequireSavePosition(readyEpoch, position, sourceStart);
                Guid session = _replaySession;
                var boundary = capturedBoundary with
                {
                    Session = session,
                    Discord = discord,
                    Desktop = _desktopSource != null && _utilityActive == null && !discord && _lifecycle.Mode == RecordingMode.ManualDesktop
                };
                request = new(position, sourceStart, seconds, session, boundary,
                    _replayMarkers.Snapshot(position, session).Where(m => m.Sequence <= position.Sequence).ToArray(),
                    requestedAt, positionTick, saveGateWaitMs);
            }
            catch (IOException ex)
            {
                Log.Structured(DiagnosticCategory.Capture, "save", new
                {
                    stage = "request-rejected", saveId = capturedBoundary.DiagnosticId, graph = generation,
                    reason = "source-or-interval-unavailable", code = ex.HResult
                });
                SaveFailed?.Invoke(new(ex.Message, false));
                return null;
            }
            finally { Monitor.Exit(_gate); }
            return await _saveActivity.RunAsync(request.Seconds,
                () => SaveOnWorkerAsync(requestedSeconds, generation, readyEpoch, requestedAtTick, request, cancellationToken, lease)).ConfigureAwait(false);
        }
        return await _saveGate.RunRetainedAsync(SaveRetained, cancellationToken, () =>
        {
            try { SaveAccepted?.Invoke(seconds); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Clip acceptance notification failed", ex); }
        }, reason =>
        {
            Log.Structured(DiagnosticCategory.Capture, "save", new
            {
                stage = "request-rejected", saveId = capturedBoundary.DiagnosticId, graph = generation,
                reason = reason switch
                {
                    ReplaySaveGate.Rejection.Capacity => "snapshot-capacity",
                    ReplaySaveGate.Rejection.ShuttingDown => "shutting-down",
                    ReplaySaveGate.Rejection.StagingPressure => "staging-pressure",
                    _ => "retention-expired"
                }
            });
            SaveFailed?.Invoke(new(reason switch
            {
                ReplaySaveGate.Rejection.Capacity => "Two replay snapshots are already pending.",
                ReplaySaveGate.Rejection.ShuttingDown => "Recording is stopping.",
                ReplaySaveGate.Rejection.StagingPressure => "Pending clip storage is full; wait for earlier clips to finish writing.",
                _ => "The earlier snapshot took too long; the requested replay interval expired."
            }, false));
        }).ConfigureAwait(false);
    }

    private async Task<(SavedClip Clip, ReplaySaveReceipt Receipt)?> SaveOnWorkerAsync(int? requestedSeconds, long generation,
        long? readyEpoch, long? requestedAtTick, SaveRequest request, CancellationToken cancellationToken, ReplaySaveGate.SnapshotLease lease)
    {
        long diagnosticStarted = Stopwatch.GetTimestamp();
        Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "worker-start", saveId = request.Admission.DiagnosticId,
            session = request.SessionId, graph = generation, readyEpoch, nativeSession = request.Position.Session,
            source = request.Position.Source, sequence = request.Position.Sequence, frameUs = request.Position.FrameUs,
            requestedUs = request.Position.EventUs, videoAgeUs = request.Position.EventUs - request.Position.FrameUs,
            request.Seconds, request.SaveGateWaitMs, timingAvailable = requestedAtTick.HasValue });
        using var activity = Muninn.Shell.BackgroundActivity.Begin("Saving clip");
        string? staged = null;
        string? stagedIdentity = null;
        bool complete = false;
        bool proofCleanupTransferred = false;
        CaptureEngine.ProofOwnership proofOwnership = default;
        string? stagedProofPath = null;
        ReplaySegmentCatalog? catalog = null;
        ReplayAdmissionOrder.Boundary? admission = request.Admission;
        bool admissionSettled = false;
        CompletedReplayPublication? completedPublication = null;
        (SavedClip Clip, ReplaySaveReceipt Receipt)? durable = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            long workerStarted = Stopwatch.GetTimestamp();
            var s = AppSettings.Current;
            int seconds = request.Seconds;
            CaptureEngine.ReplayPosition position = request.Position;
            long sourceStartUs = request.SourceStartUs;
            ReplayMarkers.Candidate[] candidates = request.Markers;
            Guid sessionId = request.SessionId;
            int gameLookback;
            ReplayDesktopSource? desktopSource;
            bool gameWindowSource;
            bool obsGameWindowSource;
            bool utilityWindowSource;
            string? gameContext;
            string? gameId;
            Library.RecordingCollectionRoute collectionRoute;
            bool gameTriggered;
            EndpointTrack[] savedEndpointPlan;
            EndpointTrack[] savedEndpointPreferences;
            bool discordCapture;
            long? discordGrant;
            lock (_gate)
            {
                discordCapture = _discordActive;
                discordGrant = discordCapture ? _discordEvidence.SaveGrant : null;
                if (!IsRunning || generation != _replayGeneration || _replaySession != sessionId ||
                    !request.Admission.Current(s) ||
                    (AppProfile.IsPersonal && !(discordCapture ? MaySaveDiscord(AppSettings.Current, discordGrant) :
                    MaySaveActiveDisplay(s))))
                    throw new IOException("The recording session has ended.");
                // Revalidate the captured epoch; never substitute a newer endpoint.
                if (AppProfile.IsPersonal)
                    _readiness.RequireSavePosition(readyEpoch, position, sourceStartUs);
                desktopSource = _desktopSource;
                utilityWindowSource = _utilityActive != null;
                gameWindowSource = _gameWindowSource && !utilityWindowSource;
                obsGameWindowSource = gameWindowSource && _obsTrial != null;
                // Markers were captured with the accepted endpoint.
                gameLookback = requestedSeconds.HasValue ? Math.Min(seconds, _replayBufferSeconds) : seconds;
                gameContext = AppProfile.IsPersonal ? _sessionGame : _captureTarget?.Game ?? _games.GameForClip(gameLookback);
                gameId = _sessionGameId;
                gameTriggered = _lifecycle.Mode == RecordingMode.GameTriggered;
                collectionRoute = AppProfile.IsPersonal && gameTriggered
                    ? Library.RecordingCollections.CaptureRoute(s, gameId, _sessionGameExecutable,
                        _sessionCollectionOwner, _observedGame)
                    : new();
                savedEndpointPlan = _runningEndpointPlan.ToArray();
                savedEndpointPreferences = _runningApps == null ? s.EndpointTracks.ToArray() : [];
            }
            var initialAudioMix = AppProfile.IsPersonal
                ? RecordingAudioMix.Capture(savedEndpointPlan, savedEndpointPreferences) : null;
            long positionAtTick = request.PositionAtTick;
            var anchors = candidates.Select(item => new CaptureEngine.ReplayAnchor { Sequence = item.Sequence, OffsetUs = -1 }).ToArray();
            string folder = gameContext ?? "Desktop";
            string mediaTitle = desktopSource != null || gameWindowSource || utilityWindowSource || discordCapture
                ? $"{folder} · {ReplaySaveReceipt.DescribeSource(desktopSource, false, gameWindowSource, utilityWindowSource, discordCapture, obsGameWindowSource)}"
                : folder;
            string folderName = Library.RecordingCollections.DefaultSaveSubfolder(s, folder);
            // Replay API callers require an immediately stable public path. The
            // SSD route admits ordinary hotkeys only, never owned capture.
            var archive = _archive;
            string? physicalRoot = null;
            var store = AppProfile.IsPersonal && requestedSeconds == null && !discordCapture &&
                !utilityWindowSource && _ownedFixture == null && archive != null
                ? archive.Plan(request.Admission, out physicalRoot) : null;
            string dir = AppProfile.IsPersonal
                ? Library.RecordingCollections.SaveDirectory(s, gameTriggered ? gameId : null, folderName,
                    request.Admission.Root, prepare: store == null)
                : Path.Combine(request.Admission.Root, folderName);
            if (ClipLibrary.IsMomentsPath(dir)) throw new IOException("Choose a clips folder outside the Moments archive.");
            if (_ownedFixture is { } fixture && !fixture.SafeMediaPath(dir))
                throw new IOException("Owned fixture output escaped its disposable media directory.");
            if (!AppProfile.IsPersonal) Directory.CreateDirectory(dir);
            string? archiveDirectory = physicalRoot == null ? null :
                Path.Combine(physicalRoot, Path.GetRelativePath(request.Admission.Root, dir));
            string snapshotDirectory = store?.MediaDirectory ?? dir;
            using var diskSave = AppProfile.IsPersonal ? Library.ReplayDiskAdmission.Current.BeginSave(snapshotDirectory) : null;
            DateTimeOffset requestedAt = request.RequestedAt;
            if (AppProfile.IsPersonal) _ = SaveStem(s.ClipFilenameTemplate, folder, requestedAt);
            if (store == null && archive?.IsHdd(request.Admission.Root) == true)
            {
                try { SaveProgress?.Invoke(seconds); }
                catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Clip progress notification failed", ex); }
            }

            long toUs = position.FrameUs;
            // An epoch can begin off the frame grid while older packets remain in the ring.
            long fromUs = Math.Max(sourceStartUs, toUs - seconds * 1_000_000L);
            bool SourceAuthorized(bool afterPublication = false, bool stagedComplete = false)
            {
                lock (_gate)
                {
                    var settings = AppSettings.Current;
                    if (!IsRunning || generation != _replayGeneration ||
                        _replaySession != sessionId || _discordActive != discordCapture ||
                        !request.Admission.Current(settings) ||
                        request.Admission.Topology != Volatile.Read(ref _displayTopologyRevision))
                        return false;
                    // A durable Discord replay already passed the fresh-frame gate at public rename.
                    // Layout transitions can delay the next frame without changing the encoder epoch.
                    // A completed native desktop save has already verified its requested
                    // interval. A slow flush or quiet desktop must not require a second
                    // frame. Still check live session/source, target, permission and loss.
                    bool sameEpoch = gameWindowSource && !obsGameWindowSource && !discordCapture
                        ? CaptureEngine.ReadWindowCaptureStatus() is { QuietUs: >= 0 } window &&
                          window.Session == position.Session && window.Source == position.Source
                        : stagedComplete && desktopSource != null && !discordCapture
                        ? CaptureEngine.IsDesktopPublicationEpochCurrent(position)
                        : DesktopReplayEpochAdmissible(afterPublication, admission?.Desktop == true,
                        () => discordCapture && afterPublication
                            ? CaptureEngine.IsDiscordReplayEpochCurrent(position)
                            : CaptureEngine.GetReplayEpochPosition(out _) is { } current &&
                              current.Session == position.Session && current.Source == position.Source);
                    if (!sameEpoch) return false;
                    return discordCapture ? MaySaveDiscord(settings, discordGrant) :
                        (!gameTriggered || _sessionCollectionOwner is not { } owner || GameDetector.IsCurrent(owner)) &&
                        MaySaveActiveDisplay(settings) && ReplayTargetCurrent(settings, gameWindowSource && !obsGameWindowSource);
                }
            }

            if (AppProfile.IsPersonal && (sessionId == Guid.Empty || position.Source <= 0 || fromUs >= toUs))
                throw new IOException("No decodable replay interval is available for the current recording source yet.");

            // Preserve the original encoded Personal replay as Matroska; MP4 is
            // a deliberate export/share format, not a capture-time transcode.
            string extension = ReplayOriginalFormat.Extension(AppProfile.IsPersonal);
            string stagingPath = staged = ClipNaming.ReserveStagingPath(snapshotDirectory, extension);
            stagedIdentity = MediaSource.Capture(stagingPath).Stamp.Identity;
            CaptureEngine.ReplaySpan span = default;
            CaptureEngine.ReplayVideo video = default;
            if (AppProfile.IsPersonal)
            {
                // Packet evidence is optional: without a private proof path the MKV still saves.
                try
                {
                    catalog = ReplaySegmentCatalog.Current;
                    stagedProofPath = catalog.ReserveProofPath();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    System.Security.SecurityException or Microsoft.Data.Sqlite.SqliteException or
                    InvalidDataException or ArgumentException or NotSupportedException or TypeInitializationException)
                {
                    Log.Essential(DiagnosticCategory.Library, StandardReplayPublication.Describe(
                        StandardReplayPublication.Stage.ProofRegistration, ex));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            // Register before native acquires its save lease. Stop may drain native
            // and close the graph before this worker resumes. Registration alone
            // never authorizes a failed, shortened or foreign-source result.
            lock (_gate)
            {
                if (AppProfile.IsPersonal && !SourceAuthorized())
                    throw new IOException("The recording session has ended.");
                if (AppProfile.IsPersonal && _ownedFixture == null && !discordCapture && !utilityWindowSource &&
                    admission != null)
                {
                    string? display = _obsTrial is { } obs
                        ? ResolveObsSaveDisplay(Monitors.List(), Monitors.ForWindow(obs.Owner, out _,
                            includeHidden: GameDetector.IsMinimizedOwner(obs.Owner)))?.CaptureIdentity
                        : _captureDisplayIdentity;
                    if (display != null && _lifecycle.Mode is RecordingMode.GameTriggered or RecordingMode.ManualDesktop)
                    {
                        completedPublication = new(admission, _lifecycle.Mode, display,
                            explicitDisplay: _obsTrial != null || _appliedObsFallback != null || _gameFallbackReason != null ||
                                _lifecycle.Mode == RecordingMode.ManualDesktop,
                            obs: _obsTrial != null || Obs.ObsTrialSession.Requested);
                        _completedPublications.Add(admission.DiagnosticId, completedPublication);
                        _admission.RegisterPending(admission);
                    }
                }
            }
            if (_ownedFixture is { } scoped && !scoped.SafeMediaPath(stagingPath))
                throw new IOException("Owned fixture staging path is no longer contained.");
            long nativeStarted = requestedAtTick.HasValue ? Stopwatch.GetTimestamp() : 0;
            string? error = AppProfile.IsPersonal
                ? CaptureEngine.SaveReplayRangeWithProof(stagingPath, fromUs, toUs, mediaTitle, position,
                    out span, out video, out _, stagedProofPath, out proofOwnership, anchors,
                    roundStartForward: false)
                : CaptureEngine.SaveReplay(stagingPath, seconds, mediaTitle, position,
                    requestedSeconds.HasValue, anchors, out span, out video);
            long nativeFinished = requestedAtTick.HasValue ? Stopwatch.GetTimestamp() : 0;
            var nativeMedia = error == null ? MediaSource.Capture(stagingPath) : null;
            if (error == null && (stagedIdentity == null || nativeMedia!.Stamp.Identity != stagedIdentity))
                throw new IOException("The reserved replay staging file changed.");
            if (requestedAtTick is long start)
            {
                double nativeMs = Stopwatch.GetElapsedTime(nativeStarted, nativeFinished).TotalMilliseconds;
                lock (_gate)
                {
                    if (s.RecordingDiagnostics && generation == _replayGeneration && IsRunning)
                    {
                        double dispatchMs = Stopwatch.GetElapsedTime(start, positionAtTick).TotalMilliseconds;
                        double prepareMs = Stopwatch.GetElapsedTime(workerStarted, nativeStarted).TotalMilliseconds;
                        Volatile.Write(ref _lastSaveTiming, FormattableString.Invariant(
                            $"Replay save: request to position {dispatchMs:F0} ms, worker dispatch {Stopwatch.GetElapsedTime(positionAtTick, workerStarted).TotalMilliseconds:F0} ms, preparation {prepareMs:F0} ms, native snapshot and mux {nativeMs:F0} ms."));
                    }
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (error != null)
            {
                Log.Essential(DiagnosticCategory.Capture,
                    StandardReplayPublication.Describe(StandardReplayPublication.Stage.NativeSave, null));
                SaveFailed?.Invoke(new(error, false));
                return null;
            }
            if (AppProfile.IsPersonal && (span.LastUs != toUs || span.FirstUs > fromUs ||
                span.FirstSource != position.Source || span.LastSource != position.Source))
                throw new IOException("The exact requested replay interval has expired; no shortened replacement was published.");
            // The native save receipt already contains the encoded timing.
            // Do not launch FFprobe for every Personal MKV save during gameplay.
            // The original request clock (not completion time) anchors capture.
            DateTimeOffset capture = AppProfile.IsPersonal
                ? requestedAt - ReplayMarkers.Time(Math.Max(0, position.EventUs - span.FirstUs))
                : requestedAt;
            DateTimeOffset? capturedAt = AppProfile.IsPersonal
                ? capture : Mp4Info.Read(stagingPath).CaptureTime?.ToLocalTime();
            capture = capturedAt ?? capture;
            // Name by the save request, not the first kept frame: partially
            // filled buffers saved seconds apart share a start and would
            // otherwise collide into (2)..(n). Capture time stays in details.
            string stem = AppProfile.IsPersonal ? SaveStem(s.ClipFilenameTemplate, folder, requestedAt)
                : $"{folder} {requestedAt:yyyy-MM-dd HH-mm-ss}";
            cancellationToken.ThrowIfCancellationRequested();
            // Freeze publication authorization only after an exact native result and
            // the original live grant are both verified, before potentially slow I/O.
            bool CompletedStopAuthorized() => completedPublication?.CanPublishAfterStop(AppSettings.Current) == true &&
                request.Admission.Topology == Volatile.Read(ref _displayTopologyRevision);
            // The exact native interval is now muxed to its owned staging path.
            // Free the replay slot before forced flush/catalog work; commit in order.
            long stagedBytes = nativeMedia!.Stamp.Bytes;
            long publicationQueued = Stopwatch.GetTimestamp();
            Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "snapshot-complete",
                saveId = request.Admission.DiagnosticId, bytes = stagedBytes, firstUs = span.FirstUs, lastUs = span.LastUs,
                route = store != null ? "ssd" : requestedSeconds != null ? "direct-api" :
                    discordCapture || utilityWindowSource ? "direct-companion" : "direct",
                request.SaveGateWaitMs, requestToSnapshotMs = requestedAtTick is long requestStart
                    ? Stopwatch.GetElapsedTime(requestStart, nativeFinished).TotalMilliseconds : (double?)null });
            Task turn = lease.BeginPublicationAsync(stagedBytes);
            var pressure = _saveGate.Pressure;
            Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "publication-queued",
                saveId = request.Admission.DiagnosticId, pressure.Pending, pressure.Bytes });
            await turn.ConfigureAwait(false);
            Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "publication-start",
                saveId = request.Admission.DiagnosticId, waitMs = Stopwatch.GetElapsedTime(publicationQueued).TotalMilliseconds });
            cancellationToken.ThrowIfCancellationRequested();
            long? clipBytes = null;
            if (AppProfile.IsPersonal && s.ClipStorageLimitGB > 0)
            {
                long quotaStarted = Stopwatch.GetTimestamp();
                var limit = new Library.ClipStorageLimit(s.ClipStorageLimitGB, s.ClipStorageWarningPercent);
                clipBytes = limit.CheckSave(request.Admission.Root, [.. s.LibraryExclusions ?? []], stagedBytes,
                    archive?.PendingBytes(request.Admission.Root) ?? 0, cancellationToken,
                    archive == null ? null : () => archive.PendingBytes(request.Admission.Root));
                Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "quota-checked",
                    saveId = request.Admission.DiagnosticId, elapsedMs = Stopwatch.GetElapsedTime(quotaStarted).TotalMilliseconds });
            }
            bool MayPublish()
            {
                // Both callers hold the publication gate. A process can exit
                // between the exact native result and the next lifecycle poll.
                // Retire that exact graph before consulting its stop disposition.
                if (completedPublication != null && gameTriggered && AdmissionLive(request.Admission) &&
                    _sessionCollectionOwner is { } owner && !GameDetector.IsCurrent(owner) &&
                    GameProcessExited(owner))
                {
                    _ordinaryStopSession = sessionId;
                    try { _lifecycle.InvalidateGraph(); }
                    finally { _ordinaryStopSession = Guid.Empty; }
                }
                bool authorized = !AppProfile.IsPersonal || SourceAuthorized(stagedComplete: true) || CompletedStopAuthorized();
                cancellationToken.ThrowIfCancellationRequested();
                return authorized && (_ownedFixture is not { } scoped || scoped.SafeMediaPath(stagingPath));
            }

            TimeSpan? actual = span.DurationUs > 0 ? ReplayMarkers.Time(span.DurationUs) : null;
            var receipt = new ReplaySaveReceipt(stagingPath, folder, sessionId, seconds, actual, ReplayMarkers.Time(span.AvailableUs),
                ReplayMarkers.Time(span.FirstUs), ReplayMarkers.Time(span.LastUs), span.FirstSource, span.LastSource,
                capturedAt, ReplayMarkers.Match(candidates, anchors, actual))
            {
                FollowUp = request.Admission.Indexed && _ownedFixture == null
                    ? new(request.Admission.DiagnosticId, request.Admission.Root,
                        request.Admission.Combines ? request.Admission.Limit : 0, request.Admission.Desktop,
                        span.FirstUs, ReplayPolicy.CurrentProcess) { Discord = request.Admission.Discord } : null,
                DesktopSource = desktopSource,
                ClipBytesAfterSave = clipBytes,
                GameWindowSource = gameWindowSource,
                ObsGameWindowSource = obsGameWindowSource,
                UtilityWindowSource = utilityWindowSource,
                DiscordWindowSource = discordCapture,
                GameContext = gameContext,
                GameContextId = gameId,
                VideoOutput = video.Width > 0 && video.Height > 0
                    ? new(video.Width, video.Height, video.FpsNumerator > 0 && video.FpsDenominator > 0
                        ? (double)video.FpsNumerator / video.FpsDenominator : null)
                    : null,
            };
            double collectionWaitMs = 0;
            async Task<ClipDetails> BuildDetailsAsync()
            {
                var collectionId = collectionRoute.ExplicitFolder;
                if (collectionRoute.RelatedTitleId != null)
                {
                    long lookupStarted = requestedAtTick.HasValue ? Stopwatch.GetTimestamp() : 0;
                    collectionId = await _collectionLookup.ResolveAsync(token =>
                        Library.RecordingCollections.ResolveCapturedRouteAsync(collectionRoute, token)).ConfigureAwait(false);
                    if (requestedAtTick.HasValue) collectionWaitMs = Stopwatch.GetElapsedTime(lookupStarted).TotalMilliseconds;
                }
                return new ClipDetails(capture, folder)
                {
                    GameId = gameId,
                    RecordedCollectionId = collectionId,
                    RecordingSessionId = sessionId == Guid.Empty ? null : sessionId,
                    RecordedDurationSeconds = actual?.TotalSeconds,
                    InitialAudioMix = initialAudioMix,
                    Bookmarks = receipt.Markers.Select(mark => new ClipBookmark(mark.Offset.TotalSeconds, mark.Marker.Label ?? "Marker")
                    { SessionId = mark.Marker.SessionId }).ToArray(),
                };
            }

            int displaySeconds = actual.HasValue ? (int)actual.Value.TotalSeconds : seconds;
            if (store != null)
            {
                MediaSource? privateProof = null;
                if (stagedProofPath != null && proofOwnership.Created && catalog?.IsPrivateProof(stagedProofPath) == true)
                {
                    using var owned = StandardReplayPublication.OpenOwnedProof(stagedProofPath, proofOwnership, requireComplete: true);
                    if (owned != null && StandardReplayPublication.ProofShapeValid(owned, proofOwnership.Bytes))
                        privateProof = new(stagedProofPath, Library.LibraryFiles.ReadStamp(owned));
                }
                var details = await BuildDetailsAsync().ConfigureAwait(false);
                Task<MediaSource?>? placement = null;
                var job = store.Stage(receipt, details, request.Admission.Root, dir, stem, privateProof, (id, install) =>
                {
                    lock (_gate)
                    {
                        if (!MayPublish()) throw new IOException("Recording permission changed before staging.");
                        if (request.Admission.TracksPlacement(privateProof != null))
                            placement = request.Admission.Combines ? archive!.TrackPlacement(id, install)
                                : archive!.FollowPlacement(id, install);
                        else install();
                    }
                }, archiveDirectory);
                complete = true;
                proofCleanupTransferred = privateProof != null;
                receipt = job.Receipt with { ArchivePending = true, ArchiveJobId = job.Id };
                var pending = new SavedClip(receipt.Path, folder, displaySeconds) { ArchivePending = true };
                durable = (pending, receipt);
                try { ReplayPublished?.Invoke(receipt); }
                catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Staged replay notification failed", ex); }
                archive!.Wake();
                Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "durable-ssd",
                    saveId = request.Admission.DiagnosticId, job.Id, job.Original.Stamp.Bytes,
                    elapsedMs = Stopwatch.GetElapsedTime(diagnosticStarted).TotalMilliseconds,
                    requestToFeedbackMs = requestedAtTick is long feedbackStart
                        ? Stopwatch.GetElapsedTime(feedbackStart).TotalMilliseconds : (double?)null });
                lock (_gate)
                {
                    bool live = AdmissionLive(request.Admission) && SourceAuthorized(afterPublication: request.Admission.Combines)
                        || CompletedStopAuthorized();
                    _admission.Saved(request.Admission, live, placement == null ? null : job.Original, details, placement);
                    admissionSettled = true;
                    if (IsRunning && _replaySession == sessionId && CaptureEngine.GetReplayPosition() is { } active)
                        _replayMarkers.AddSavedClip(position, active, sessionId, folder, mediaTitle);
                }
                return durable;
            }
            string path;
            var publicationTiming = requestedAtTick.HasValue && AppProfile.IsPersonal ? new StandardReplayPublication.Timing() : null;
            if (AppProfile.IsPersonal)
            {
                proofCleanupTransferred = true;
                path = StandardReplayPublication.Publish(receipt, dir, stem, MayPublish, _gate, catalog,
                    proofOwnership, stagedProofPath, publicationTiming);
            }
            else
                path = ClipNaming.Publish(stagingPath, dir, stem, extension, MayPublish, _gate);
            complete = true;
            receipt = receipt with { Path = path };
            long publishedAtTick = requestedAtTick.HasValue ? Stopwatch.GetTimestamp() : 0;
            // Standard publication returns after optional catalog work. Keep the
            // actual public rename distinct from completion of that work.
            long durableRenameAtTick = publicationTiming?.DurableRenameAtTick ?? publishedAtTick;
            var clip = new SavedClip(path, folder, displaySeconds);
            durable = (clip, receipt);
            try { ReplayPublished?.Invoke(receipt); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Durable replay notification failed", ex); }
            long feedbackQueuedAtTick = requestedAtTick.HasValue ? Stopwatch.GetTimestamp() : 0;
            if (AppProfile.IsPersonal)
            {
                var details = await BuildDetailsAsync().ConfigureAwait(false);
                // The media is durable now. Optional metadata/admission failures only keep it
                // independent; they never turn this save into a reported failure.
                MediaSource? verified = null;
                // Identity capture and metadata read-back run outside the recorder gate.
                if (WriteDetails(path, details) && VerifyAdmission(path, sessionId) is { } published)
                {
                    receipt = receipt with { PublishedMedia = published, PublishedDetails = details };
                    if (receipt.FollowUp != null)
                    {
                        try { ReplaySegmentCatalog.Current.Remember(receipt); }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        { Log.Failure(DiagnosticCategory.Library, "Could not persist automatic replay work", ex); }
                    }
                    verified = published;
                }
                // The successful save is a marker for later clips, not this clip's own timeline.
                // Anchor it to the original request frame so slow muxing cannot move the marker.
                lock (_gate)
                {
                    if (admission != null)
                    {
                        bool live = AdmissionLive(admission) && SourceAuthorized(afterPublication: admission.Combines) || CompletedStopAuthorized();
                        // Passed whatever the mode: a clip no later save can join closes here.
                        _admission.Saved(admission, live, verified, details);
                        admissionSettled = true;
                    }
                    if (IsRunning && _replaySession == sessionId && CaptureEngine.GetReplayPosition() is { } active)
                        _replayMarkers.AddSavedClip(position, active, sessionId, folder, mediaTitle);
                }
            }
            diskSave?.Dispose();
            long metadataAtTick = requestedAtTick.HasValue ? Stopwatch.GetTimestamp() : 0;
            Log.Event(DiagnosticCategory.Capture, "Replay saved");
            try { ClipSaved?.Invoke(clip); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Clip saved notification failed", ex); }
            try { ReplaySaved?.Invoke(receipt); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Replay receipt notification failed", ex); }
            if (requestedAtTick is long timingStart && publicationTiming is {} measured)
            {
                var message = FormattableString.Invariant($"Replay save: request to position {Stopwatch.GetElapsedTime(timingStart, positionAtTick).TotalMilliseconds:F0} ms (save gate {request.SaveGateWaitMs:F0} ms), worker dispatch {Stopwatch.GetElapsedTime(positionAtTick, workerStarted).TotalMilliseconds:F0} ms, preparation {Stopwatch.GetElapsedTime(workerStarted, nativeStarted).TotalMilliseconds:F0} ms, native snapshot and mux {Stopwatch.GetElapsedTime(nativeStarted, nativeFinished).TotalMilliseconds:F0} ms, proof precheck {measured.ProofValidationMs:F0} ms, disk flush {measured.StagingFlushMs:F0} ms, rename {measured.RenameMs:F0} ms, proof registration/cleanup {measured.ProofRegistrationMs:F0} ms, request to durable rename {Stopwatch.GetElapsedTime(timingStart, durableRenameAtTick).TotalMilliseconds:F0} ms, durable rename to feedback enqueue {Stopwatch.GetElapsedTime(durableRenameAtTick, feedbackQueuedAtTick).TotalMilliseconds:F0} ms, request to feedback enqueue {Stopwatch.GetElapsedTime(timingStart, feedbackQueuedAtTick).TotalMilliseconds:F0} ms, metadata/admission {Stopwatch.GetElapsedTime(feedbackQueuedAtTick, metadataAtTick).TotalMilliseconds:F0} ms (collection lookup {collectionWaitMs:F0} ms), event dispatch {Stopwatch.GetElapsedTime(metadataAtTick).TotalMilliseconds:F0} ms, total {Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds:F0} ms, published bytes {receipt.PublishedMedia?.Stamp.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unavailable"}.");
                lock (_gate)
                    if (AppSettings.Current.RecordingDiagnostics && generation == _replayGeneration && IsRunning)
                        Volatile.Write(ref _lastSaveTiming, message);
                Log.OperationEvent(DiagnosticCategory.Capture, message);
                Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "timing", saveId = request.Admission.DiagnosticId,
                    session = sessionId, graph = generation, nativeSession = position.Session, source = position.Source,
                    sequence = position.Sequence, firstUs = span.FirstUs, lastUs = span.LastUs,
                    request.SaveGateWaitMs, requestToPositionMs = Stopwatch.GetElapsedTime(timingStart, positionAtTick).TotalMilliseconds,
                    workerDispatchMs = Stopwatch.GetElapsedTime(positionAtTick, workerStarted).TotalMilliseconds,
                    preparationMs = Stopwatch.GetElapsedTime(workerStarted, nativeStarted).TotalMilliseconds,
                    nativeSnapshotMuxMs = Stopwatch.GetElapsedTime(nativeStarted, nativeFinished).TotalMilliseconds,
                    measured.ProofValidationMs, measured.StagingFlushMs, measured.RenameMs, measured.ProofRegistrationMs,
                    requestToDurableRenameMs = Stopwatch.GetElapsedTime(timingStart, durableRenameAtTick).TotalMilliseconds,
                    metadataAdmissionMs = Stopwatch.GetElapsedTime(feedbackQueuedAtTick, metadataAtTick).TotalMilliseconds,
                    collectionWaitMs, totalMs = Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds,
                    publishedBytes = receipt.PublishedMedia?.Stamp.Bytes });
            }
            return (clip, receipt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (durable is { } published)
            {
                if (!published.Receipt.ArchivePending) NotifySaved(published);
                return published;
            }
            complete = false;
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            Microsoft.Data.Sqlite.SqliteException or InvalidDataException or
            System.Text.Json.JsonException or ExportException)
        {
            if (durable is { } published)
            {
                Log.Failure(DiagnosticCategory.Library, "Replay saved, but metadata/admission did not complete", ex);
                if (!published.Receipt.ArchivePending) NotifySaved(published);
                return published;
            }
            Log.Essential(DiagnosticCategory.Capture, "Saving a clip failed", ex);
            SaveFailed?.Invoke(new(complete && File.Exists(staged) ? $"{ex.Message} The recording is still at {staged}." : ex.Message, false));
            return null;
        }
        finally
        {
            // Settle earlier publications before breaking their overlap chain.
            // Idempotent when the snapshot already entered publication.
            await lease.BeginPublicationAsync().ConfigureAwait(false);
            Log.Structured(DiagnosticCategory.Capture, "save", new { stage = "worker-finished", saveId = request.Admission.DiagnosticId,
                session = request.SessionId, graph = generation,
                outcome = complete ? "durable" : cancellationToken.IsCancellationRequested ? "cancelled" : "failed-or-refused",
                elapsedMs = Stopwatch.GetElapsedTime(diagnosticStarted).TotalMilliseconds });
            // A failed, refused or cancelled accepted save breaks only its own live session.
            if (admission != null && !admissionSettled)
            {
                try
                {
                    lock (_gate) _admission.Refused(admission, AdmissionLive(admission) ||
                        completedPublication?.CanPublishAfterStop(AppSettings.Current) == true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Log.Failure(DiagnosticCategory.Library, "Automatic replay combination left clips separate", ex);
                }
            }
            if (completedPublication != null)
            {
                try
                {
                    lock (_gate)
                    {
                        _completedPublications.Remove(completedPublication.Boundary.DiagnosticId);
                        _admission.SettlePending(completedPublication.Boundary);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Log.Failure(DiagnosticCategory.Library, "Deferred replay admission could not settle", ex);
                }
            }
            if (!complete && staged != null)
            {
                try
                {
                    if (stagedIdentity != null && Library.LibraryFiles.InspectPath(staged, false) == Library.ClipAvailability.Available)
                    {
                        var current = MediaSource.Capture(staged);
                        if (current.Stamp.Identity == stagedIdentity)
                            Library.LibraryFiles.TryDeleteVerified(staged, current.Stamp, requireSingleLink: true);
                    }
                }
                catch (Exception ex) when (Library.LibraryFiles.IsAccessError(ex) || ex is ExportException)
                {
                    Log.Essential(DiagnosticCategory.Capture, "Could not remove an unpublished replay", ex);
                }
            }
            // Until publication takes over, remove only the exact proof native created.
            if (!proofCleanupTransferred && stagedProofPath != null && proofOwnership.Owned)
            {
                try { StandardReplayPublication.TryDeleteOwnedProof(stagedProofPath, proofOwnership); }
                catch (Exception ex) when (Library.LibraryFiles.IsAccessError(ex) ||
                    ex is ArgumentException or NotSupportedException)
                {
                    Log.Essential(DiagnosticCategory.Library, StandardReplayPublication.Describe(
                        StandardReplayPublication.Stage.ProofRegistration, ex));
                }
            }
        }
    }

    private void NotifySaved((SavedClip Clip, ReplaySaveReceipt Receipt) published)
    {
        try { ClipSaved?.Invoke(published.Clip); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Clip saved notification failed", ex); }
        try { ReplaySaved?.Invoke(published.Receipt); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Replay receipt notification failed", ex); }
    }

    internal static bool DesktopReplayEpochAdmissible(bool afterPublication, bool desktop, Func<bool> freshEpoch) =>
        afterPublication && desktop || freshEpoch();

    // Caller holds _gate. Exact session and generation, not merely "a recording is running".
    private bool AdmissionLive(ReplayAdmissionOrder.Boundary boundary) =>
        IsRunning && boundary.Generation == _replayGeneration && boundary.Session == _replaySession;

    // Actual metadata write success, unlike TryWrite. Failure is logged and keeps the clip independent.
    private static bool WriteDetails(string path, ClipDetails details)
    {
        try
        {
            ClipDetailsStore.Write(path, details);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            Log.Failure(DiagnosticCategory.Library, "Could not save clip details", ex);
            return false;
        }
    }

    /// <summary>
    /// Captures the exact published file by verified handle and stamp, then confirms its stored
    /// details belong to this session for that same stamp. Null keeps the save independent.
    /// </summary>
    internal static MediaSource? VerifyAdmission(string path, Guid session)
    {
        try
        {
            var media = MediaSource.Capture(path);
            var file = new FileInfo(media.Path);
            var stored = ClipDetailsStore.Read(file, "", null);
            media.Verify();
            return stored.RecordingSessionId == session && session != Guid.Empty ? media : null;
        }
        catch (Exception ex) when (Library.LibraryFiles.IsAccessError(ex) ||
            ex is ExportException or ArgumentException or NotSupportedException)
        {
            Log.Failure(DiagnosticCategory.Library, "Automatic replay combination left clips separate", ex);
            return null;
        }
    }

    // A saved replay is named by its wall-clock save request; the first-frame
    // capture time remains the clip's CapturedAt metadata.
    internal static string SaveStem(string? template, string folder, DateTimeOffset requestedAt) =>
        ClipNaming.Stem(template, folder, requestedAt, null);

    private bool MayContinueAppliedObsFallback(AppSettings settings) =>
        _appliedObsFallback is not { } applied ||
        CaptureSourcePolicy.MayContinueAutomaticObsFallback(settings, _captureDisplayIdentity, applied,
            CaptureSourcePolicy.GameWindowOptionsAvailable, Obs.ObsTrialSession.Requested);

    // Check the current game and physical display at save and publication, including between polls.
    private bool AppliedFallbackTargetCurrent()
    {
        if (_appliedObsFallback == null) return true;
        if (_captureDevice is not { } device || _captureDisplayIdentity is not { } identity ||
            _sessionCollectionOwner is not { } owner || _observedGame is not { } observed ||
            RefreshEligible(observed) is not { } game) return false;
        var activation = new CaptureActivation(new(device, identity), owner, _sessionGameId);
        return CaptureSourcePolicy.MatchesGameActivation(activation, game, Monitors.List(), Monitors.ForWindow);
    }

    // Explicit replay publication only. Preview, markers and new recordings
    // still require a live picture. Never switch the source to a desktop.
    private bool ReplayTargetCurrent(AppSettings settings, bool fixedWindow)
    {
        var loss = CaptureEngine.VideoSourceLoss();
        if (loss != CaptureEngine.VideoLoss.WindowPaused)
            return loss == CaptureEngine.VideoLoss.None && AppliedFallbackTargetCurrent();

        if (!fixedWindow || !settings.RecordingEnabled || !settings.SuspendMinimizedGames ||
            _manualDisplay != null || _utilityActive != null || _obsTrial != null ||
            _lifecycle.Mode != RecordingMode.GameTriggered ||
            _sessionCollectionOwner is not { } owner || _lifecycle.ActiveGame != owner ||
            _observedGame is not { } observed || observed.Owner != owner ||
            !GameDetector.IsMinimizedOwner(owner) ||
            CaptureSourcePolicy.RefreshEligibleGame(observed with { IsForeground = false },
                GameDetector.IsMinimizedOwner, GameCatalogRuntime.Match) is not { } verified)
            return false;

        return _lifecycle.CanKeepPaused(verified, Monitors.List(),
            target => Monitors.ForWindow(target, out _, includeHidden: true),
            identity => StringComparer.OrdinalIgnoreCase.Equals(identity, _captureDisplayIdentity)) &&
            CaptureEngine.VideoSourceLoss() == CaptureEngine.VideoLoss.WindowPaused;
    }

    private bool MaySaveActiveDisplay(AppSettings settings)
    {
        if (!AudioRouteCurrent(settings)) return false;
        if (_ownedFixture is { } fixture &&
            (!FixtureCurrent(fixture, settings) || !OwnedUtilityFixtureScope.ExactTarget(fixture.Target, _utilityActive) ||
                !_runningEndpointPlan.IsEmpty)) return false;
        if (_utilityActive is { } utility) return UtilityStillAllowed(settings,utility);
        if (!MayContinueAppliedObsFallback(settings)) return false;
        string? identity = _captureDisplayIdentity;
        if (_directDesktop is { } direct)
            return direct.OwnsSource(settings, _lifecycle.Mode, identity, _captureDevice);
        if (_obsTrial is { } obs)
        {
            if (!obs.Current || Win32ObsVerdict(obs) != Obs.TargetVerdict.Admitted) return false;
            string? device = Monitors.ForWindow(obs.Owner, out _, includeHidden: GameDetector.IsMinimizedOwner(obs.Owner));
            identity = ResolveObsSaveDisplay(Monitors.List(), device)?.CaptureIdentity;
        }
        if (_lifecycle.Mode == RecordingMode.GameTriggered && _gameFallbackReason != null &&
            (identity == null || !CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity))) return false;
        return MaySaveFromDisplay(settings, _lifecycle.Mode, identity,
            ManualDesktopRequested && StringComparer.OrdinalIgnoreCase.Equals(_manualDisplay, identity),
            _obsTrial != null || Obs.ObsTrialSession.Requested);
    }

    internal static MonitorInfo? ResolveObsSaveDisplay(IReadOnlyList<MonitorInfo> displays, string? device)
    {
        var display = displays.FirstOrDefault(m => string.Equals(m.DeviceName, device, StringComparison.OrdinalIgnoreCase));
        return Monitors.FindPhysicalDisplay(displays, display?.CaptureIdentity);
    }

    internal static bool MaySaveFromDisplay(AppSettings settings, RecordingMode mode, string? identity, bool manualGranted,
        bool legacyObsRequested = false) =>
        settings.RecordingEnabled && identity != null && CaptureSourcePolicy.AllowsRecordingDisplay(settings, identity) && (mode switch
        {
            RecordingMode.GameTriggered => CaptureSourcePolicy.AllowsGameDisplay(settings, identity,
                CaptureSourcePolicy.GameWindowOptionsAvailable, legacyObsRequested, CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable),
            RecordingMode.ManualDesktop => settings.DesktopCaptureEnabled && manualGranted && CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity),
            _ => false,
        });
}
