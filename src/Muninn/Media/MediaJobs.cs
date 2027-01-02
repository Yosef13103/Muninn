using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.Media;

internal enum MediaJobState { Queued, Running, Retrying, Validating, Completed, Failed, Cancelled }

internal sealed record MediaJobView(Guid Id, string Name, bool Share, MediaJobState State, double? Progress,
    TimeSpan Elapsed, TimeSpan? Remaining, string? Output, string? Message, bool CanRetry)
{
    internal bool Active => State is MediaJobState.Queued or MediaJobState.Running or MediaJobState.Retrying or MediaJobState.Validating;
    internal bool Import { get; init; }
    internal string Kind { get; init; } = "Export";
    internal string? SourceLabel { get; init; }
    internal string? DestinationLabel { get; init; }
    // A completion-time identity is available; the reveal action rechecks it.
    internal bool CanReveal { get; init; }
    internal MediaSource? VerifiedOutput { get; init; }
    internal bool Deferred { get; init; }
    // Terminal failure contract for the UI (track B): a stable code ("refused", "conflict", "disk-full",
    // "in-use", "access-denied", "missing", "drive-unavailable", "database", "timeout", "invalid-media",
    // "storage-guard", "unexpected") and the phase ("sources", "produce", "commit"). Message stays path-free.
    internal string? FailureCode { get; init; }
    internal string? FailedPhase { get; init; }
}

internal sealed record MediaJobRequest(string Name, bool Share, IReadOnlyList<MediaSource> Sources, string? Destination,
    Func<MediaJobContext, CancellationToken, Task<string>> Run)
{
    internal Func<string, CancellationToken, Task<string>>? Replace { get; init; }
    internal IReadOnlyList<string> AdditionalDestinations { get; init; } = [];
    internal Action? Cleanup { get; init; }
    internal Action<MediaSource>? DismissFailure { get; init; }
    internal Library.PendingReplayOutput? PendingSource { get; init; }
    internal bool Import { get; init; }
    internal string? ActivityName { get; init; }
    internal bool AllowRetry { get; init; } = true;
    internal bool PublishesOutput { get; init; } = true;
    // Only a replacement that reacquires its own exact exclusive visibility lease
    // may release the stage reservation before committing.
    internal bool CommitWithOwnReservation { get; init; }
}

internal sealed class MediaJobContext(Action<MediaJobState, double?> report, SemaphoreSlim hardware,
    Func<MediaSource, CancellationToken, Task>? waitForReaders = null)
{
    // Shares and exports of a file finish before it is moved. The wait gives up this job's queue
    // slot, because the job being waited for may still be queued behind it.
    internal Task WaitForReadersAsync(MediaSource source, CancellationToken token) =>
        waitForReaders?.Invoke(source, token) ?? Task.CompletedTask;

    internal MediaSource? CommittedOutput { get; private set; }
    internal string? PublicationWarning { get; private set; }
    internal void WarnAfterPublication(string message)
    {
        if(CommittedOutput==null)throw new InvalidOperationException("No committed output.");
        PublicationWarning=message;
    }
    internal string Published(MediaSource output)
    {
        CommittedOutput = output;
        return output.Path;
    }

    internal void Progress(int attempt, double value) =>
        report(attempt == 1 ? MediaJobState.Running : MediaJobState.Retrying, value);

    internal void Validating() => report(MediaJobState.Validating, null);

    // Only repeat idempotent reads or a disposable stage. A producer or
    // replacement may already have published even if its last call failed.
    internal Task<T> RetryBusyFileAsync<T>(Func<int, Task<T>> work, CancellationToken ct) =>
        WithFileRetryAsync(work, ct, () => report(MediaJobState.Retrying, null));

    internal static async Task<T> WithFileRetryAsync<T>(Func<int, Task<T>> work, CancellationToken ct, Action? retrying = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return await work(attempt).ConfigureAwait(false); }
            catch (IOException ex) when (attempt <= 3 && MediaJobFailure.IsFileBusy(ex))
            {
                retrying?.Invoke();
                await Task.Delay(attempt switch { 1 => 200, 2 => 700, _ => 2000 }, ct).ConfigureAwait(false);
            }
        }
    }

    internal async Task<T> EncodeAsync<T>(string encoder, Func<Task<T>> work, CancellationToken ct)
    {
        if (VideoEncoders.Find(encoder)?.Hardware != true) return await work();
        await hardware.WaitAsync(ct);
        try { return await work(); }
        finally { hardware.Release(); }
    }
}

/// <summary>Bounded app-level queue. Each request owns its input and output reservations until it settles.</summary>
internal sealed class MediaJobs
{
    internal static MediaJobs Current { get; } = CreateCurrent();
    internal event Action<MediaJobView>? Terminal;
    internal event Action<Guid>? Superseded;
    private static MediaJobs CreateCurrent()
    {
        var queue=new MediaJobs(MediaOwnership.Current,()=>AppSettings.Current.MediaJobConcurrency,()=>Recorder.Instance.IsRunning);
        queue.Terminal+=Muninn.NativeUi.ShellActivityHistory.Current.RecordJob;
        queue.Superseded+=Muninn.NativeUi.ShellActivityHistory.Current.ResolveJob;
        return queue;
    }

    private const int MaxPending = 32;
    private const int MaxHistory = 30;
    private readonly object _gate = new();
    private readonly MediaOwnership _ownership;
    private readonly Func<int> _concurrency;
    private readonly Func<bool> _capturing;
    private readonly SemaphoreSlim _hardware = new(1);
    private readonly List<Entry> _entries = [];
    private int _running;
    private bool _stopping;

    internal MediaJobs(MediaOwnership ownership, Func<int> concurrency, Func<bool>? capturing = null) =>
        (_ownership, _concurrency, _capturing) = (ownership, concurrency, capturing ?? (() => false));

    internal bool Busy { get { lock (_gate) return _entries.Any(e => e.Active); } }

    // A producer reserves its name before the file is visible. This is only
    // a naming hint. Every candidate still requires normal exclusive admission.
    internal bool DestinationTaken(string path) => _ownership.HasWriter(Path.GetFullPath(path)) || Path.Exists(path);

    internal (Guid Id, Task<MediaJobView> Completion) Submit(MediaJobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Destination);
        request = request with { Destination = Path.GetFullPath(request.Destination), Sources = request.Sources.ToArray(), AdditionalDestinations = request.AdditionalDestinations.Select(Path.GetFullPath).ToArray() };
        return Enqueue(request, "Export", null);
    }

    // Replay union discovers its output under the library transaction and takes
    // an exclusive visibility lease itself. Queue read handles or a second
    // reservation would conflict with that transaction.
    internal (Guid Id, Task<MediaJobView> Completion) SubmitReplayUnion(string sources,
        Func<MediaJobContext, CancellationToken, Task<MediaSource>> publish) =>
        Enqueue(new("Combine overlapping clips", false, [], null,
            async (job, ct) => job.Published(await publish(job, ct).ConfigureAwait(false)))
        {
            ActivityName = "Combining clips",
            AllowRetry = false
        }, "Combine", sources);

    private (Guid Id, Task<MediaJobView> Completion) Enqueue(
        MediaJobRequest request, string kind, string? sources)
    {
        // Reservation construction checks path/volume/identity. It can block on a slow
        // drive, so never keep the queue lock across it (Snapshots and Cancel need it).
        string? destination = request.Destination;
        IDisposable? lease = null;
        IDisposable? sourceHold = null;
        try
        {
            sourceHold = request.PendingSource?.Acquire();
            if (destination != null)
            {
                if (request.Replace == null && Path.Exists(destination))
                    throw new ExportException("The destination already exists. Choose a new filename.");
                lease = _ownership.TryAcquire(request.Sources, [destination, .. request.AdditionalDestinations]) ??
                    throw new ExportException("A source or destination is reserved by another media operation.");
                // Another producer could publish and release between the initial check and acquisition.
                if (request.Replace == null && Path.Exists(destination))
                    throw new ExportException("The destination already exists. Choose a new filename.");
            }
            lock (_gate)
            {
                if (_stopping) throw new ExportException($"{AppProfile.Name} is closing.");
                if (_entries.Count(e => e.Active) >= MaxPending)
                    throw new ExportException("The media queue is full. Cancel a job or wait for one to finish.");
                var entry = new Entry(request, lease, kind, sources) { SourceHold = sourceHold };
                _entries.Add(entry);
                sourceHold = null;
                lease = null; // the entry owns it now
                Pump();
                return (entry.Id, entry.Completion.Task);
            }
        }
        finally { lease?.Dispose(); sourceHold?.Dispose(); }
    }

    internal Task<MediaJobView>? CompletionFor(Guid id)
    {
        lock(_gate) return _entries.SingleOrDefault(e=>e.Id==id)?.Completion.Task;
    }

    internal MediaJobView[] Snapshot()
    {
        lock (_gate) return _entries.Where(e => !e.Dismissed).Select(e => e.View()).ToArray();
    }

    internal async Task<bool> DismissTerminalAsync(Guid id)
    {
        MediaJobRequest? failed;
        lock (_gate)
            failed = _entries.Find(e => e.Id == id && !e.Dismissed && e.State == MediaJobState.Failed)?.Request;
        // Persist before hiding the row. Never run database work on the UI thread or under the queue lock.
        if (failed?.DismissFailure is { } dismiss)
            await Task.Run(() => dismiss(failed.Sources.Single())).ConfigureAwait(false);
        return DismissTerminal(id);
    }

    // UI history only. Keep completion lookup alive for consumers which may still
    // be acquiring their completion task. Normal bounded history eviction remains.
    internal bool DismissTerminal(Guid id)
    {
        lock (_gate)
        {
            if (_entries.Find(e => e.Id == id && !e.Active && !e.Dismissed) is not { } entry) return false;
            entry.Dismissed = true;
            return true;
        }
    }

    // Failed, cancelled and needs-attention rows require individual dismissal; there is
    // no implicit read/acknowledgement state. Never cancel jobs or touch files.
    internal int ClearCompleted()
    {
        lock (_gate)
        {
            var completed = _entries.Where(e => e.State == MediaJobState.Completed &&
                !e.Dismissed && string.IsNullOrWhiteSpace(e.Message)).ToArray();
            foreach (var entry in completed) entry.Dismissed = true;
            return completed.Length;
        }
    }

    internal bool RevealOutput(Guid id) => TryRevealOutput(id, MediaJobReveal.Open);

    // Re-resolve the current terminal job and hold its exact output identity
    // through the shell handoff. Never substitute the library root or Documents.
    internal bool TryRevealOutput(Guid id, Action<string> reveal)
    {
        MediaSource? output;
        lock (_gate)
            output = _entries.Find(e => e.Id == id && !e.Dismissed && e.State == MediaJobState.Completed)?.OutputIdentity;
        if (output == null) return false;
        Microsoft.Win32.SafeHandles.SafeFileHandle read;
        try { read = output.OpenVerified(); }
        catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException) { return false; }
        using (read) reveal(output.Path);
        return true;
    }

    // Retain all verified file handles until the batch handoff has completed.
    internal bool TryRevealOutputs(IReadOnlyList<Guid> ids,Action<string[]> reveal)
    {
        if(ids.Count is <1 or >64||ids.Distinct().Count()!=ids.Count)return false;
        var paths=new string[ids.Count];
        bool Visit(int index)
        {
            if(index==ids.Count){reveal(paths);return true;}
            bool next=false;
            return TryRevealOutput(ids[index],path=>{paths[index]=path;next=Visit(index+1);})&&next;
        }
        return Visit(0);
    }

    internal void Cancel(Guid id) => Cancel(id, defer: false);

    internal void Cancel(Guid id, bool defer)
    {
        lock (_gate)
        {
            if (_entries.Find(e => e.Id == id && e.Active) is not { } entry) return;
            // The first cancellation owns the reason. A late recorder poll must
            // never turn an explicit Jobs cancellation into an automatic retry.
            if (entry.Cancel.IsCancellationRequested) return;
            entry.Deferred = defer;
            if (entry.State == MediaJobState.Queued) Finish(entry, MediaJobState.Cancelled);
            else _ = entry.Cancel.CancelAsync();
        }
    }

    internal Task<MediaJobView>? Retry(Guid id)
    {
        Entry? entry;
        lock (_gate)
        {
            entry = _entries.Find(e => e.Id == id && !e.Dismissed && e.CanRetry);
            if (entry == null) return null;
            entry.RetrySubmitted = entry.Request.Share;
        }
        try { return Submit(entry.Request).Completion; }
        catch
        {
            lock (_gate) entry.RetrySubmitted = false;
            throw;
        }
    }

    internal async Task StopAsync()
    {
        Task[] pending;
        lock (_gate)
        {
            _stopping = true;
            var active = _entries.Where(e => e.Active).ToArray();
            foreach (var entry in active) Cancel(entry.Id);
            pending = active.Select(e => e.Completion.Task).ToArray();
        }
        await Task.WhenAll(pending);
    }

    private async Task WaitForReadersAsync(MediaSource source, CancellationToken token)
    {
        if (!_ownership.HasReaders(source)) return;
        lock (_gate) { _running--; Pump(); }
        try
        {
            while (_ownership.HasReaders(source)) await Task.Delay(100, token).ConfigureAwait(false);
        }
        finally { lock (_gate) _running++; }
    }

    private void Pump()
    {
        int limit = _capturing() ? 1 : Math.Clamp(_concurrency(), 1, 2);
        while (!_stopping && _running < limit && _entries.Find(e => e.State == MediaJobState.Queued) is { } entry)
        {
            entry.State = MediaJobState.Running;
            entry.Started = Environment.TickCount64;
            _running++;
            _ = Task.Run(() => RunAsync(entry));
        }
    }

    private async Task RunAsync(Entry entry)
    {
        var ct = entry.Cancel.Token;
        var handles = new List<Microsoft.Win32.SafeHandles.SafeFileHandle>();
        string activityName = entry.Request.ActivityName ??
            (entry.Request.Import ? "Importing clip" : entry.Request.Share ? "Preparing share" : "Exporting clip");
        using var activity = BackgroundActivity.Begin(activityName);
        MediaJobState state = MediaJobState.Completed;
        string phase = "sources";
        try
        {
            var context = new MediaJobContext((phase, value) =>
            {
                lock (_gate)
                {
                    if (!entry.Active) return;
                    value = value is double p && double.IsFinite(p) && p >= 0 && p <= 1 ? p : null;
                    long now = Environment.TickCount64;
                    if (phase == entry.State && value is > 0 and < 1 && now - entry.LastReport < 150) return;
                    if (phase != entry.State || value == 0) entry.PhaseStarted = now;
                    entry.LastReport = now;
                    entry.State = phase;
                    entry.Progress = value;
                }
                activity.Report(phase == MediaJobState.Validating ? "Validating media" :
                    phase == MediaJobState.Retrying ? "Retrying media job" :
                    activityName, value);
            }, _hardware, WaitForReadersAsync);
            foreach (var source in entry.Request.Sources)
                handles.Add(await context.RetryBusyFileAsync(_ => Task.FromResult(source.OpenVerified()), ct));
            phase = "produce";
            string output = await entry.Request.Run(context, ct);
            if (entry.Request.Replace is { } replace)
            {
                phase = "commit";
                foreach (var handle in handles) handle.Dispose();
                handles.Clear();
                ct.ThrowIfCancellationRequested();
                if (entry.Request.CommitWithOwnReservation) entry.Reservation?.Dispose();
                output = await replace(output, ct);
            }
            entry.Message = context.PublicationWarning;
            // The producer's final return value is the actual published file (not
            // a requested name or intermediate replacement stage). Snapshot its
            // identity before releasing the queue's destination reservation.
            if (entry.Request.PublishesOutput && Path.IsPathFullyQualified(output))
            {
                entry.Output = Path.GetFullPath(output);
                try
                {
                    var published = MediaSource.Capture(entry.Output);
                    if (published.Stamp.Identity != null &&
                        (context.CommittedOutput == null || context.CommittedOutput.Stamp.MatchesPublishedRename(published.Stamp)))
                        entry.OutputIdentity = published;
                }
                catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException)
                {
                    Log.Event(DiagnosticCategory.Editor, "Completed media output unavailable for verification", DiagnosticSeverity.Warning);
                }
            }
            // Publication may already have committed. Do not retry or report it
            // cancelled just because the output disappeared before verification.
            if (entry.Request.PublishesOutput && entry.OutputIdentity == null)
            {
                if (context.CommittedOutput != null) entry.Output = null;
                entry.Message = (entry.Message is {} warning ? warning+" " : "")+
                    "The job output is no longer available for verification.";
            }
        }
        catch (AutomaticRemuxDeferredException)
        {
            lock (_gate)
                if (!ct.IsCancellationRequested) entry.Deferred = true;
            state = MediaJobState.Cancelled;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { state = MediaJobState.Cancelled; }
        catch (Exception ex)
        {
            state = MediaJobState.Failed;
            var failure = MediaJobFailure.From(ex, phase);
            entry.Message = failure.Message;
            entry.Failure = failure;
            Log.Event(DiagnosticCategory.Editor, "Background media job failed", DiagnosticSeverity.Error);
            // Type, HRESULT, code and phase only: never paths or exception text that may contain them.
            Log.Structured(DiagnosticCategory.Editor, "media-job", new { stage = "failed", kind = entry.Request.ActivityName ?? "export",
                phase, failure.Code, type = ex.GetType().Name, hresult = $"0x{ex.HResult:X8}",
                inner = ex.InnerException?.GetType().Name });
        }
        finally
        {
            foreach (var handle in handles) handle.Dispose();
            try { entry.Request.Cleanup?.Invoke(); } catch (Exception ex) { Log.Failure(DiagnosticCategory.Editor, "Media cleanup incomplete", ex); }
            lock (_gate)
            {
                _running--;
                Finish(entry, state);
                Pump();
            }
        }
    }

    // A later success answers an earlier failed or cancelled conversion of the same file.
    private void DismissSuperseded(Entry done)
    {
        if (done.Request.ActivityName != "Remuxing clip" || done.Request.Replace == null) return;
        foreach (var old in _entries)
            if (old != done && !old.Active && !old.Dismissed &&
                old.State is MediaJobState.Failed or MediaJobState.Cancelled &&
                old.Request.ActivityName == done.Request.ActivityName && old.Request.Replace != null &&
                old.Request.Sources[0].Path.Equals(done.Request.Sources[0].Path, StringComparison.OrdinalIgnoreCase))
            {
                old.Dismissed = true;
                try { Superseded?.Invoke(old.Id); }
                catch (Exception ex) { Log.Failure(DiagnosticCategory.Editor, "Job feedback", ex); }
            }
    }

    private void Finish(Entry entry, MediaJobState state)
    {
        entry.State = state;
        if (state == MediaJobState.Completed) DismissSuperseded(entry);
        entry.Finished = Environment.TickCount64;
        entry.Reservation?.Dispose();
        entry.SourceHold?.Dispose();
        entry.Cancel.Dispose();
        var terminal=entry.View();
        if (state == MediaJobState.Cancelled && entry.Deferred)
        {
            // The automatic scheduler still owns this intent. Settle its worker
            // without adding a spurious failure/cancellation to Jobs or Activity.
            entry.Dismissed = true;
            terminal = terminal with { Deferred = true };
        }
        else
        {
            // Notification observers must never prevent queue settlement.
            try { Terminal?.Invoke(terminal); }
            catch(Exception ex) { Log.Failure(DiagnosticCategory.Editor,"Job feedback",ex); }
        }
        entry.Completion.TrySetResult(terminal);
        int excess = _entries.Count(e => !e.Active) - MaxHistory;
        if (excess > 0)
        {
            var expired = _entries.Where(e => !e.Active).OrderBy(e => e.Finished).Take(excess).ToArray();
            foreach (var item in expired) _entries.Remove(item);
        }
    }

    private sealed class Entry(MediaJobRequest request, IDisposable? reservation, string kind, string? sources)
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal readonly MediaJobRequest Request = request;
        internal readonly IDisposable? Reservation = reservation;
        internal IDisposable? SourceHold { get; init; }
        internal readonly CancellationTokenSource Cancel = new();
        internal readonly TaskCompletionSource<MediaJobView> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal MediaJobState State;
        internal bool Deferred;
        internal long Started, Finished, LastReport, PhaseStarted = Environment.TickCount64;
        internal double? Progress;
        internal string? Output, Message;
        internal MediaSource? OutputIdentity;
        internal MediaJobFailure? Failure;
        internal bool RetrySubmitted, Dismissed;
        internal bool Active => State is MediaJobState.Queued or MediaJobState.Running or MediaJobState.Retrying or MediaJobState.Validating;
        internal bool CanRetry => Request.AllowRetry && !RetrySubmitted && Request.Replace == null &&
            State is (MediaJobState.Failed or MediaJobState.Cancelled) && Request.PendingSource?.CanRetry != false;

        internal MediaJobView View()
        {
            long now = Environment.TickCount64;
            var elapsed = TimeSpan.FromMilliseconds(Started == 0 ? 0 : (Finished == 0 ? now : Finished) - Started);
            double phaseSeconds = (now - Math.Max(Started, PhaseStarted)) / 1000d;
            TimeSpan? remaining = Active && Progress is >= 0.1 and < 1 && phaseSeconds >= 3
                ? TimeSpan.FromSeconds(phaseSeconds * (1 / Progress.Value - 1)) : null;
            return new(Id, Request.Name, Request.Share, State, State == MediaJobState.Completed ? 1 : Active ? Progress : null,
                elapsed, remaining, State == MediaJobState.Completed ? Output : null, Active ? null : Message, CanRetry)
                {
                    Import = Request.Import,
                    Kind = Request.Share ? "Share" : Request.Import ? "Import" :
                        Request.ActivityName == "Remuxing clip" ? "Remux" : kind,
                    SourceLabel = sources ?? (Request.Sources.Count == 1 ? Path.GetFileName(Request.Sources[0].Path) :
                        Request.Sources.Count > 1 ? $"{Request.Sources.Count} source files" : null),
                    DestinationLabel = Request.PublishesOutput ? Path.GetFileName(Output ?? Request.Destination) : null,
                    CanReveal = State == MediaJobState.Completed && OutputIdentity != null,
                    VerifiedOutput = State == MediaJobState.Completed ? OutputIdentity : null,
                    FailureCode = State == MediaJobState.Failed ? Failure?.Code : null,
                    FailedPhase = State == MediaJobState.Failed ? Failure?.Phase : null
                };
        }
    }
}
