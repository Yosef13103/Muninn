using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace QuickClip.Recording.Obs;

internal sealed record ObsTrialLaunch(uint Width,uint Height,uint Fps,string EventName,string Proxy);

// Explicitly enabled isolated development shortcut only. The normal app never
// loads the stock module. Test builds retain the native recorder/audio/replay
// and use the private host solely to supply the authorized game's GPU frames.
internal sealed class ObsTrialSession : IDisposable
{
    private readonly EventWaitHandle _revoked;
    private readonly LocalRefusingProxy _proxy;
    private readonly List<FileStream> _sharedLocks = [];
    private ObsHostProcess? _host;
    private IDisposable? _memory;
    private bool _disposed;
    internal WindowOwner Owner { get; }
    internal ObsGameTarget Target { get; }
    internal string EventName { get; }
    internal uint TextureHandle => _host?.TextureHandle ?? 0;
    internal uint HostPid => (uint)(_host?.ProcessId ?? 0);

    // An explicit request and permission are distinct. A request on a default
    // profile must be refused, not silently reinterpreted as display capture.
    internal static bool Requested => IsRequested(AppProfile.IsPersonal,
        Environment.GetEnvironmentVariable("QUICKCLIP_OBS_TRIAL"));
    internal static bool IsRequested(bool personal, string? value) => personal && value == "1";
    internal static bool Enabled => Requested && !AppProfile.UsesDefaultDataRoot;

    private ObsTrialSession(WindowOwner owner, ObsGameTarget target)
    {
        Owner=owner;
        Target=target;
        EventName=@"Local\QuickClipObsRevoke-"+Guid.NewGuid().ToString("N");
        _revoked=new EventWaitHandle(false,EventResetMode.ManualReset,EventName,out bool created);
        if(!created){_revoked.Dispose();throw new IOException("OBS trial event collision.");}
        try { _proxy=new LocalRefusingProxy(); }
        catch { _revoked.Dispose(); throw; }
    }

    internal static ObsTrialSession Start(WindowOwner owner,int width,int height,int fps)
    {
        if(!Enabled)throw new InvalidOperationException("OBS trial not enabled for this profile.");
        ObsStockModuleGate.RequirePrivateTrialAdmission();
        string payload=Path.Combine(AppContext.BaseDirectory,"obs-trial");
        return StartForTarget(owner,width,height,fps,Path.Combine(payload,"host","QuickClip.ObsHost.exe"),Path.Combine(payload,"runtime"));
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
            var launch=new ObsTrialLaunch(checked((uint)width),checked((uint)height),checked((uint)fps),session.EventName,session._proxy.Address);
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
            finally { _revoked.Set(); }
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
                    try { _proxy.Dispose(); }
                    finally { _revoked.Dispose(); }
                }
            }
        }
    }

    private sealed class LocalRefusingProxy : IDisposable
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
