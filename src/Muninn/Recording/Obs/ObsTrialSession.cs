using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Muninn.Recording.Obs;

internal sealed record ObsTrialLaunch(uint Width, uint Height, uint Fps, string EventName, string Proxy,
    uint Adapter = 0, bool Cursor = false, bool LimitHookFramerate = false);
internal sealed class ObsGameUnavailableException(string message, Exception? inner = null) : IOException(message, inner);

// The private host supplies GPU frames. The native recorder owns audio, encoding and replay.
internal sealed class ObsTrialSession : IDisposable
{
    private readonly EventWaitHandle _revoked;
    private readonly LocalRefusingProxy? _proxy;
    internal bool Current => !_revoked.WaitOne(0) && _host is { TargetState: OwnerTargetState.Held, HasExited: false };
    // Sample on the owner thread before Revoke/Dispose. Neither a diagnostic
    // line nor the absence of one participates in authorization.
    internal string LeaseDiagnostics
    {
        get
        {
            if (_disposed || _host is not { } host) return "unavailable";
            var exit = host.ExitCode is int code ? $"0x{code:X8}" : "running";
            return $"owner={host.TargetState} reason={host.TargetReason} revoked={_revoked.WaitOne(0)} " +
                $"host={exit} failure={ReadLeaseFailure(host.Lines)}";
        }
    }

    internal static ObsLeaseFailure ReadLeaseFailure(IEnumerable<string> lines)
    {
        const string prefix = ObsHostProcess.Prefix + "game-lease-lost ";
        foreach (string line in lines)
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var value = line.AsSpan(prefix.Length);
            if (Enum.TryParse<ObsLeaseFailure>(value, out var failure) && failure != ObsLeaseFailure.None &&
                Enum.IsDefined(failure) && value.SequenceEqual(failure.ToString())) return failure;
        }
        return ObsLeaseFailure.None;
    }
    private readonly List<FileStream> _sharedLocks = [];
    private ObsHostProcess? _host;
    private IDisposable? _memory;
    private string? _scratchRoot;
    private bool _disposed;
    internal WindowOwner Owner { get; }
    internal ObsGameTarget Target { get; }
    internal string EventName { get; }
    internal uint TextureHandle => _host?.TextureHandle ?? 0;
    // First verified real frame's stock hook configuration; not observed FPS.
    internal long? HookFrameIntervalNs => _host?.HookFrameIntervalNs;
    // Diagnostic receipts only, including after cooperative host shutdown.
    internal string[] ProducerPacingLines => _host?.Lines.Where(IsProducerPacingLine).Distinct().Take(2).ToArray() ?? [];

    // These receipts are optional numeric observations, never admission or
    // arbitrary host output. Reject unknown fields, paths and partial lines.
    internal static bool IsProducerPacingLine(string line)
    {
        const string prefix = ObsHostProcess.Prefix + "game-producer-pacing ";
        if (line.Length > 400 || !line.StartsWith(prefix,StringComparison.Ordinal)) return false;
        var fields = line[prefix.Length..].Split(' ');
        string[] keys = fields[0] switch
        {
            "counts" => ["callbacks","admissions","holds","slot-unavailable","initial-unavailable","real","placeholder","failed-publication",
                "interrupted","hook-pending","surface-refused","unhooks","rehooks"],
            "timing" => ["frequency","elapsed","callback-total","callback-max","admission-total","admission-max","hold-total","hold-max"],
            _ => [],
        };
        if (keys.Length == 0 || fields.Length != keys.Length+1) return false;
        for(int i=0;i<keys.Length;i++)
        {
            string key=keys[i]+"=";
            if (!fields[i+1].StartsWith(key,StringComparison.Ordinal) ||
                !long.TryParse(fields[i+1].AsSpan(key.Length),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out long n) ||
                n<0 || (key=="frequency=" && n==0)) return false;
        }
        return true;
    }
    internal SafeProcessHandle HostProcess => _host!.ProcessHandle;
    internal ulong HostCreated => (ulong)_host!.CreatedFileTimeUtc;
    internal SafeWaitHandle Revocation => _revoked.SafeWaitHandle;

    // The old launcher flag still selects the OBS-only method. The separate
    // private diagnostic entry point retains its isolated-profile check.
    internal static bool Requested => IsRequested(AppProfile.IsPersonal,
        Environment.GetEnvironmentVariable("MUNINN_OBS_TRIAL"));
    internal static bool IsRequested(bool personal, string? value) => personal && value == "1";
    internal static bool Enabled => Requested && !AppProfile.UsesDefaultDataRoot;

    private ObsTrialSession(WindowOwner owner, ObsGameTarget target)
    {
        Owner=owner;
        Target=target;
        EventName=ObsStockModuleGate.RevokePrefix+Guid.NewGuid().ToString("N");
        _revoked=new EventWaitHandle(false,EventResetMode.ManualReset,EventName,out bool created);
        if(!created){_revoked.Dispose();throw new IOException("OBS trial event collision.");}
        try { _proxy = new LocalRefusingProxy(); }
        catch { _revoked.Dispose(); throw; }
    }

    internal static ObsTrialSession Start(WindowOwner owner,int width,int height,int fps)
    {
        if(!Enabled)throw new InvalidOperationException("OBS trial not enabled for this profile.");
        ObsStockModuleGate.RequirePrivateTrialAdmission();
        string payload=Path.Combine(AppContext.BaseDirectory,"obs-trial");
        return StartForTarget(owner,width,height,fps,Path.Combine(payload,"host","Muninn.ObsHost.exe"),Path.Combine(payload,"runtime"));
    }

    // Test-only caller uses an exact owned generated window. Production caller
    // must come from Recorder's existing explicit eligibility/display policy.
    internal static ObsTrialSession StartForTarget(WindowOwner owner,int width,int height,int fps,string hostPath,string runtime)
    {
        ObsStockModuleGate.RequirePrivateTrialAdmission();
        if(!AppProfile.IsPersonal || AppProfile.UsesDefaultDataRoot)
            throw new InvalidOperationException("OBS trial requires isolated Personal profile.");
        var probe=Win32TargetProbe.Instance;
        var target=ObsTargetAdmission.Describe(owner.Handle.ToInt64(),probe);
        if(target is not { } t || t.Pid!=owner.ProcessId || t.Window.ThreadId!=owner.ThreadId || t.ProcessCreated!=owner.Started)
            throw new InvalidOperationException("The game window is no longer authorized.");
        var session=new ObsTrialSession(owner,t);
        try
        {
            // The private runtime deliberately lacks installer-relative data.
            // Lock existing shared files against replacement as defense in depth.
            var shared=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"obs-studio-hook");
            if(Directory.Exists(shared))
            {
                if((File.GetAttributes(shared)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Unverified shared OBS hook directory.");
                foreach(var file in Directory.EnumerateFiles(shared))
                    session._sharedLocks.Add(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read));
            }
            var scratch=Path.Combine(AppProfile.TempDirectory,"obs-trial-"+Guid.NewGuid().ToString("N"),"host","cwd");
            var launch=new ObsTrialLaunch(checked((uint)width),checked((uint)height),checked((uint)fps),session.EventName,session._proxy!.Address);
            var (host,outcome)=ObsHostProcess.Start(hostPath,runtime,scratch,TimeSpan.FromSeconds(20),
                targetControl:true,stockModule:"win-capture",trial:launch);
            session._host=host;
            if(outcome!=ObsHostOutcome.Ready)
                throw new InvalidOperationException("Private OBS host unavailable: "+string.Join(" | ",host.Lines.TakeLast(3)));
            if(host.SendTarget(t,probe)!="pending" || host.WaitTarget(TimeSpan.FromSeconds(6))!=OwnerTargetState.Held ||
                session.TextureHandle==0 || session.TextureHandle==uint.MaxValue || session._revoked.WaitOne(0))
                throw new InvalidOperationException("Private OBS game target unavailable: "+string.Join(" | ",host.Lines.TakeLast(3)));
            // Opt-in development sampler only reads this registration; registering polls nothing.
            session._memory=ObsHostMemoryDiagnostics.Register(host);
            return session;
        }
        catch { session.Dispose(); throw; }
    }

    internal static ObsTrialSession StartBundled(WindowOwner owner, ObsGameTarget target, Func<bool> current,
        int width, int height, int fps, int adapter, bool cursor, bool limitHookFramerate = false)
    {
        if (!AppProfile.IsPersonal || !current() ||
            target.Pid != owner.ProcessId || target.Hwnd != owner.Handle.ToInt64() ||
            target.ProcessCreated != owner.Started || target.Window.ThreadId != owner.ThreadId)
            throw new InvalidOperationException("Bundled OBS game authorization is unavailable.");
        string hostPath = Path.Combine(AppContext.BaseDirectory, "obs-trial", "host", "Muninn.ObsHost.exe");
        if (!File.Exists(hostPath))
            throw new ObsGameUnavailableException("The bundled OBS recording host is missing.");
        var session = new ObsTrialSession(owner, target);
        try
        {
            string root = Path.GetFullPath(Path.Combine(AppProfile.TempDirectory, "obs-init-" + Guid.NewGuid().ToString("N")));
            if (Path.Exists(root)) throw new IOException("OBS scratch directory collision.");
            string scratch = Path.Combine(root, "host", "cwd");
            session._scratchRoot = root;
            var launch = new ObsTrialLaunch(checked((uint)width), checked((uint)height), checked((uint)fps),
                session.EventName, session._proxy!.Address, checked((uint)adapter), cursor, limitHookFramerate);
            var (host, outcome) = ObsHostProcess.Start(hostPath, ObsStockModuleGate.BundledRuntime(AppContext.BaseDirectory), scratch,
                TimeSpan.FromSeconds(25), targetControl: true, stockModule: ObsStockModuleGate.WinCapture,
                trial: launch, bundledGame: true);
            session._host = host;
            if (outcome != ObsHostOutcome.Ready || host.CreatedFileTimeUtc <= 0)
                throw new IOException("Bundled OBS could not initialize. " +
                    (host.Lines.LastOrDefault(line => line.StartsWith(ObsHostProcess.Prefix + "failed ", StringComparison.Ordinal)) ?? ""));
            if (!current())
                throw new InvalidOperationException("OBS game authorization changed during startup.");
            string request = host.SendTarget(target, Win32TargetProbe.Instance);
            if (request != "pending" ||
                host.WaitTarget(TimeSpan.FromSeconds(18)) != OwnerTargetState.Held || !session.Current)
            {
                var lines = host.Lines;
                if (lines.Contains(ObsHostProcess.Prefix + "game-hook-busy"))
                    throw new IOException("Another OBS capture may be using this game. Muninn will wait for the hook to be released.");
                string reason = lines.Contains(ObsHostProcess.Prefix + "game-frame-refused")
                    ? "OBS could not verify a GPU frame from the authorized game window."
                    : "OBS did not receive a GPU frame from the authorized game window.";
                // Only accept fixed codes, never arbitrary subprocess text.
                string protocol = request != "pending" ? request : host.TargetReason;
                if (protocol is "none" or "pending" or "held" or "discarded" or "unwatched" or "ambiguous" or "forbidden" or "process-gone" or "process-reused" or "no-window" or "window-moved" or "window-reused" or "source-unavailable" or "busy" or "closed" or "exit" or "timeout" or "uncorrelated" or "unsolicited" or "unexpected" or "invalid-texture" or "missing-texture" or "window-destroyed" or "source-invalid")
                    reason += " (Target protocol: " + protocol + ".)";
                const string stagePrefix = ObsHostProcess.Prefix + "game-frame-stage ";
                var stage = lines.LastOrDefault(line => line.StartsWith(stagePrefix, StringComparison.Ordinal))?[stagePrefix.Length..];
                if (stage is "selector-refused" or "no-callback" or "admission-lost" or "minimized" or
                    "source-size-zero" or "main-texture-missing" or "wrong-canvas" or "copy-failed" or "published" or "hook-unproven")
                    reason += " (Capture stage: " + stage + ".)";
                const string hookPrefix = ObsHostProcess.Prefix + "game-hook-stage ";
                var hookStages = lines.Where(line => line.StartsWith(hookPrefix, StringComparison.Ordinal))
                    .Select(line => line[hookPrefix.Length..])
                    .Where(code => code is "attempt" or "unexpected-fullscreen-attempt" or "helper-missing" or "hook-file-missing" or "keepalive-failed" or "hook-not-loaded" or "hook-info-missing" or "hook-info-map-failed" or "shared-texture-unavailable" or "pipe-failed" or "hook-attach-failed" or "helper-start-failed" or "target-refused" or "helper-failed" or "capture-start" or "capture-initializing" or "hook-version-mismatch" or "memory-capture" or "shared-texture" or "capture-data-failed" or "shared-handle-failed" or "capture-stopped" or "existing-hook" or "direct-hook" or "helper-hook" or "texture-mutex-failed" or "offset-helper-start-failed" or "offset-helper-read-failed" or "offset-parse-failed")
                    .Distinct().Take(29).ToArray();
                if (hookStages.Length != 0) reason += " (Hook stages: " + string.Join(", ", hookStages) + ".)";
                reason += HookAcquisitionSuffix(lines);
                foreach (string receipt in session.ProducerPacingLines) reason += " (" + receipt[ObsHostProcess.Prefix.Length..] + ")";
                var studio = Process.GetProcessesByName("obs64");
                foreach (var process in studio) process.Dispose();
                if (studio.Length > 0) reason += " OBS Studio is running. A game-hook conflict is possible.";
                throw new IOException(reason);
            }
            if (!current())
                throw new InvalidOperationException("OBS game authorization changed before the GPU texture could be used.");
            session._memory = ObsHostMemoryDiagnostics.Register(host);
            return session;
        }
        catch (Exception ex)
        {
            session.Dispose();
            if (ex is IOException or UnauthorizedAccessException or SocketException)
                throw new ObsGameUnavailableException(ex.Message, ex);
            throw;
        }
    }

    // Host acquisition diagnostics emitted once after a startup refusal. Only
    // exact fixed codes are echoed; anything else from the subprocess is dropped.
    private static readonly string[] HookPipeCodes =
    [
        "dll-loaded", "hooked-dxgi", "hooked-d3d12", "hooked-d3d9", "hooked-gl", "hooked-vulkan", "hooked-other",
        "swap-d3d10", "swap-d3d11", "swap-d3d12", "swap-other", "shtex-ok", "shmem-ok", "hook-error",
    ];

    internal static string HookAcquisitionSuffix(IReadOnlyList<string> lines)
    {
        string suffix = "";
        const string offsetsPrefix = ObsHostProcess.Prefix + "game-hook-offsets ";
        var offsets = lines.LastOrDefault(line => line.StartsWith(offsetsPrefix, StringComparison.Ordinal))?[offsetsPrefix.Length..];
        if (offsets is "unavailable" or "dxgi=set d3d9=set" or "dxgi=set d3d9=zero" or "dxgi=zero d3d9=set" or "dxgi=zero d3d9=zero")
            suffix += " (Hook offsets: " + offsets + ".)";
        const string pipePrefix = ObsHostProcess.Prefix + "game-hook-pipe ";
        var pipe = lines.LastOrDefault(line => line.StartsWith(pipePrefix, StringComparison.Ordinal))?[pipePrefix.Length..];
        if (pipe is "none" || (pipe is { Length: > 0 } && pipe.Split(',') is var codes &&
            codes.Length <= HookPipeCodes.Length && codes.Distinct(StringComparer.Ordinal).Count() == codes.Length &&
            codes.All(code => HookPipeCodes.Contains(code, StringComparer.Ordinal))))
            suffix += " (Hook pipe: " + pipe + ".)";
        return suffix;
    }

    internal void Revoke() => _revoked.Set();

    // Release order for a session the recorder did not adopt (or must drop):
    // signal revocation, stop native consumption of the shared texture, then
    // release the host. The host is always released, even if stopping fails.
    internal static void ReleaseOrdered(Action revoke, Action stopNative, Action dispose)
    {
        try { try { revoke(); } finally { stopNative(); } }
        finally { dispose(); }
    }

    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;
        try
        {
            try { _memory?.Dispose(); } // End diagnostics before releasing the host.
            finally { Revoke(); }
        }
        finally
        {
            try
            {
                if(_host is { } host)
                {
                    try { host.Stop(TimeSpan.FromSeconds(3)); }
                    finally { host.Dispose(); }
                }
            }
            finally
            {
                try { foreach(var stream in _sharedLocks)stream.Dispose(); }
                finally
                {
                    try { _proxy?.Dispose(); }
                    finally
                    {
                        _revoked.Dispose();
                        if (_scratchRoot != null)
                        {
                            // The fresh host scratch is disposable after all resources have stopped.
                            string cwd = Path.Combine(_scratchRoot, "host", "cwd");
                            TryDeleteScratch(cwd);
                        }
                    }
                }
            }
        }
    }

    private void TryDeleteScratch(string cwd)
    {
        try
        {
            if (!Directory.Exists(cwd)) return;
            string parent = Path.GetDirectoryName(cwd)!;
            string root = Path.GetDirectoryName(parent)!;
            if (root != _scratchRoot) return;
            for (DirectoryInfo? directory = new(cwd); directory != null; directory = directory.Parent)
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return;
            Directory.Delete(cwd, recursive: true);
            File.Delete(Path.Combine(root, "data"));
            Directory.Delete(parent);
            Directory.Delete(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal sealed class LocalRefusingProxy : IDisposable
    {
        private readonly TcpListener _listener=new(IPAddress.Loopback,0);
        private readonly CancellationTokenSource _stop=new();
        private readonly Task _worker;
        internal string Address { get; }
        internal LocalRefusingProxy()
        {
            _listener.Start(4);
            Address="http://127.0.0.1:"+((IPEndPoint)_listener.LocalEndpoint).Port;
            _worker=Task.Run(Run);
        }
        private async Task Run()
        {
            byte[] refusal=Encoding.ASCII.GetBytes("HTTP/1.1 502 Offline trial\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try
            {
                while(!_stop.IsCancellationRequested)
                {
                    using var client=await _listener.AcceptTcpClientAsync(_stop.Token);
                    try { await client.GetStream().WriteAsync(refusal,_stop.Token); }
                    catch(IOException) { }
                }
            }
            catch(OperationCanceledException) { }
            catch(SocketException) when(_stop.IsCancellationRequested) { }
        }
        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try { _worker.GetAwaiter().GetResult(); }
            finally { _stop.Dispose(); }
        }
    }
}
