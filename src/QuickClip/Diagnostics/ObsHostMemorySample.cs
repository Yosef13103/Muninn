using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace QuickClip;

internal enum ObsHostMemoryState { Running, Exited, Unavailable, Ended }

/// <summary>
/// One opt-in development reading of the exact owned libobs host process, kept apart from the app's own
/// <see cref="ProcessMemorySample"/> (a child process is never included in the app's figures, and vice versa).
/// Memory fields are present only for <see cref="ObsHostMemoryState.Running"/>; an exited, unavailable or ended host
/// has no figures rather than zeros. Identity (generation, PID, creation time) comes from the owner's registration,
/// never from a PID or name lookup.
/// </summary>
internal readonly record struct ObsHostMemorySample(
    ObsHostMemoryState State,
    long Generation,
    int ProcessId,
    long CreatedFileTimeUtc,
    long? WorkingSetBytes,
    long? PeakWorkingSetBytes,
    long? PrivateBytes,
    long? PeakCommitBytes,
    int? ExitCode,
    string? Reason,
    int DroppedEnds = 0)
{
    internal static ObsHostMemorySample Running(long workingSet, long peakWorkingSet, long privateBytes, long peakCommit) =>
        new(ObsHostMemoryState.Running, 0, 0, 0, workingSet, peakWorkingSet, privateBytes, peakCommit, null, null);

    internal static ObsHostMemorySample Exited(int? exitCode) =>
        new(ObsHostMemoryState.Exited, 0, 0, 0, null, null, null, null, exitCode, null);

    internal static ObsHostMemorySample Unavailable(string reason) =>
        new(ObsHostMemoryState.Unavailable, 0, 0, 0, null, null, null, null, null, reason);

    internal static ObsHostMemorySample Ended(string reason) =>
        new(ObsHostMemoryState.Ended, 0, 0, 0, null, null, null, null, null, reason);

    /// <summary>
    /// The development log line. Every measurement key carries a <c>host</c> prefix so the child's figures can
    /// never be summed into, or mistaken for, the app's <c>process-memory</c>/<c>replay-memory</c> keys.
    /// </summary>
    internal string ToLogLine()
    {
        var line = new System.Text.StringBuilder("obs-host-memory scope=child-process");
        line.Append(CultureInfo.InvariantCulture, $" hostGeneration={Generation} hostPid={ProcessId}");
        line.Append(" hostCreatedUtc=").Append(CreatedFileTimeUtc > 0
            ? DateTime.FromFileTimeUtc(CreatedFileTimeUtc).ToString("O", CultureInfo.InvariantCulture)
            : "unknown");
        line.Append(" state=").Append(State switch
        {
            ObsHostMemoryState.Running => "running",
            ObsHostMemoryState.Exited => "exited",
            ObsHostMemoryState.Ended => "ended",
            _ => "unavailable",
        });
        if (State == ObsHostMemoryState.Running)
            line.Append(CultureInfo.InvariantCulture,
                $" hostWorkingSetBytes={WorkingSetBytes} hostPeakWorkingSetBytes={PeakWorkingSetBytes} " +
                $"hostPrivateBytes={PrivateBytes} hostPeakCommitBytes={PeakCommitBytes}");
        if (State == ObsHostMemoryState.Exited)
            line.Append(" hostExitCode=").Append(ExitCode is int code ? code.ToString(CultureInfo.InvariantCulture) : "unknown");
        if (Reason is not null) line.Append(" reason=").Append(Reason);
        if (DroppedEnds > 0) line.Append(CultureInfo.InvariantCulture, $" hostDroppedEnds={DroppedEnds}");
        return line.ToString();
    }
}

/// <summary>The owned host as seen by diagnostics: its fixed identity and a cheap, lock-local memory reading.</summary>
internal interface IObsHostMemorySource
{
    int ProcessId { get; }
    long CreatedFileTimeUtc { get; }
    ObsHostMemorySample SampleMemory();
}

/// <summary>
/// Holds at most one registered owned host for the opt-in 5-second sampler. Registration is a reference swap; the
/// sampler reads the host outside this gate and outside every capture lock. Nothing polls unless the development
/// sampler runs, and every ended registration is reported exactly once, in generation order. Rapid turnover between
/// ticks keeps at most <see cref="MaxPendingEnds"/> end reports; older ones are dropped and counted on the oldest kept
/// report (<c>hostDroppedEnds</c>), so a burst can neither grow memory nor lose the fact that ends were dropped.
/// A host whose process exited is reported <c>exited</c> once per registration, not on every tick.
/// </summary>
internal static class ObsHostMemoryDiagnostics
{
    internal const int MaxPendingEnds = 4;

    private static readonly object Gate = new();
    private static readonly Queue<ObsHostMemorySample> PendingEnds = new(MaxPendingEnds);
    private static long _nextGeneration;
    private static Registration? _current;
    private static int _droppedEnds;

    internal static IDisposable Register(IObsHostMemorySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Identity is read from the owner before the gate, so a source can never run inside it.
        int pid = source.ProcessId;
        long created = source.CreatedFileTimeUtc;
        lock (Gate)
        {
            var registration = new Registration(source, ++_nextGeneration, pid, created);
            if (_current is { } previous) EnqueueEndLocked(previous.Stamp(ObsHostMemorySample.Ended("superseded")));
            _current = registration;
            return registration;
        }
    }

    /// <summary>Pending end reports first (once each, oldest first), then the current host's reading; empty when no host is owned.</summary>
    internal static LiveOwnedProcesses.Identity? LiveIdentity()
    {
        lock(Gate)
        {
            if(_current==null)return null;
            var stamp=_current.Stamp(default);
            return new LiveOwnedProcesses.Identity(stamp.ProcessId,stamp.CreatedFileTimeUtc);
        }
    }

    internal static IReadOnlyList<ObsHostMemorySample> TakeSamples()
    {
        Registration? current;
        lock (Gate) current = _current;
        if (current is null)
        {
            lock (Gate) return DrainEndsLocked(null);
        }

        ObsHostMemorySample reading;
        try { reading = current.Source.SampleMemory(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ObjectDisposedException)
        {
            reading = ObsHostMemorySample.Unavailable("error");
        }
        // Ends are drained after the read, so a host unregistered or superseded while it was read reports its end in
        // this tick (after any earlier ends), never a reading of a released owner.
        lock (Gate)
        {
            if (!ReferenceEquals(_current, current)) return DrainEndsLocked(null);
            if (reading.State == ObsHostMemoryState.Exited)
            {
                if (current.ExitReported) return DrainEndsLocked(null);
                current.ExitReported = true;
            }
            return DrainEndsLocked(current.Stamp(reading));
        }
    }

    /// <summary>Test hook: forgets every registration and pending report.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _current = null;
            PendingEnds.Clear();
            _droppedEnds = 0;
        }
    }

    private static void EnqueueEndLocked(ObsHostMemorySample ended)
    {
        if (PendingEnds.Count == MaxPendingEnds)
        {
            PendingEnds.Dequeue();
            _droppedEnds++;
        }
        PendingEnds.Enqueue(ended);
    }

    private static List<ObsHostMemorySample> DrainEndsLocked(ObsHostMemorySample? reading)
    {
        var samples = new List<ObsHostMemorySample>(PendingEnds.Count + 1);
        while (PendingEnds.TryDequeue(out var ended))
        {
            if (_droppedEnds > 0)
            {
                ended = ended with { DroppedEnds = _droppedEnds };
                _droppedEnds = 0;
            }
            samples.Add(ended);
        }
        if (reading is { } current) samples.Add(current);
        return samples;
    }

    private sealed class Registration(IObsHostMemorySource source, long generation, int pid, long created) : IDisposable
    {
        internal IObsHostMemorySource Source { get; } = source;
        internal long Generation => generation;

        /// <summary>Guarded by <see cref="Gate"/>.</summary>
        internal bool ExitReported { get; set; }

        internal ObsHostMemorySample Stamp(ObsHostMemorySample reading) =>
            reading with { Generation = generation, ProcessId = pid, CreatedFileTimeUtc = created, DroppedEnds = 0 };

        public void Dispose()
        {
            lock (Gate)
            {
                // A stale or superseded registration can never remove, or report the end of, a newer host.
                if (!ReferenceEquals(_current, this)) return;
                _current = null;
                EnqueueEndLocked(Stamp(ObsHostMemorySample.Ended("session-ended")));
            }
        }
    }
}

/// <summary>Reads one exact process handle the owner already holds; never opens a process by PID or name.</summary>
internal static class ObsHostMemoryReader
{
    private const uint WaitObject0 = 0;

    internal static long CreationFileTimeUtc(SafeProcessHandle handle) =>
        GetProcessTimes(handle, out long created, out _, out _, out _) ? created : 0;

    /// <summary>
    /// Exit is checked before and after the reading, so a host that exits mid-sample reports <c>exited</c>, never
    /// a stale working set. A creation time that differs from the owner's record reports <c>unavailable</c>.
    /// </summary>
    internal static ObsHostMemorySample Read(SafeProcessHandle handle, long expectedCreatedFileTimeUtc)
    {
        if (handle.IsInvalid || handle.IsClosed) return ObsHostMemorySample.Unavailable("handle");
        if (HasExited(handle)) return ObsHostMemorySample.Exited(ExitCodeOf(handle));
        if (expectedCreatedFileTimeUtc <= 0 || CreationFileTimeUtc(handle) != expectedCreatedFileTimeUtc)
            return ObsHostMemorySample.Unavailable("identity");
        var counters = new ProcessMemoryCountersEx { Cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>() };
        if (!K32GetProcessMemoryInfo(handle, ref counters, counters.Cb))
            return HasExited(handle) ? ObsHostMemorySample.Exited(ExitCodeOf(handle)) : ObsHostMemorySample.Unavailable("memory");
        if (HasExited(handle)) return ObsHostMemorySample.Exited(ExitCodeOf(handle));
        return ObsHostMemorySample.Running(checked((long)counters.WorkingSetSize), checked((long)counters.PeakWorkingSetSize),
            checked((long)counters.PrivateUsage), checked((long)counters.PeakPagefileUsage));
    }

    private static bool HasExited(SafeProcessHandle handle) => WaitForSingleObject(handle, 0) == WaitObject0;

    private static int? ExitCodeOf(SafeProcessHandle handle) =>
        GetExitCodeProcess(handle, out uint code) ? unchecked((int)code) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx
    {
        public uint Cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process, ref ProcessMemoryCountersEx counters, uint cb);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
