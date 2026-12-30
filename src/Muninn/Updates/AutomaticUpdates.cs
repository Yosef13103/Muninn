namespace Muninn.Updates;

// Dispatcher-owned state. Background work only fills the package cache. It has no shutdown authority.
internal sealed class AutomaticUpdates(
    Func<ReleaseInfo, bool, CancellationToken, Task<string>> fetch, Action changed)
{
    internal sealed record Download(ReleaseInfo Release, bool Setup, string Path);
    private CancellationTokenSource? pending;
    private ReleaseInfo? target;
    private bool installed, stopped;
    private int failures;
    private DateTime retryAt;

    internal Download? Ready { get; private set; }
    internal bool Downloading => pending != null;
    internal bool RetryPending => failures != 0;
    internal Task Completion { get; private set; } = Task.CompletedTask;

    internal static bool CanFetch(AppSettings settings, bool cached, string? error) =>
        settings.CheckForUpdates && settings.AutoDownloadUpdates && !settings.LoadFailed && !cached && error == null;

    internal static bool CanApply(AppSettings settings, Download? ready, ReleaseInfo? current, bool installed,
        bool cached, string? error, bool checking) =>
        installed && !checking && settings.AutoInstallUpdates && CanFetch(settings, cached, error) &&
        ready is { Setup: true } && ready.Release == current && MuninnReleaseFeed.Pinned(ready.Release, true);

    internal void Refresh(ReleaseInfo? release, bool setup, DateTime now, bool retry = false)
    {
        if (stopped) return;
        if (release != null && !MuninnReleaseFeed.Pinned(release, setup)) release = null;
        if (target == release && installed == setup)
        {
            if (release == null || pending != null || Ready != null || retry && now < retryAt) return;
        }
        else
        {
            Reset();
            target = release;
            installed = setup;
        }
        if (release != null)
        {
            pending = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            Completion = RunAsync(release, setup, pending);
        }
        changed();
    }

    private async Task RunAsync(ReleaseInfo release, bool setup, CancellationTokenSource request)
    {
        try
        {
            string path = await Task.Run(() => fetch(release, setup, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (pending != request) return;
            Ready = new(release, setup, path);
            failures = 0;
        }
        catch (Exception ex)
        {
            if (pending != request) return;
            var now = DateTime.UtcNow;
            retryAt = now + UpdateSchedule.AfterFailure(++failures, now, null);
            Log.Failure(DiagnosticCategory.Updater, "Background package download failed", ex);
        }
        finally
        {
            request.Dispose();
            if (pending == request)
            {
                pending = null;
                changed();
            }
        }
    }

    private void Reset()
    {
        var old = pending;
        pending = null;
        target = null;
        Ready = null;
        failures = 0;
        old?.Cancel();
    }

    internal void Stop()
    {
        stopped = true;
        Reset();
    }
}
