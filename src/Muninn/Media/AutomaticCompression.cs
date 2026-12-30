using System.Runtime.InteropServices;
using System.Text.Json;
using Muninn.Library;
using Muninn.Recording;
using Outcome = Muninn.Library.LibraryIndex.CompressionOutcome;

namespace Muninn.Media;

/// <summary>What the PC is doing. Work starts only after a quiet period and stops as soon as someone needs the PC.</summary>
internal readonly record struct CompressionActivity(bool Capturing, bool Combining, bool OtherJobs, bool FullScreen, bool OnBattery, TimeSpan InputIdle)
{
    internal static readonly TimeSpan IdleBeforeStart = TimeSpan.FromMinutes(5);
    private bool Busy => Capturing || Combining || OtherJobs || FullScreen || OnBattery;
    internal bool CanStart => !Busy && InputIdle >= IdleBeforeStart;
    internal bool MustStop => Busy || InputIdle < TimeSpan.FromSeconds(10);
}

/// <summary>Finished clips waiting for an idle PC. Kept on disk because that can be days after the recording.
/// Entries name exact files; a clip that changed in the meantime is dropped when its turn comes.</summary>
internal sealed class CompressionQueue(string file)
{
    internal const int Capacity = 256, MaxAttempts = 3;
    internal sealed record Entry(MediaSource Source, int Attempts, DateTime NotBefore)
    {
        internal bool LastAttempt => Attempts + 1 >= MaxAttempts;
    }
    private readonly object _gate = new();
    private List<Entry>? _entries;

    internal int Count { get { lock (_gate) return Entries.Count; } }

    internal bool TryAdd(MediaSource source)
    {
        lock (_gate)
        {
            if (source.Stamp.Identity == null || Entries.Count >= Capacity || Entries.Any(e => e.Source == source)) return false;
            Entries.Add(new(source, 0, DateTime.MinValue));
            Save();
            return true;
        }
    }

    internal Entry? Next(DateTime now) { lock (_gate) return Entries.Find(e => e.NotBefore <= now); }

    internal void Settle(Entry entry, Outcome outcome, DateTime now)
    {
        lock (_gate)
        {
            // Cleared while it ran: the user turned compression off.
            if (!Entries.Remove(entry)) return;
            // An interruption is not the clip's fault. Failures wait 5 then 20 minutes, then the clip is left alone.
            if (outcome == Outcome.Interrupted) Entries.Add(entry with { NotBefore = now.AddMinutes(2) });
            else if (outcome == Outcome.Failed && !entry.LastAttempt)
                Entries.Add(entry with { Attempts = entry.Attempts + 1, NotBefore = now.AddMinutes(entry.Attempts == 0 ? 5 : 20) });
            Save();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            if (Entries.Count == 0) return;
            Entries.Clear();
            Save();
        }
    }

    private List<Entry> Entries => _entries ??= Load();

    private List<Entry> Load()
    {
        try
        {
            if (new FileInfo(file) is { Exists: true, Length: <= 1024 * 1024 } &&
                JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(file)) is { } saved)
                return saved.Where(e => e?.Source is { Path.Length: > 0, Stamp.Identity: not null } && Path.IsPathFullyQualified(e.Source.Path))
                    .Take(Capacity).ToList();
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is JsonException)
        { Log.Failure(DiagnosticCategory.Library, "Compression queue could not be read", ex); }
        return [];
    }

    // Losing this list only means some clips keep their original size.
    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string staged = $"{file}.{Guid.NewGuid():N}.tmp";
            var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output) JsonSerializer.Serialize(output, _entries);
                File.Move(staged, file, overwrite: true);
            }
            catch
            {
                File.Delete(staged);
                throw;
            }
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex))
        { Log.Failure(DiagnosticCategory.Library, "Compression queue could not be saved", ex); }
    }
}

/// <summary>Optional: makes new replay clips smaller while nobody is using the PC. Off by default.</summary>
internal sealed class AutomaticCompression
{
    // Small clips have little to give back and would only add retained originals.
    internal const long MinimumBytes = 20 * 1024 * 1024;
    internal static AutomaticCompression Current { get; } = new();

    /// <summary>The exact original and the verified file that replaced it at the same path. Raised on a worker thread.</summary>
    internal event Action<MediaSource, MediaSource>? Compressed;

    private readonly CompressionQueue _queue = new(Path.Combine(AppProfile.LocalDirectory, "compression-queue.json"));
    private readonly EditorReplacement _replacement = new(Path.Combine(AppProfile.LocalDirectory, "editor-replacements"),
        _ => EditorReplacement.PrepareStorage(AppSettings.Current.ClipsFolder))
        { Rebind = PersonalLibrary.Current.RebindReplacedMediaAsync };
    internal Task RebindBeforeScanAsync(Func<string, bool> allowed, CancellationToken token) =>
        _replacement.RebindBeforeScanAsync(allowed, token);

    private readonly SemaphoreSlim _wake = new(0);
    private readonly object _gate = new(), _submitting = new();
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private int _resetRequested;
    private Guid _job;

    private static bool Enabled => AppSettings.Current.AutoCompressClips && PersonalLibrary.Enabled;

    internal void Start()
    {
        lock (_gate)
        {
            if (_stop != null) return;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _loop = Task.Run(() => RunAsync(token));
        }
    }

    /// <summary>Queue a finished library clip. Call only once its final file is committed and verified.</summary>
    internal void Offer(MediaSource media)
    {
        lock (_gate) if (_stop is not { IsCancellationRequested: false }) return;
        if (Enabled && media.Stamp.Bytes >= MinimumBytes && _queue.TryAdd(media)) SettingChanged();
    }

    /// <summary>Apply the preference now instead of at the next poll.</summary>
    internal void SettingChanged()
    {
        // A quick off/on between two idle polls must still cancel the old batch.
        if (!Enabled) Interlocked.Exchange(ref _resetRequested, 1);
        lock (_gate) if (_wake.CurrentCount == 0) _wake.Release();
    }

    internal void Stop() { lock (_gate) _stop?.Cancel(); }

    internal Task StopAsync()
    {
        Stop();
        return _loop;
    }

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                if (Interlocked.Exchange(ref _resetRequested, 0) != 0 || !Enabled) _queue.Clear();
                if (Enabled && _queue.Next(DateTime.UtcNow) is { } entry && ReadActivity().CanStart)
                    await CompressAsync(entry, stop).ConfigureAwait(false);
                else
                    await _wake.WaitAsync(_queue.Count == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(30), stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Automatic compression stopped", ex); }
    }

    private async Task CompressAsync(CompressionQueue.Entry entry, CancellationToken stop)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop);
        bool MustStop() => !Enabled || Volatile.Read(ref _resetRequested) != 0 || ReadActivity().MustStop;
        var result = new LibraryIndex.CompressionResult(Outcome.Failed);
        try
        {
            var work = Task.Run(() => PersonalLibrary.Current.CompressRecordingAsync(entry.Source, _replacement, entry.LastAttempt,
                MustStop, attempt.Token, request =>
                {
                    lock (_submitting)
                    {
                        var submission = MediaJobs.Current.Submit(request);
                        _job = submission.Id;
                        return submission;
                    }
                }), CancellationToken.None);
            while (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None)).ConfigureAwait(false) != work)
                if (!attempt.IsCancellationRequested && MustStop()) await attempt.CancelAsync().ConfigureAwait(false);
            result = await work.ConfigureAwait(false);
        }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Clip compression failed", ex); }
        _queue.Settle(entry, result.Outcome, DateTime.UtcNow);
        Log.Structured(DiagnosticCategory.Library, "compression", new { outcome = result.Outcome.ToString(), attempt = entry.Attempts + 1,
            before = entry.Source.Stamp.Bytes, after = result.Output?.Stamp.Bytes });
        if (result.Output is not { } output) return;
        try { Compressed?.Invoke(entry.Source, output); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Compressed clip notification incomplete", ex); }
    }

    private CompressionActivity ReadActivity()
    {
        bool others;
        // Our own job must never look like someone else's between its submission and recording its ID.
        lock (_submitting) others = MediaJobs.Current.Snapshot().Any(job => job.Active && job.Id != _job);
        return new(Recorder.Instance.IsRunning, ReplayAutoConsolidation.Current.BlocksRemux, others,
            SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4,
            !GetSystemPowerStatus(out var power) || power.AcLine != 1, InputIdle());
    }

    private static TimeSpan InputIdle()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        // Unknown means in use.
        return GetLastInputInfo(ref input) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Time)) : TimeSpan.Zero;
    }

    internal EditorReplacement.KeptOriginals KeptOriginals() => _replacement.AutomaticOriginals();

    /// <summary>The user accepted these compressed clips: delete the originals that Undo would have restored.</summary>
    internal int RemoveKeptOriginals(EditorReplacement.KeptOriginals shown) => _replacement.AcceptAutomatic(shown.Receipts);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { internal uint Size, Time; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { internal byte AcLine, Battery, Percent, Saver; internal int Remaining, Full; }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput info);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    // 2 busy (full-screen app), 3 full-screen Direct3D, 4 presentation.
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHQueryUserNotificationState(out int state);
}
