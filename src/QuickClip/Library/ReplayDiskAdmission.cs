using System.Diagnostics;

namespace QuickClip.Library;

/// <summary>Prefer saves before starting background I/O on the same mounted volume.</summary>
internal sealed class ReplayDiskAdmission(Func<string, string?> volumeOf, TimeSpan maxWait)
{
    internal static ReplayDiskAdmission Current { get; } =
        new(LibraryFiles.RootVolume, TimeSpan.FromSeconds(2));

    private sealed class ActiveSave(ReplayDiskAdmission owner, string volume) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.EndSave(volume);
        }
    }

    private sealed class Volume
    {
        internal int Saves;
        internal TaskCompletionSource Idle { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Volume> _active = new(StringComparer.OrdinalIgnoreCase);

    internal IDisposable? BeginSave(string directory)
    {
        if (volumeOf(directory) is not { } volume) return null;
        lock (_gate)
        {
            if (!_active.TryGetValue(volume, out var state)) _active.Add(volume, state = new());
            state.Saves++;
            return new ActiveSave(this, volume);
        }
    }

    private void EndSave(string volume)
    {
        lock (_gate)
        {
            var state = _active[volume];
            if (--state.Saves != 0) return;
            _active.Remove(volume);
            state.Idle.SetResult();
        }
    }

    // Opportunistic previews/counts can wait for the actual idle boundary
    // rather than competing with a slow durable save after the fairness cap.
    // Explicit user work retains the existing bounded admission policy.
    internal async Task WaitForBackgroundAsync(string directory, string operation, CancellationToken token,
        bool deferUntilIdle = false)
    {
        token.ThrowIfCancellationRequested();
        if (volumeOf(directory) is not { } volume) return;
        Task? idle = WaitForIdle(volume);
        if (idle == null) return;
        long started = Stopwatch.GetTimestamp();
        bool capped = false;
        try
        {
            while (idle != null)
            {
                if (deferUntilIdle)
                    await idle.WaitAsync(token).ConfigureAwait(false);
                else
                {
                    TimeSpan remaining = maxWait - Stopwatch.GetElapsedTime(started);
                    if (remaining <= TimeSpan.Zero) { capped = true; break; }
                    await idle.WaitAsync(remaining, token).ConfigureAwait(false);
                }
                idle = WaitForIdle(volume);
            }
        }
        catch (TimeoutException) { capped = true; }
        if (Log.Enabled)
            Log.OperationEvent(DiagnosticCategory.Library, FormattableString.Invariant(
                $"Replay disk admission: {operation} waited {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms (limit reached: {capped})."));
    }

    private Task? WaitForIdle(string volume)
    {
        lock (_gate) return _active.GetValueOrDefault(volume)?.Idle.Task;
    }
}
