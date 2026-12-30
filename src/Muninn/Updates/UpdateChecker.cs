using System.Net;
using System.Net.Http;
using System.Text.Json;
using Muninn.Shell;

namespace Muninn.Updates;

internal enum UpdateTrigger { Manual, Startup, Scheduled, Retry }

internal enum UpdateFailure { None, Offline, RateLimited, Server, Refused, Invalid }

/// <summary>One release-feed answer. A 304 carries no body; the checker reuses its cached copy.</summary>
internal sealed record FeedResponse(HttpStatusCode Status, string? Json = null, string? ETag = null, DateTime? RetryAtUtc = null);

/// <summary>When automatic checks run. Checking never downloads or installs anything.</summary>
internal static class UpdateSchedule
{
    /// <summary>First automatic check after the process starts (the network is often not ready at logon).</summary>
    internal static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    /// <summary>How often the owner asks whether a check is due; due-ness itself uses the wall clock.</summary>
    internal static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);
    /// <summary>A long-lived app sees a new release within this long. Unchanged answers are conditional (304).</summary>
    internal static readonly TimeSpan SuccessInterval = TimeSpan.FromHours(3);
    /// <summary>The longest the schedule ever waits (failure backoff cap).</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromHours(6);
    /// <summary>A restart soon after a good check reuses it instead of calling GitHub again.</summary>
    internal static readonly TimeSpan RestartInterval = TimeSpan.FromHours(1);
    /// <summary>A newer release exists but its packages are not verifiable yet (still uploading).</summary>
    internal static readonly TimeSpan PendingPackagesInterval = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromHours(2);
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6)];

    internal static TimeSpan AfterFailure(int failures, DateTime nowUtc, DateTime? retryAtUtc)
    {
        var wait = Backoff[Math.Clamp(failures, 1, Backoff.Length) - 1];
        if (retryAtUtc is { } at && wait < MaxRateLimitWait && at - nowUtc is var hinted && hinted > wait)
            wait = hinted < MaxRateLimitWait ? hinted : MaxRateLimitWait;
        return wait;
    }
}

/// <summary>
/// The update-check engine: caching, conditional requests, retry with backoff, and once-per-version notification.
/// A failed check never discards an update that is already known.
/// </summary>
internal sealed class UpdateChecker(Func<string?, CancellationToken, Task<FeedResponse>> fetch, Func<DateTime> utcNow,
    Func<AppVersion> current, string? statePath)
{
    private const int CacheLimit = 1024 * 1024, StateLimit = 2 * 1024 * 1024;
    private sealed class State
    {
        public int Format { get; set; } = 1;
        public string? ETag { get; set; }
        public string? Feed { get; set; }
        public DateTime? LastSuccessUtc { get; set; }
        public Dictionary<string, DateTime> FirstSeen { get; set; } = [];
        public string? Notified { get; set; }
    }

    private readonly object gate = new();
    private State state = new();
    private bool loaded, attempted;
    private Task<ReleaseInfo?>? inflight;
    private DateTime nextUtc;

    public ReleaseInfo? Available { get; private set; }
    public string? LastError { get; private set; }
    public UpdateFailure LastFailure { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public DateTime? LastAttemptUtc { get; private set; }
    public DateTime? LastSuccessUtc => state.LastSuccessUtc;
    public bool IsChecking { get; private set; }
    /// <summary>The offered update came from the previous session's answer and has not been reconfirmed.</summary>
    public bool AvailableIsCached { get; private set; }
    public DateTime NextAutomaticUtc => nextUtc;
    public event Action? Changed;

    /// <summary>When the offered version was first detected (survives restarts), for a notice's expiry.</summary>
    public DateTime? FirstSeenUtc => Available is { } r && state.FirstSeen.TryGetValue(r.Version.ToString(), out var seen) ? seen : null;

    internal static int Code(AppVersion v) => Math.Min(v.Major, 99) * 10000 + Math.Min(v.Minor, 99) * 100 + Math.Min(v.Patch, 99);

    /// <summary>Offer what the previous session found, before any network call, and decide when to check first.</summary>
    public void RestoreCached()
    {
        var now = utcNow();
        lock (gate)
        {
            Load();
            nextUtc = now + UpdateSchedule.StartupDelay;
            if (state.Feed == null) return;
            try { Available = MuninnReleaseFeed.Pick(state.Feed, current()); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { state.Feed = null; state.ETag = null; return; }
            if (state.LastSuccessUtc is { } last && last <= now && last + UpdateSchedule.RestartInterval > nextUtc)
                nextUtc = last + UpdateSchedule.RestartInterval;
            AvailableIsCached = Available != null;
        }
        if (Available != null) Changed?.Invoke();
    }

    /// <summary>The kind of automatic check that is due now, if any.</summary>
    public UpdateTrigger? DueTrigger(DateTime nowUtc)
    {
        lock (gate)
        {
            // A clock set backwards must not postpone checks past the longest wait the schedule ever asks for.
            if (inflight != null || nowUtc < nextUtc && nextUtc - nowUtc <= UpdateSchedule.MaxWait) return null;
            return !attempted ? UpdateTrigger.Startup : ConsecutiveFailures > 0 ? UpdateTrigger.Retry : UpdateTrigger.Scheduled;
        }
    }

    /// <summary>True once per version, across restarts: the caller shows the balloon.</summary>
    public bool TryClaimNotification(ReleaseInfo release)
    {
        lock (gate)
        {
            Load();
            string key = release.Version.ToString();
            if (state.Notified == key) return false;
            state.Notified = key;
            Save();
            return true;
        }
    }

    public Task<ReleaseInfo?> CheckAsync(UpdateTrigger trigger, CancellationToken ct = default)
    {
        lock (gate)
        {
            if (inflight != null) return inflight;
            IsChecking = true;
            return inflight = RunAsync(trigger, ct);
        }
    }

    private async Task<ReleaseInfo?> RunAsync(UpdateTrigger trigger, CancellationToken ct)
    {
        await Task.Yield();
        Changed?.Invoke();
        LogStart(trigger);
        try
        {
            lock (gate) { Load(); attempted = true; }
            string? etag = state is { ETag: { } tag, Feed: not null } ? tag : null;
            FeedResponse response;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                response = await fetch(etag, timeout.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                Fail(UpdateFailure.Offline, "couldn't reach GitHub", null, 0);
                return Available;
            }
            catch (InvalidDataException)
            {
                Fail(UpdateFailure.Invalid, "the release information was invalid", null, 0);
                return Available;
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException && !ct.IsCancellationRequested)
            {
                Fail(UpdateFailure.Refused, "the release information is unavailable", null, 0);
                return Available;
            }
            string? json = response.Status == HttpStatusCode.OK ? response.Json
                : response.Status == HttpStatusCode.NotModified && etag != null ? state.Feed : null;
            if (json == null)
            {
                var (kind, text) = response.Status switch
                {
                    HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden =>
                        (UpdateFailure.RateLimited, "GitHub is limiting update checks; Muninn will try again later"),
                    >= HttpStatusCode.InternalServerError => (UpdateFailure.Server, $"GitHub answered {(int)response.Status}"),
                    _ => (UpdateFailure.Refused, "the release information is unavailable")
                };
                Fail(kind, text, response.RetryAtUtc, (int)response.Status);
                return Available;
            }

            int unqualified = 0;
            ReleaseInfo? found;
            try { found = MuninnReleaseFeed.Pick(json, current(), _ => unqualified++); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                Fail(UpdateFailure.Invalid, "the release information was invalid", null, (int)response.Status);
                return Available;
            }

            var now = utcNow();
            lock (gate)
            {
                Available = found;
                AvailableIsCached = false;
                LastError = null;
                LastFailure = UpdateFailure.None;
                ConsecutiveFailures = 0;
                state.LastSuccessUtc = now;
                if (response.Status == HttpStatusCode.OK)
                {
                    // Never pair a fresh success timestamp with an older release or validator.
                    state.Feed = json.Length <= CacheLimit ? json : null;
                    state.ETag = state.Feed == null ? null : response.ETag;
                }
                var seen = state.FirstSeen;
                foreach (var key in seen.Keys.ToArray())
                    if (!AppVersion.TryParse(key, out var old) || !(old > current())) seen.Remove(key);
                if (found != null) seen.TryAdd(found.Version.ToString(), now);
                nextUtc = now + (found == null && unqualified > 0 ? UpdateSchedule.PendingPackagesInterval : UpdateSchedule.SuccessInterval);
                Save();
            }
            if (found != null) Log.Event(DiagnosticCategory.Updater, "Update available", code: Code(found.Version));
            else if (unqualified > 0) Log.Event(DiagnosticCategory.Updater, "Newer release is not verifiable yet", code: unqualified);
            else Log.Event(DiagnosticCategory.Updater, "No update available", code: (int)response.Status);
            return found;
        }
        finally
        {
            lock (gate) { IsChecking = false; inflight = null; }
            LastAttemptUtc = utcNow();
            Changed?.Invoke();
        }
    }

    // The previous Available stays: a transient failure must not hide an update that is still true.
    private void Fail(UpdateFailure kind, string text, DateTime? retryAtUtc, int status)
    {
        var now = utcNow();
        lock (gate)
        {
            LastFailure = kind;
            LastError = text;
            ConsecutiveFailures++;
            nextUtc = now + UpdateSchedule.AfterFailure(ConsecutiveFailures, now, retryAtUtc);
        }
        switch (kind)
        {
            case UpdateFailure.Offline: Log.Event(DiagnosticCategory.Updater, "Update check failed: offline", DiagnosticSeverity.Warning, status); break;
            case UpdateFailure.RateLimited: Log.Event(DiagnosticCategory.Updater, "Update check failed: rate limited", DiagnosticSeverity.Warning, status); break;
            case UpdateFailure.Server: Log.Event(DiagnosticCategory.Updater, "Update check failed: server error", DiagnosticSeverity.Warning, status); break;
            case UpdateFailure.Refused: Log.Event(DiagnosticCategory.Updater, "Update check failed: refused", DiagnosticSeverity.Warning, status); break;
            default: Log.Event(DiagnosticCategory.Updater, "Update check failed: invalid metadata", DiagnosticSeverity.Warning, status); break;
        }
    }

    private static void LogStart(UpdateTrigger trigger)
    {
        switch (trigger)
        {
            case UpdateTrigger.Startup: Log.Event(DiagnosticCategory.Updater, "Update check started (startup)"); break;
            case UpdateTrigger.Scheduled: Log.Event(DiagnosticCategory.Updater, "Update check started (scheduled)"); break;
            case UpdateTrigger.Retry: Log.Event(DiagnosticCategory.Updater, "Update check started (retry)"); break;
            default: Log.Event(DiagnosticCategory.Updater, "Update check started (manual)"); break;
        }
    }

    private void Load()
    {
        if (loaded) return;
        loaded = true;
        if (statePath == null) return;
        try
        {
            if (!File.Exists(statePath) || new FileInfo(statePath).Length > StateLimit) return;
            PersonalInstaller.RequireOrdinaryPath(statePath);
            state = JsonSerializer.Deserialize<State>(File.ReadAllText(statePath)) is { Format: 1 } read ? read : new State();
            // A saved answer can display a last-known update. Only a fresh response
            // may supply the package pins for this session's automatic installation.
            state.ETag = null;
            state.FirstSeen ??= [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            state = new State();
            Log.Failure(DiagnosticCategory.Updater, "Could not read update state", ex);
        }
    }

    private void Save()
    {
        if (statePath == null) return;
        try
        {
            PersonalInstaller.RequireOrdinaryPath(statePath);
            Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
            string temporary = statePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Failure(DiagnosticCategory.Updater, "Could not save update state", ex);
        }
    }
}
