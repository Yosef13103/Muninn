using System.Diagnostics;
using System.Security.Principal;
using QuickClip.Recording.Obs;

namespace QuickClip.ObsHost;

// Explicit desktop-trial mode only. The ordinary stock-module gate remains
// unchanged. Matches the verified private OBS32.2.2 layout: no installer data
// at ../../data/obs-plugins, no elevation, private pinned payload and fresh cwd.
internal sealed class ObsPrivateGameTrial : IDisposable
{
    private readonly EventWaitHandle _revoked;
    internal uint Width { get; }
    internal uint Height { get; }
    internal uint Fps { get; }

    internal ObsPrivateGameTrial(uint width, uint height, uint fps, string eventName)
    {
        (Width, Height, Fps) = (width, height, fps);
        _revoked = EventWaitHandle.OpenExisting(eventName);
        if (_revoked.WaitOne(0)) throw new InvalidOperationException("Trial revoked");
    }

    // Layout preflight only: never a waiver of the shared stock-module gate
    // or proof that an owned target is isolated.
    internal static bool Allowed(string runtime, string scratch, bool targetControl,
        uint width, uint height, uint fps, string? eventName)
    {
        if (!targetControl || width is < 16 or > 8192 || height is < 16 or > 4320 ||
            (width & 7) != 0 || (height & 1) != 0 || (ulong)width * height > 35_389_440 ||
            fps is < 10 or > 240 || eventName is null ||
            !eventName.StartsWith(@"Local\QuickClipObsRevoke-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(eventName[25..], "N", out _)) return false;
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
        var parent = Directory.GetParent(scratch);
        var root = parent?.Parent;
        if (parent is null || root is null || parent.Name != "host" || Path.GetFileName(scratch) != "cwd" ||
            !root.Name.StartsWith("obs-trial-",StringComparison.Ordinal) ||
            !Guid.TryParseExact(root.Name[10..],"N",out _)) return false;
        try
        {
            if (new[] {root.FullName,parent.FullName,scratch,runtime}.Any(
                path => (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)) return false;
            if (Directory.EnumerateFileSystemEntries(root.FullName).Any(path =>
                string.Equals(Path.GetFileName(path),"data",StringComparison.OrdinalIgnoreCase))) return false;
            if (Directory.EnumerateFileSystemEntries(scratch).Any()) return false;
            // A private non-forwarding loopback proxy is supplied by the parent.
            if (!Uri.TryCreate(Environment.GetEnvironmentVariable("HTTPS_PROXY"),UriKind.Absolute,out var proxy) ||
                proxy.Scheme!="http" || proxy.Host!="127.0.0.1" || proxy.Port<=0 ||
                Environment.GetEnvironmentVariable("HTTP_PROXY")!=proxy.AbsoluteUri.TrimEnd('/') ||
                Environment.GetEnvironmentVariable("ALL_PROXY")!=proxy.AbsoluteUri.TrimEnd('/') ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_PROXY"))) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal IObsTargetCapture? Capture(IntPtr obs, ObsGameTarget target, Func<bool> admitted, Action<uint> emitHandle)
    {
        if (_revoked.WaitOne(0) || !admitted()) return null;
        var selector = ObsExactSelector.TryCreate(target);
        if (selector is null) return null;
        // This is a single-target trial, never an automatic capture-any fallback.
        bool Current() => !_revoked.WaitOne(0) && admitted() && selector.IsCurrent();
        ObsGameScene? scene = null;
        ObsSharedFrame? texture = null;
        try
        {
            scene = ObsGameScene.Start(obs,selector.Value,Width,Height,Current);
            texture = new ObsSharedFrame(obs,scene,Width,Height,(IntPtr)target.Hwnd);
            if (!Current() || !texture.IsValid) return null;
            var lease = new Lease(scene,texture,_revoked);
            emitHandle(texture.Handle);
            scene = null; texture = null;
            return lease;
        }
        finally
        {
            if (scene is not null || texture is not null)
            {
                _revoked.Set();
                try { texture?.Dispose(); }
                finally { scene?.Dispose(); }
            }
        }
    }

    private sealed class Lease(ObsGameScene scene,ObsSharedFrame texture,EventWaitHandle revoked): IObsTargetCapture
    {
        private bool _disposed;
        public bool IsValid => !_disposed && texture.IsValid && scene.IsValid && !revoked.WaitOne(0);
        public void Dispose()
        {
            if (_disposed) return;
            _disposed=true;
            // Signal native consumer before detaching or freeing any GPU resource.
            revoked.Set();
            try { texture.Dispose(); }
            finally { scene.Dispose(); }
        }
    }

    public void Dispose() { _revoked.Set(); _revoked.Dispose(); }
}
