using System.Globalization;
using Muninn.NativeUi;

namespace Muninn.Recording;

/// <summary>
/// The Record lane. It is independent of the replay lane: a ready replay buffer, a running capture graph and an
/// explicit recording are different facts and none is inferred from another. A file exists only after the native
/// writer verified and published it; a request, a button press or a simulation never produces <see cref="Saved"/>.
/// </summary>
internal enum FullRecordingPhase { Idle, Starting, Recording, Stopping, Saved, Failed, Interrupted }

/// <summary>Why a recording ended. Numeric values are the native reason codes.</summary>
internal enum FullRecordingEnd
{
    None = 0, UserStop = 1, SourceChanged = 2, EngineStopped = 3, WriteFailed = 4, QueueOverflow = 5,
    OpenFailed = 6, NothingRecorded = 7, VerifyFailed = 8, RenameFailed = 9, Refused = 100
}

internal enum FullRecordingMark { Hollow, Starting, Live, Stalled, Finishing, Saved, Failed }

internal enum FullRecordingInk { Quiet, Accent, Rec, Ok, Warn, Err }

internal sealed record FullRecordingStatus
{
    internal static readonly FullRecordingStatus Idle = new();

    public FullRecordingPhase Phase { get; init; }
    /// <summary>The final file after Saved, the kept partial file after Failed/Interrupted; null otherwise.</summary>
    public string? Path { get; init; }
    /// <summary>Container time that has actually been written, never wall-clock time since the click.</summary>
    public TimeSpan Elapsed { get; init; }
    public long Bytes { get; init; }
    public FullRecordingEnd End { get; init; }
    /// <summary>Host text for a refusal or failure; never composed from a request.</summary>
    public string? Detail { get; init; }
    /// <summary>The writer is alive but has written nothing for <see cref="StalledSeconds"/> seconds.</summary>
    public bool Stalled { get; init; }
    public int StalledSeconds { get; init; }
    public string? BlockedReasonKey { get; init; }
    public long Id { get; init; }
    /// <summary>Which Start request produced this status, so two identical refusals are two announcements.</summary>
    public long Attempt { get; init; }
    public bool Active => Phase is FullRecordingPhase.Starting or FullRecordingPhase.Recording or FullRecordingPhase.Stopping;
}

internal readonly record struct FullRecordingAdmission(bool Allowed, string? ReasonKey)
{
    internal static FullRecordingAdmission Yes => new(true, null);

    /// <summary>
    /// Admission is only the host's existing capture facts. A recording needs a running capture graph whose video epoch
    /// is ready; it never arms capture, picks a display or widens consent. The native layer repeats the epoch check.
    /// </summary>
    internal static FullRecordingAdmission Evaluate(bool hostAllowed, bool engineAvailable, bool masterEnabled, RecorderState state)
    {
        if (!hostAllowed) return new(false, "recording.blocked.host");
        if (!engineAvailable) return new(false, "recording.blocked.engine");
        if (!masterEnabled) return new(false, "recording.blocked.off");
        if (state.Mode == RecordingMode.Companion) return new(false, "recording.blocked.companion");
        if (!state.Running || state.ReadyEpoch is null) return new(false, "recording.blocked.notready");
        return Yes;
    }
}

/// <summary>
/// What one explicit Start click asked for, captured on the thread that received the click: the managed ready epoch the
/// user saw and a token that is valid only while that click is still the one pending Start. A start that outlives either
/// is refused instead of silently retargeted at whatever is ready later.
/// </summary>
internal readonly record struct FullRecordingIntent(long Token, long? ReadyEpoch);

internal sealed record FullRecordingPresentation(string Label, FullRecordingInk Ink, FullRecordingMark Mark, bool CanStart,
    bool CanStop, string? Detail)
{
    /// <summary>Running time of the recording, only while one is starting, running or finishing.</summary>
    internal string? Elapsed { get; init; }
}

/// <summary>Pure projection from facts to words. Mirrors the replay lane's <c>PresentReplay</c>.</summary>
internal static class FullRecordingPresenter
{
    internal const int StallSeconds = 3;

    internal static FullRecordingPresentation Present(FullRecordingStatus status, FullRecordingAdmission admission)
    {
        switch (status.Phase)
        {
            case FullRecordingPhase.Starting:
                return new(RecordingText.Get("recording.lane.starting"), FullRecordingInk.Accent, FullRecordingMark.Starting, false, true, null) { Elapsed = Clock(status.Elapsed) };
            case FullRecordingPhase.Recording:
                if (status.Stalled)
                    return new(RecordingText.Format("recording.lane.stalled", status.StalledSeconds), FullRecordingInk.Warn,
                        FullRecordingMark.Stalled, false, true, RecordingText.Get("recording.lane.stalled.detail")) { Elapsed = Clock(status.Elapsed) };
                return new(RecordingText.Format("recording.lane.recording", Clock(status.Elapsed), Size(status.Bytes)),
                    FullRecordingInk.Rec, FullRecordingMark.Live, false, true, null) { Elapsed = Clock(status.Elapsed) };
            case FullRecordingPhase.Stopping:
                return new(RecordingText.Get("recording.lane.stopping"), FullRecordingInk.Accent, FullRecordingMark.Finishing, false, false, null) { Elapsed = Clock(status.Elapsed) };
            case FullRecordingPhase.Saved:
                return status.End is FullRecordingEnd.UserStop or FullRecordingEnd.None
                    ? new(RecordingText.Format("recording.lane.saved", Clock(status.Elapsed), Size(status.Bytes)), FullRecordingInk.Ok,
                        FullRecordingMark.Saved, Startable(admission), false, null)
                    : new(RecordingText.Format("recording.lane.endedsaved", EndText(status.End), Clock(status.Elapsed), Size(status.Bytes)),
                        FullRecordingInk.Warn, FullRecordingMark.Saved, Startable(admission), false, null);
            case FullRecordingPhase.Failed:
                return new(RecordingText.Format("recording.lane.failed", status.Detail ?? EndText(status.End)), FullRecordingInk.Err,
                    FullRecordingMark.Failed, Startable(admission), false,
                    status.Path is null ? null : RecordingText.Get("recording.lane.failed.kept"));
            case FullRecordingPhase.Interrupted:
                return new(RecordingText.Format("recording.lane.interrupted", Size(status.Bytes)), FullRecordingInk.Warn,
                    FullRecordingMark.Failed, Startable(admission), false, RecordingText.Get("recording.lane.interrupted.detail"));
            default:
                return admission.Allowed
                    ? new(RecordingText.Get("recording.lane.idle"), FullRecordingInk.Quiet, FullRecordingMark.Hollow, true, false, null)
                    : new(RecordingText.Format("recording.lane.blocked", RecordingText.Get(admission.ReasonKey ?? "recording.blocked.notready")),
                        FullRecordingInk.Warn, FullRecordingMark.Hollow, false, false, RecordingText.Get(admission.ReasonKey ?? "recording.blocked.notready"));
        }
    }

    private static bool Startable(FullRecordingAdmission admission) => admission.Allowed;

    internal static string EndText(FullRecordingEnd end) => RecordingText.Get(end switch
    {
        FullRecordingEnd.SourceChanged => "recording.end.sourcechanged",
        FullRecordingEnd.EngineStopped => "recording.end.enginestopped",
        FullRecordingEnd.WriteFailed => "recording.end.writefailed",
        FullRecordingEnd.QueueOverflow => "recording.end.queueoverflow",
        FullRecordingEnd.OpenFailed => "recording.end.openfailed",
        FullRecordingEnd.NothingRecorded => "recording.end.nothing",
        FullRecordingEnd.VerifyFailed => "recording.end.verifyfailed",
        FullRecordingEnd.RenameFailed => "recording.end.renamefailed",
        FullRecordingEnd.Refused => "recording.end.refused",
        _ => "recording.end.userstop",
    });

    internal static string Clock(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? string.Format(CultureInfo.CurrentCulture, "{0:D2}:{1:D2}:{2:D2}", (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds)
        : string.Format(CultureInfo.CurrentCulture, "{0:D2}:{1:D2}", elapsed.Minutes, elapsed.Seconds);

    internal static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Format(CultureInfo.CurrentCulture, "{0:0.0} GB", bytes / (double)(1L << 30)),
        >= 1L << 20 => string.Format(CultureInfo.CurrentCulture, "{0:0} MB", bytes / (double)(1L << 20)),
        _ => string.Format(CultureInfo.CurrentCulture, "{0:0} KB", bytes / 1024.0),
    };
}

/// <summary>
/// Owns one explicit recording at a time. Start and Stop are the only commands and both are explicit user acts.
/// State is read back from the native writer (<see cref="Poll"/>); the service never reports a file as saved until the
/// writer says it verified and renamed it and the file is on disk.
/// </summary>
internal sealed class FullRecordingService
{
    internal const long QueueLimitBytes = 128L << 20;

    private readonly IFullRecordingBackend backend;
    private readonly FullRecordingStorage storage;
    private readonly Func<FullRecordingAdmission> admission;
    private readonly Func<long?> readyEpoch;
    private readonly Func<DateTimeOffset> now;
    // Three locks with three jobs. `command` serializes Start, Stop, the polling read and recovery, and is the only lock held
    // across native or file-system calls. `gate` only guards the published status and the pending Start, and `publishGate`
    // makes "change the status" and "tell the listeners" one step so listeners see changes in the order they happened.
    // Neither of those is held across a native or file-system call, so a reader on the UI thread never waits for a start,
    // a stop or a disk. Order: command, publishGate, gate.
    private readonly object command = new();
    private readonly object gate = new();
    private readonly object publishGate = new();
    private FullRecordingStatus status = FullRecordingStatus.Idle;
    private string? finalPath;
    private bool userStop;
    private long attempts;
    private long intents;
    private long pendingStart;
    private bool closed;

    internal FullRecordingService(IFullRecordingBackend backend, FullRecordingStorage storage,
        Func<FullRecordingAdmission> admission, Func<long?> readyEpoch, Func<DateTimeOffset>? now = null)
    {
        this.backend = backend;
        this.storage = storage;
        this.admission = admission;
        this.readyEpoch = readyEpoch;
        this.now = now ?? (() => DateTimeOffset.Now);
    }

    internal FullRecordingStatus Status
    {
        get { lock (gate) return status; }
    }

    internal FullRecordingAdmission Admission => admission();

    /// <summary>True once <see cref="Close"/> began: nothing starts after that.</summary>
    internal bool Closed
    {
        get { lock (gate) return closed; }
    }

    internal event Action<FullRecordingStatus>? Changed;

    /// <summary>
    /// Claims the single pending Start for a click, on the calling (usually UI) thread without waiting for anything.
    /// Null when a Start is already pending, a recording is already active or the service was closed: duplicates are rejected.
    /// </summary>
    internal FullRecordingIntent? RequestStart()
    {
        var epoch = readyEpoch();
        lock (gate)
        {
            if (closed || pendingStart != 0 || status.Active) return null;
            return new FullRecordingIntent(pendingStart = ++intents, epoch);
        }
    }

    /// <summary>The user's explicit Start. Every outcome, including a refusal or a failure, is published; a refusal leaves the lane idle with its reason.</summary>
    internal FullRecordingStatus Start() => RequestStart() is { } intent ? Start(intent) : Status;

    /// <summary>Runs the Start a click claimed. A claim that was cancelled by <see cref="Close"/> starts nothing.</summary>
    internal FullRecordingStatus Start(FullRecordingIntent intent, Func<bool>? stillAuthorized = null)
    {
        lock (command)
        {
            try { return Pending(intent) && !Status.Active ? Begin(intent, stillAuthorized) : Status; }
            finally { lock (gate) if (pendingStart == intent.Token) pendingStart = 0; }
        }
    }

    private bool Pending(FullRecordingIntent intent)
    {
        lock (gate) return !closed && pendingStart == intent.Token;
    }

    // Runs under `command` only: the native start and the file system are never reached while holding `gate`.
    private FullRecordingStatus Begin(FullRecordingIntent intent, Func<bool>? stillAuthorized)
    {
        long attempt = ++attempts;
        FullRecordingStatus Refused(string key) => Set(new() { BlockedReasonKey = key, End = FullRecordingEnd.Refused, Attempt = attempt });
        FullRecordingStatus Failed(string detail) =>
            Set(new() { Phase = FullRecordingPhase.Failed, End = FullRecordingEnd.OpenFailed, Detail = detail, Attempt = attempt });
        try
        {
            var admitted = admission();
            if (!admitted.Allowed) return Refused(admitted.ReasonKey ?? "recording.blocked.notready");
            if (!backend.Available) return Refused("recording.blocked.engine");
            // The click named one ready epoch. Another one that became ready since is a different source: never retarget.
            if (intent.ReadyEpoch is not { } wanted || readyEpoch() != wanted || stillAuthorized?.Invoke() == false)
                return Refused("recording.blocked.notready");
            if (backend.CurrentEpoch() is not { } epoch || epoch.Session <= 0 || epoch.Source <= 0) return Refused("recording.blocked.notready");
            if (storage.FreeBytes() is not long free || free < FullRecordingStorage.MinimumFreeBytes) return Refused("recording.blocked.disk");
            string path;
            try
            {
                path = storage.Allocate(now());
                storage.WriteJournal(new(path, now(), epoch.Session, epoch.Source));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                or System.Security.SecurityException)
            {
                return Failed(ex.Message);
            }
            // The file work above took time: admission, source and shutdown are decided again at the writer's door.
            if (!Pending(intent))
            {
                storage.DeleteJournal(path);
                return Status;
            }
            var recheck = admission();
            if (!recheck.Allowed || readyEpoch() != wanted || stillAuthorized?.Invoke() == false ||
                backend.CurrentEpoch() is not { } again || again.Session != epoch.Session || again.Source != epoch.Source)
            {
                storage.DeleteJournal(path);
                return Refused(recheck.Allowed ? "recording.blocked.notready" : recheck.ReasonKey ?? "recording.blocked.notready");
            }
            string? refusal;
            long id;
            try { refusal = backend.Start(path, epoch, QueueLimitBytes, "Muninn recording", out id); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A native entry point that throws is a failed start, not a command that vanishes.
                storage.DeleteJournal(path);
                return Failed(ex.Message);
            }
            if (refusal != null)
            {
                storage.DeleteJournal(path);
                return Failed(refusal);
            }
            lock (gate)
            {
                finalPath = path;
                userStop = false;
            }
            return Set(new() { Phase = FullRecordingPhase.Starting, Id = id, Attempt = attempt });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Failed(ex.Message);
        }
    }

    private FullRecordingStatus Set(FullRecordingStatus next)
    {
        Change(_ => next);
        return next;
    }

    // Changes the status and tells the listeners in one step, so a listener never sees an older status after a newer one.
    // `next` runs under `gate` and may return null to refuse the change. Listeners must not block: they only queue.
    private FullRecordingStatus? Change(Func<FullRecordingStatus, FullRecordingStatus?> next)
    {
        lock (publishGate)
        {
            FullRecordingStatus? result;
            lock (gate)
            {
                result = next(status);
                if (result != null) status = result;
            }
            if (result != null) Changed?.Invoke(result);
            return result;
        }
    }

    /// <summary>Reads the native writer. Called only while a recording is active; idle costs nothing. Never waits behind a start or a stop in flight.</summary>
    internal FullRecordingStatus Poll()
    {
        if (!Monitor.TryEnter(command)) return Status;
        FullRecordingStatus next;
        try
        {
            FullRecordingStatus current;
            lock (gate)
            {
                // A user stop in flight owns the native result; polling it here would consume the result Stop is waiting for.
                if (!status.Active || userStop) return status;
                current = status;
            }
            CaptureEngine.FullRecordingNativeStatus? native;
            try { native = backend.Status(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { native = null; }
            if (native is not { } n || n.Id != current.Id) next = Terminal(null, RecordingText.Get("recording.end.writerlost"));
            else
            {
                next = Project(current, n);
                if (next.Phase is FullRecordingPhase.Saved or FullRecordingPhase.Failed) next = Finalize(next);
            }
            Set(next);
        }
        finally { Monitor.Exit(command); }
        return next;
    }

    /// <summary>The user's explicit Stop. Blocks until the file is verified and published (call off the UI thread).</summary>
    internal FullRecordingStatus Stop() => StopIf(null);

    /// <summary>Stops only the recording attempt the user saw. Another or newer attempt, or none, is left alone.</summary>
    internal FullRecordingStatus Stop(long attempt) => StopIf(attempt);

    private FullRecordingStatus StopIf(long? attempt)
    {
        // Nothing to stop, or a stop already in flight: answer without waiting behind a native call.
        lock (gate) if (!Stoppable(status, attempt)) return status;
        lock (command) return StopCore(attempt);
    }

    private static bool Stoppable(FullRecordingStatus current, long? attempt) =>
        (current.Phase is FullRecordingPhase.Starting or FullRecordingPhase.Recording) && (attempt is null || current.Attempt == attempt);

    /// <summary>
    /// Shutdown: cancels the pending Start, lets a Start already inside the writer's door finish, then finalizes the writer
    /// this service owns as a user stop. Nothing can be started afterwards. Blocks (call off the UI thread).
    /// </summary>
    internal FullRecordingStatus Close()
    {
        lock (gate)
        {
            closed = true;
            pendingStart = 0;
        }
        lock (command) return StopCore(null);
    }

    // Runs under `command`.
    private FullRecordingStatus StopCore(long? attempt)
    {
        FullRecordingStatus next;
        var stopping = Change(current =>
        {
            if (!Stoppable(current, attempt)) return null;
            userStop = true;
            return current with { Phase = FullRecordingPhase.Stopping };
        });
        if (stopping == null) return Status;
        CaptureEngine.FullRecordingNativeStatus? native;
        string? error;
        try { (native, error) = backend.Stop(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { native = null; error = ex.Message; }
        if (native is not { } n || n.Phase is not (4 or 5) || n.Id != stopping.Id)
            // No result, a result that is not final, or one from a different writer: nothing here proves that this
            // recording's file is finished, so it is a failure that keeps the partial.
            next = Set(Terminal(error, error ?? RecordingText.Get("recording.end.writerlost")));
        else
        {
            next = Finalize(Project(stopping, n));
            if (error != null && next.Phase != FullRecordingPhase.Saved) next = next with { Detail = error };
            Set(next);
        }
        return next;
    }

    private FullRecordingStatus Project(FullRecordingStatus current, CaptureEngine.FullRecordingNativeStatus n)
    {
        var end = (FullRecordingEnd)n.Reason;
        var elapsed = TimeSpan.FromTicks(Math.Max(0, n.DurationUs) * 10);
        bool stopping = userStop;
        switch (n.Phase)
        {
            case 1: // Arming: the writer waits for a decodable key frame
            case 2 when n.VideoPackets == 0:
                return current with { Phase = stopping ? FullRecordingPhase.Stopping : FullRecordingPhase.Starting };
            case 2:
                bool stalled = n.MillisecondsSinceWrite >= FullRecordingPresenter.StallSeconds * 1000;
                return current with
                {
                    Phase = stopping ? FullRecordingPhase.Stopping : FullRecordingPhase.Recording, Elapsed = elapsed, Bytes = n.BytesWritten,
                    Stalled = stalled, StalledSeconds = stalled ? (int)(n.MillisecondsSinceWrite / 1000) : 0,
                };
            case 3: // Finalizing: forced stops land here without a user click
                return current with { Phase = FullRecordingPhase.Stopping, End = end, Elapsed = elapsed, Bytes = n.BytesWritten, Stalled = false };
            case 4:
                return current with { Phase = FullRecordingPhase.Saved, End = end == FullRecordingEnd.None ? FullRecordingEnd.UserStop : end, Elapsed = elapsed, Bytes = n.BytesWritten, Stalled = false };
            case 5:
                return current with { Phase = FullRecordingPhase.Failed, End = end, Elapsed = elapsed, Bytes = n.BytesWritten, Stalled = false };
            default:
                return current;
        }
    }

    // A terminal native result becomes a UI fact only after the file system agrees with it. Runs under `command`.
    private FullRecordingStatus Finalize(FullRecordingStatus projected)
    {
        string? path;
        lock (gate) path = finalPath;
        FullRecordingStatus result;
        if (projected.Phase == FullRecordingPhase.Saved)
        {
            long? size = path == null ? 0 : storage.FinalSize(path);
            result = size > 0
                ? projected with { Path = path, Bytes = size.Value }
                : projected with { Phase = FullRecordingPhase.Failed, End = FullRecordingEnd.VerifyFailed,
                    Path = size == null || path == null ? null : storage.KeepPartial(path) };
        }
        else
            result = projected with { Path = path == null ? null : storage.KeepPartial(path) };
        // A missing partial path can also mean access failed. Let startup reconcile failed attempts.
        if (path != null && result.Phase == FullRecordingPhase.Saved) storage.DeleteJournal(path);
        try { backend.Clear(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        lock (gate)
        {
            finalPath = null;
            userStop = false;
        }
        return result;
    }

    private FullRecordingStatus Terminal(string? error, string detail)
    {
        string? path;
        lock (gate) path = finalPath;
        var kept = path == null ? null : storage.KeepPartial(path);
        lock (gate)
        {
            finalPath = null;
            userStop = false;
        }
        return new() { Phase = FullRecordingPhase.Failed, End = FullRecordingEnd.WriteFailed, Detail = error ?? detail, Path = kept, Attempt = Status.Attempt };
    }

    /// <summary>Startup: report a recording a previous run did not finish. Never deletes media and never starts capture.</summary>
    internal FullRecordingStatus? RecoverInterrupted()
    {
        FullRecordingStatus? next;
        lock (command)
        {
            var report = storage.RecoverInterrupted(finalPath);
            UnresolvedJournals = report.Unresolved;
            if (report.Recovered.Count == 0) return null;
            var latest = report.Recovered[^1];
            // Never "verified": a recording that outlived a crash was not finalized, so it is reported as an interrupted partial.
            var interrupted = new FullRecordingStatus { Phase = FullRecordingPhase.Interrupted, Path = latest.Path, Bytes = latest.Bytes };
            next = Change(current => current.Active ? null : interrupted);
        }
        return next;
    }

    /// <summary>Journals the last recovery left untouched because they could not be trusted or resolved safely.</summary>
    internal int UnresolvedJournals { get; private set; }

    /// <summary>Clears a finished, failed or recovered result once the user has seen it. A running recording is never cleared.</summary>
    internal void Acknowledge()
    {
        Change(current => current.Active || current.Phase == FullRecordingPhase.Idle ? null : FullRecordingStatus.Idle);
    }
}
