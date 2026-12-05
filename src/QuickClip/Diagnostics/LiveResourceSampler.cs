using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace QuickClip;

// Only processes created by Muninn's media paths or registered by the recorder.
// A PID by itself is never evidence of ownership.
internal static class LiveOwnedProcesses
{
    internal record struct Identity(int Pid, long Created);
    private static readonly object Gate = new();
    private static readonly HashSet<Identity> Current = [];
    internal static IDisposable Track(Process process)
    {
        try
        {
            var id = new Identity(process.Id, process.StartTime.ToUniversalTime().ToFileTimeUtc());
            lock (Gate) Current.Add(id);
            return new Lease(id);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException) { return new Lease(null); }
    }
    internal static Identity[] Snapshot()
    {
        lock (Gate) return Current.ToArray();
    }
    private sealed class Lease(Identity? identity) : IDisposable
    {
        public void Dispose() { if (identity is { } id) lock (Gate) Current.Remove(id); }
    }
}

internal sealed class LiveResourceSampler : IDisposable
{
    internal record struct MemoryByProcess(bool IsParent, string Name, long PrivateBytes,
        long WorkingSetBytes, long? PrivateWorkingSetBytes);
    // PrivateBytes is commit, not RAM residency. Summed working sets can include
    // shared pages more than once. Private working sets exclude shared pages.
    internal record struct Sample(double? CpuPercent, long? PrivateBytes, double? GpuPercent, int Helpers,
        double? SystemCpuPercent, long? SystemUsedBytes, long? SystemTotalBytes,
        long? WorkingSetBytes = null, long? PrivateWorkingSetBytes = null,
        IReadOnlyList<MemoryByProcess>? Processes = null);
    private readonly Dictionary<LiveOwnedProcesses.Identity, TimeSpan> previous = [];
    private long lastTick;
    private (ulong Idle, ulong Total)? lastSystem;
    private IntPtr query, gpu;
    private bool gpuInitialized;
    private bool gpuWarmed;
    internal Sample Read()
    {
        using var current = Process.GetCurrentProcess();
        var self = new LiveOwnedProcesses.Identity(current.Id, current.StartTime.ToUniversalTime().ToFileTimeUtc());
        var ids = LiveOwnedProcesses.Snapshot().Append(self).ToList();
        if (ObsHostMemoryDiagnostics.LiveIdentity() is { } host) ids.Add(host);
        ids = ids.Distinct().ToList();
        var sampled = new Dictionary<LiveOwnedProcesses.Identity, TimeSpan>();
        long bytes = 0, working = 0, privateWorking = 0;
        bool memoryValid = true, privateWorkingValid = true, cpuValid = lastTick != 0;
        var memoryByProcess = new List<MemoryByProcess>();
        double cpu = 0;
        long now = Stopwatch.GetTimestamp();
        foreach (var id in ids)
        {
            try
            {
                using var p = Process.GetProcessById(id.Pid);
                if (p.StartTime.ToUniversalTime().ToFileTimeUtc() != id.Created || p.HasExited)
                { memoryValid = cpuValid = false; continue; }
                var time = p.TotalProcessorTime;
                var processMemory = ReadProcessMemory(p);
                if (p.HasExited) { memoryValid = cpuValid = false; continue; }
                sampled[id] = time;
                bytes += processMemory.PrivateBytes;
                working += processMemory.WorkingSetBytes;
                if (processMemory.PrivateWorkingSetBytes is long resident) privateWorking += resident;
                else privateWorkingValid = false;
                memoryByProcess.Add(new(id == self, p.ProcessName, processMemory.PrivateBytes,
                    processMemory.WorkingSetBytes, processMemory.PrivateWorkingSetBytes));
                if (previous.TryGetValue(id, out var old) && time >= old) cpu += (time - old).TotalSeconds;
                else cpuValid = false;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
            { memoryValid = cpuValid = false; }
        }
        // Processes that appeared or disappeared during the interval make a
        // full aggregate delta unavailable, not an invented zero.
        if (previous.Keys.Except(sampled.Keys).Any()) cpuValid = false;
        double elapsed = lastTick == 0 ? 0 : Stopwatch.GetElapsedTime(lastTick, now).TotalSeconds;
        double? percent = cpuValid && elapsed > 0 ? Math.Clamp(cpu / elapsed / Environment.ProcessorCount * 100, 0, 100) : null;
        previous.Clear(); foreach (var (id, time) in sampled) previous[id] = time;
        lastTick = now;
        var gpuValue = ReadGpu(sampled.Keys.Select(id => id.Pid).ToHashSet());
        if (sampled.Count != ids.Count || !cpuValid) gpuValue = null;
        double? systemCpu = null;
        if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
        {
            ulong total = kernel + user;
            if(lastSystem is {} old && total > old.Total && idle >= old.Idle)
                systemCpu = Math.Clamp(100 * (1 - (idle-old.Idle)/(double)(total-old.Total)),0,100);
            lastSystem=(idle,total);
        }
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        bool memOk = GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical >= memory.AvailablePhysical;
        return new(percent, memoryValid ? bytes : null, gpuValue, ids.Count - 1, systemCpu,
            memOk ? (long)(memory.TotalPhysical-memory.AvailablePhysical) : null, memOk ? (long)memory.TotalPhysical : null,
            memoryValid ? working : null, memoryValid && privateWorkingValid ? privateWorking : null,
            memoryValid ? memoryByProcess.AsReadOnly() : null);
    }

    // EX2 is supported on fully patched Windows 10/11. Unsupported or denied
    // calls fall back to the older commit/working-set counters, not zero.
    internal static (long PrivateBytes, long WorkingSetBytes, long? PrivateWorkingSetBytes) ReadProcessMemory(Process process)
    {
        try
        {
            uint size = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>();
            var counters = new ProcessMemoryCountersEx2 { Size = size };
            if (K32GetProcessMemoryInfo(process.SafeHandle, ref counters, size) && counters.Size == size &&
                counters.PrivateWorkingSetSize <= counters.WorkingSetSize &&
                counters.WorkingSetSize <= (ulong)long.MaxValue && counters.PrivateUsage <= (ulong)long.MaxValue)
                return ((long)counters.PrivateUsage, (long)counters.WorkingSetSize, (long)counters.PrivateWorkingSetSize);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or EntryPointNotFoundException)
        { }
        return (process.PrivateMemorySize64, process.WorkingSet64, null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2
    {
        internal uint Size, PageFaultCount;
        internal nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage,
            PrivateUsage, PrivateWorkingSetSize;
        internal ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process,
        ref ProcessMemoryCountersEx2 counters, uint size);
    private double? ReadGpu(HashSet<int> pids)
    {
        if (!gpuInitialized)
        {
            gpuInitialized = true;
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) return null;
            if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out gpu) != 0)
            { PdhCloseQuery(query); query = IntPtr.Zero; return null; }
        }
        if (query == IntPtr.Zero || PdhCollectQueryData(query) != 0) return null;
        if (!gpuWarmed) { gpuWarmed = true; return null; }
        uint length = 0, count = 0;
        const uint DoubleFormat = 0x200;
        if (PdhGetFormattedCounterArrayW(gpu, DoubleFormat, ref length, ref count, IntPtr.Zero) != 0x800007D2 ||
            length == 0 || length > 8*1024*1024) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (PdhGetFormattedCounterArrayW(gpu, DoubleFormat, ref length, ref count, buffer) != 0 ||
                count > length / Marshal.SizeOf<CounterItem>()) return null;
            var engines = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
            for (int i=0; i<count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, i*Marshal.SizeOf<CounterItem>()));
                if (item.Status > 1 || !double.IsFinite(item.Value) || item.Value < 0) continue;
                string? name = Marshal.PtrToStringUni(item.Name);
                if (name==null || !name.StartsWith("pid_",StringComparison.OrdinalIgnoreCase)) continue;
                int sep = name.IndexOf('_',4);
                if(sep<0 || !int.TryParse(name.AsSpan(4,sep-4),out int pid) || !pids.Contains(pid))continue;
                // The instance suffix identifies physical adapter/engine.
                // Sum ownership within an engine, then report the busiest one.
                string engine = name[(sep+1)..];
                int duplicate = engine.LastIndexOf('#'); if(duplicate>=0)engine=engine[..duplicate];
                engines[engine] = engines.GetValueOrDefault(engine) + item.Value;
            }
            return engines.Count == 0 ? null : Math.Clamp(engines.Values.Max(),0,100);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    public void Dispose() { if(query!=IntPtr.Zero){PdhCloseQuery(query);query=IntPtr.Zero;} }
    [StructLayout(LayoutKind.Sequential)] private struct CounterItem { internal IntPtr Name; internal uint Status; internal double Value; }
    [StructLayout(LayoutKind.Sequential)] private struct MemoryStatus
    { internal uint Length, Load; internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended; }
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source,IntPtr user,out IntPtr query);
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query,string path,IntPtr user,out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter,uint format,ref uint length,ref uint count,IntPtr buffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("kernel32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    [DllImport("kernel32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
