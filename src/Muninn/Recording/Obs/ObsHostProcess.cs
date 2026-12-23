using System.Diagnostics;
using System.Text;
using Muninn.Media;

namespace Muninn.Recording.Obs;

internal enum ObsHostOutcome { Ready, Exited, TimedOut }

/// <summary>
/// Owns one Muninn.ObsHost process: libobs never loads into Muninn, and the host cannot outlive its owner.
/// The host is started in a fresh empty working directory, joined to a kill-on-close job before it is told to
/// start, given a bounded start-up deadline and a bounded cooperative stop, then killed.
/// </summary>
internal sealed class ObsHostProcess : IDisposable, IObsHostMemorySource
{
    internal const string Prefix = "qc-obs-host: ";

    private readonly Process _process;
    private readonly ExportProcessScope _scope;
    private ObsNtPinnedPayload? _pinnedPayload;
    private readonly DiagnosticLines _lines = new();
    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _input = new();
    private bool _disposed, _inputClosed;
    private ObsTargetOwner? _owner;
    private bool _trial;
    internal Microsoft.Win32.SafeHandles.SafeProcessHandle ProcessHandle => _process.SafeHandle;
    private volatile uint _textureHandle;
    internal uint TextureHandle => _textureHandle;
    private long _hookFrameIntervalNs;
    internal long? HookFrameIntervalNs => Interlocked.Read(ref _hookFrameIntervalNs) is > 0 and var ns ? ns : null;

    internal static long? ParseHookFrameInterval(string value) =>
        long.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out long ns) && ns > 0 ? ns : null;

    private ObsHostProcess(Process process, ExportProcessScope scope)
    {
        _process = process;
        _scope = scope;
    }

    // Guards the process handle against release while the opt-in memory sampler reads it; never held by capture paths.
    private readonly object _sampleGate = new();
    private bool _handleReleased;
    private int _processId;
    private long _createdFileTimeUtc;

    // Fixed at start from the owned handle, so diagnostics never resolve the host by PID or name.
    public int ProcessId => _processId != 0 ? _processId : _process.Id;
    public long CreatedFileTimeUtc => _createdFileTimeUtc;

    /// <summary>Opt-in diagnostics: the exact owned handle's memory, or an explicit exited/unavailable state.</summary>
    public ObsHostMemorySample SampleMemory()
    {
        lock (_sampleGate)
        {
            if (_handleReleased) return ObsHostMemorySample.Unavailable("disposed");
            return ObsHostMemoryReader.Read(_process.SafeHandle, _createdFileTimeUtc);
        }
    }
    internal bool HasExited => _process.HasExited;
    internal int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    /// <summary>Bounded copy of the host's protocol and warning lines.</summary>
    internal IReadOnlyList<string> Lines => _lines.Snapshot();

    internal sealed class DiagnosticLines
    {
        private const int StartupLines = 48, RecentLines = 152, MaxLineLength = 400;
        private readonly List<string> _startup = new(StartupLines);
        private readonly Queue<string> _recent = new(RecentLines);
        private readonly object _gate = new();

        // Keep the startup context and the recent failure within the original storage budget.
        // Only stdout carries the target protocol. Closing the diagnostic
        // stream while the producer is still alive must not retire its owner.
        internal void AddStandardError(string? line)
        {
            if (line is not null) Add(Bound("stderr " + line));
        }
        internal void Add(string line)
        {
            lock (_gate)
            {
                if (_startup.Count < StartupLines)
                {
                    _startup.Add(line);
                    return;
                }
                if (_recent.Count == RecentLines) _recent.Dequeue();
                _recent.Enqueue(line);
            }
        }

        internal string[] Snapshot()
        {
            lock (_gate) return [.. _startup, .. _recent];
        }

        internal static string Bound(string line) =>
            line.Length > MaxLineLength ? line[..MaxLineLength] : line;
    }

    /// <summary>
    /// Starts the host and waits until it reports libobs ready, it exits, or <paramref name="deadline"/> passes
    /// (the host is then killed). <paramref name="scratch"/> must not exist yet; it becomes the host's working directory.
    /// <paramref name="stockModule"/> asks for one stock module (see <see cref="ObsStockModuleGate"/>); null loads none.
    /// </summary>
    internal static (ObsHostProcess Host, ObsHostOutcome Outcome) Start(string hostPath, string runtime, string scratch, TimeSpan deadline,
        bool targetControl = false, string? stockModule = null, ObsTrialLaunch? trial = null, bool layoutProbe = false,
        IReadOnlyDictionary<string, string>? hostPins = null, bool bundledGame = false)
    {
        if (bundledGame && (trial is null || !targetControl || stockModule != ObsStockModuleGate.WinCapture ||
            !string.Equals(runtime, ObsStockModuleGate.BundledRuntime(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Invalid bundled OBS session.");
        if (trial is not null && !bundledGame) ObsStockModuleGate.RequirePrivateTrialAdmission();
        if (trial?.LimitHookFramerate == true && !bundledGame)
            throw new ArgumentException("Hook limiter experiment requires the bundled game route.");
        if (layoutProbe && (targetControl || stockModule != null || trial != null))
            throw new ArgumentException("The layout diagnostic cannot load a module or name a target.");
        if (!Path.IsPathFullyQualified(hostPath) || !Path.IsPathFullyQualified(runtime) || !Path.IsPathFullyQualified(scratch))
            throw new ArgumentException("The libobs host, runtime and scratch paths must be absolute.");
        if (Path.Exists(scratch)) throw new IOException("The libobs host working directory must be new.");
        if (hostPins != null && (stockModule != null || targetControl))
            throw new ArgumentException("Pinned host launch is limited to source-free initialization.");

        var info = new ProcessStartInfo(hostPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = scratch,
        };
        info.ArgumentList.Add("--runtime");
        info.ArgumentList.Add(runtime);
        info.ArgumentList.Add("--scratch");
        info.ArgumentList.Add(scratch);
        info.ArgumentList.Add("--start-timeout-ms");
        info.ArgumentList.Add(((int)Math.Clamp(deadline.TotalMilliseconds, 1, 600_000)).ToString());
        info.ArgumentList.Add("--target-control");
        info.ArgumentList.Add(targetControl ? "on" : "off");
        if (bundledGame) { info.ArgumentList.Add("--bundled-game"); info.ArgumentList.Add("on"); }
        if (layoutProbe)
        {
            info.ArgumentList.Add("--layout-probe");
            info.ArgumentList.Add("on");
        }
        // Opt-in only; the host verifies the module's pins and refuses it unless ObsStockModuleGate permits it.
        if (stockModule is not null)
        {
            info.ArgumentList.Add("--stock-module");
            info.ArgumentList.Add(stockModule);
        }

        if(trial is not null)
        {
            if(!targetControl || stockModule!="win-capture")throw new ArgumentException("Invalid private game trial.");
            info.ArgumentList.Add("--trial-width"); info.ArgumentList.Add(trial.Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
            info.ArgumentList.Add("--trial-height"); info.ArgumentList.Add(trial.Height.ToString(System.Globalization.CultureInfo.InvariantCulture));
            info.ArgumentList.Add("--trial-fps"); info.ArgumentList.Add(trial.Fps.ToString(System.Globalization.CultureInfo.InvariantCulture));
            info.ArgumentList.Add("--trial-event"); info.ArgumentList.Add(trial.EventName);
            if (bundledGame)
            {
                info.ArgumentList.Add("--trial-adapter");
                info.ArgumentList.Add(trial.Adapter.ToString(System.Globalization.CultureInfo.InvariantCulture));
                // Explicit stock setting, not a change to the requested output FPS.
                info.ArgumentList.Add("--trial-limit-framerate");
                info.ArgumentList.Add(trial.LimitHookFramerate ? "on" : "off");
                if (trial.Cursor)
                {
                    info.ArgumentList.Add("--trial-cursor");
                    info.ArgumentList.Add("on");
                }
            }
            foreach(string key in info.Environment.Keys.ToArray())
                if(key.StartsWith("ANTHROPIC_",StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("OPENAI_",StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("AZURE_OPENAI_",StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("GH_TOKEN",StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("GITHUB_TOKEN",StringComparison.OrdinalIgnoreCase))info.Environment.Remove(key);
            // OBS compatibility updates use only the host's private cache.
            // Use the local non-forwarding proxy for the embedded runtime.
            info.Environment["HTTP_PROXY"] = trial.Proxy;
            info.Environment["HTTPS_PROXY"] = trial.Proxy;
            info.Environment["ALL_PROXY"] = trial.Proxy;
            info.Environment["NO_PROXY"] = "";
        }
        var scope = new ExportProcessScope();
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var host = new ObsHostProcess(process, scope)
        {
            _trial = trial is not null,
            _owner = targetControl ? new ObsTargetOwner(ObsTargetLoop.MonotonicMs, trial is null ? 2000 : 18_000, trial is not null) : null
        };
        process.Exited += (_, _) => host._owner?.Close("exit");
        process.OutputDataReceived += (_, e) => host.OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => host._lines.AddStandardError(e.Data);
        try
        {
            if (hostPins != null)
            {
                host._pinnedPayload = new ObsNtPinnedPayload(hostPath, hostPins);
                info.FileName = host._pinnedPayload.Executable;
                // A pinned framework-dependent apphost must not load managed
                // startup hooks or host/runtime redirects from the parent.
                foreach (string key in info.Environment.Keys.ToArray())
                    if (key.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith("COR_", StringComparison.OrdinalIgnoreCase))
                        info.Environment.Remove(key);
            }
            Directory.CreateDirectory(scratch);
            process.Start();
            // The host verifies its payload and then waits for "start": nothing from libobs is loaded before it
            // belongs to the job.
            scope.Attach(process);
            host._processId = process.Id;
            host._createdFileTimeUtc = ObsHostMemoryReader.CreationFileTimeUtc(process.SafeHandle);
            if (host._pinnedPayload != null && (host._createdFileTimeUtc <= 0 ||
                !host._pinnedPayload.MatchesImage(process.SafeHandle)))
                throw new InvalidOperationException("Pinned OBS host image or creation stamp is unavailable.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch
        {
            host.Dispose();
            throw;
        }

        var timer = Stopwatch.StartNew();
        Task exited = process.WaitForExitAsync();
        if (Task.WaitAny([host._waiting.Task, exited], deadline) != 0)
            return (host, host.Finish(exited));
        // False only when the host exited between "waiting" and "start"; its exit code reports why.
        host.Send("start");
        TimeSpan left = deadline - timer.Elapsed;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        if (Task.WaitAny([host._ready.Task, exited], left) != 0)
            return (host, host.Finish(exited));
        return (host, ObsHostOutcome.Ready);
    }

    /// <summary>Asks the host to shut libobs down, waits <paramref name="cooperative"/>, then kills it. True when it stopped by itself.</summary>
    internal bool Stop(TimeSpan cooperative)
    {
        _owner?.Close("stop");
        lock (_input)
        {
            if (!_inputClosed && !_process.HasExited)
            {
                try
                {
                    _process.StandardInput.WriteLine("stop");
                    _process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // Already gone.
                }
            }
            _inputClosed = true;
        }
        if (_process.WaitForExit(cooperative))
        {
            _process.WaitForExit(); // Drains the redirected output.
            return true;
        }
        Kill();
        return false;
    }

    /// <summary>
    /// Opt-in: names one exact game window to a host started with target control. The owner admits it first in its
    /// own process (the host admits it again and keeps re-checking it); a refused target is never sent. The owner's
    /// eligibility decision stays the authority: this only carries a window it already chose, and never resolves one.
    /// Returns "pending" when the request was sent: that is local admission only, not host acceptance, which is
    /// <see cref="TargetState"/> <see cref="OwnerTargetState.Held"/> after the host's correlated reply (see
    /// <see cref="WaitTarget"/>). Otherwise the refusal reason ("busy", "closed", "discarded", a verdict, "exit").
    /// </summary>
    internal string SendTarget(in ObsGameTarget target, IWindowTargetProbe probe)
    {
        if (_owner is null) throw new InvalidOperationException("The libobs host was started without target control.");
        lock (_input)
        {
            // Requested and written under one lock, so sequence numbers reach the host in order.
            string? command = _owner.Request(target, probe, (uint)Environment.ProcessId, out string reason);
            if (command is null) return reason;
            if (SendLocked(command)) return reason;
            _owner.Close("exit");
            return "exit";
        }
    }

    /// <summary>Asks the host to discard the target it acknowledged. False when nothing is held or the host can't be told.</summary>
    internal bool ReleaseTarget()
    {
        if (_owner is null) return false;
        lock (_input)
        {
            if (_inputClosed || _process.HasExited) return false;
            if (_owner.Release() is not string command) return false;
            if (SendLocked(command)) return true;
            _owner.Close("exit");
            return false;
        }
    }

    /// <summary>Where the owner's request stands; only <see cref="OwnerTargetState.Held"/> means the host accepted it.</summary>
    internal OwnerTargetState TargetState => _owner?.State ?? OwnerTargetState.Closed;
    internal string TargetReason => _owner?.Reason ?? "none";

    /// <summary>Waits for the host's reply to a request or release; an overdue or protocol-violating reply kills the host.</summary>
    internal OwnerTargetState WaitTarget(TimeSpan wait)
    {
        if (_owner is null) return OwnerTargetState.Closed;
        OwnerTargetState state = _owner.WaitSettled(wait);
        if (state == OwnerTargetState.Faulted) KillNow();
        return state;
    }

    private bool Send(string line)
    {
        lock (_input) return SendLocked(line);
    }

    private bool SendLocked(string line)
    {
        if (_inputClosed || _process.HasExited) return false;
        try
        {
            _process.StandardInput.WriteLine(line);
            _process.StandardInput.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner?.Close("disposed");
        try { Kill(); }
        finally
        {
            _scope.Dispose();
            lock (_sampleGate)
            {
                _handleReleased = true;
                _process.Dispose();
            }
            _pinnedPayload?.Dispose();
        }
    }

    private ObsHostOutcome Finish(Task exited)
    {
        if (exited.IsCompleted)
        {
            _process.WaitForExit();
            return ObsHostOutcome.Exited;
        }
        Kill();
        return ObsHostOutcome.TimedOut;
    }

    private void Kill()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
            // Never started or already reaped.
        }
    }

    /// <summary>Kills without waiting: safe from the output callback, where waiting for exit would block the drain.</summary>
    private void KillNow()
    {
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Never started or already reaped.
        }
    }

    private void OnLine(string? line)
    {
        if (line is null)
        {
            _owner?.Close("exit");
            return;
        }
        line = DiagnosticLines.Bound(line);
        _lines.Add(line);
        const string intervalPrefix = Prefix + "game-hook-interval-ns ";
        if (line.StartsWith(intervalPrefix, StringComparison.Ordinal))
        {
            // Diagnostic receipt only. Missing/malformed values never admit a
            // source or turn a failed capture into success.
            if (_trial && _owner?.State == OwnerTargetState.Pending &&
                ParseHookFrameInterval(line[intervalPrefix.Length..]) is long ns)
                Interlocked.CompareExchange(ref _hookFrameIntervalNs, ns, 0);
            return;
        }
        if(line.StartsWith(Prefix+"texture-handle ",StringComparison.Ordinal))
        {
            if(!_trial || _owner?.State!=OwnerTargetState.Pending || _textureHandle!=0 ||
                !uint.TryParse(line.AsSpan((Prefix+"texture-handle ").Length),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out uint handle) || handle is 0 or uint.MaxValue)
            { _owner?.Close("invalid-texture"); KillNow(); }
            else _textureHandle=handle;
            return;
        }
        if (_owner is not null && line.StartsWith(Prefix + "target-", StringComparison.Ordinal))
        {
            if(_trial && line.StartsWith(Prefix+"target-held ",StringComparison.Ordinal) && _textureHandle==0)
            { _owner.Close("missing-texture"); KillNow(); }
            else if (!_owner.OnReply(line[Prefix.Length..])) KillNow(); // A protocol violation ends the host.
        }
        else if (line == FormattableString.Invariant($"{Prefix}waiting pid={_processId}")) _waiting.TrySetResult();
        else if (line.StartsWith(Prefix + "ready", StringComparison.Ordinal)) _ready.TrySetResult();
    }
}
