using System.Diagnostics;
using System.Security.Principal;
using QuickClip.Recording.Obs;

namespace QuickClip.ObsHost;

// One game source and a revocation event shared with its native consumer.
internal sealed class ObsPrivateGameTrial : IDisposable
{
    private readonly EventWaitHandle _revoked;
    internal uint Width { get; }
    internal uint Height { get; }
    internal uint Fps { get; }
    internal uint Adapter { get; }
    private readonly bool _cursor, _limitHookFramerate;

    internal ObsPrivateGameTrial(uint width, uint height, uint fps, string eventName, uint adapter, bool cursor, bool limitHookFramerate)
    {
        (Width, Height, Fps) = (width, height, fps);
        (Adapter, _cursor, _limitHookFramerate) = (adapter, cursor, limitHookFramerate);
        _revoked = EventWaitHandle.OpenExisting(eventName);
        if (_revoked.WaitOne(0)) throw new InvalidOperationException("Trial revoked");
    }

    // Layout preflight only: never a waiver of the shared stock-module gate
    // or proof that an owned target is isolated.
    internal static bool ValidTargetScope(bool targetControl, uint width, uint height, uint fps, string? eventName)
    {
        if (!targetControl || width is < 16 or > 8192 || height is < 16 or > 4320 ||
            (width & 7) != 0 || (height & 1) != 0 || (ulong)width * height > 35_389_440 ||
            fps is < 10 or > 240 || eventName is null ||
            !eventName.StartsWith(@"Local\QuickClipObsRevoke-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(eventName[25..], "N", out _)) return false;
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
        return true;
    }

    internal static bool Allowed(string runtime, string scratch, bool targetControl,
        uint width, uint height, uint fps, string? eventName)
    {
        if (!ValidTargetScope(targetControl, width, height, fps, eventName)) return false;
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

    internal IObsTargetCapture? Capture(IntPtr obs, ObsGameTarget target, Func<bool> admitted,
        Action<uint> emitHandle, Action<string> emit) => CaptureCore(obs, target, admitted, emitHandle, null, emit);

    // Only a separately admitted contained host may supply this publisher.
    // This method does not waive the stock-module gate or initialize a module.
    internal IObsTargetCapture? CaptureNt(IntPtr obs, ObsGameTarget target, Func<bool> admitted, ObsSceneNtPublisher publisher) =>
        CaptureCore(obs, target, admitted, null, publisher, null);

    private IObsTargetCapture? CaptureCore(IntPtr obs, ObsGameTarget target, Func<bool> admitted,
        Action<uint>? emitHandle, ObsSceneNtPublisher? publisher, Action<string>? emit)
    {
        if (_revoked.WaitOne(0) || !admitted()) return null;
        var selector = ObsExactSelector.TryCreate(target);
        if (selector is null) { emit?.Invoke("game-frame-stage selector-refused"); return null; }
        ObsHookTarget? hook = new(target);
        // This is a single-target trial, never an automatic capture-any fallback.
        bool Current() => !_revoked.WaitOne(0) && admitted() && selector.IsCurrent();
        bool HookFree()
        {
            if (hook!.IsFree()) return true;
            emit?.Invoke("game-hook-busy");
            return false;
        }
        ObsGameScene? scene = null;
        ObsSharedFrame? texture = null;
        try
        {
            if (!HookFree()) return null;
            scene = ObsGameScene.Start(obs, selector.Value, Width, Height, Current, HookFree, _cursor, _limitHookFramerate);
            emit?.Invoke($"game-hook-limiter {(_limitHookFramerate ? "on" : "off")} output-fps={Fps}");
            texture = new ObsSharedFrame(obs, scene, Width, Height, (IntPtr)target.Hwnd, publisher,
                publisher == null ? hook : null, _revoked,
                publisher is null && Environment.GetEnvironmentVariable("MUNINN_OBS_PACING_DIAGNOSTICS") == "1" ? emit : null);
            if (emitHandle != null && !texture.WaitForGameFrame(TimeSpan.FromSeconds(12)))
            {
                emit?.Invoke("game-frame-stage " + texture.StartupStageCode);
                emit?.Invoke(texture.IsValid ? "game-frame-timeout" : "game-frame-refused");
                return null;
            }
            if (!Current() || !texture.IsValid) return null;
            var lease = new Lease(scene, texture, _revoked, hook);
            if (emitHandle is not null)
                emit?.Invoke("game-hook-interval-ns " + (texture.ObservedHookFrameIntervalNs?.ToString(
                    System.Globalization.CultureInfo.InvariantCulture) ?? "unavailable"));
            emitHandle?.Invoke(texture.Handle);
            scene = null; texture = null; hook = null;
            return lease;
        }
        finally
        {
            if (scene is not null || texture is not null) _revoked.Set();
            try { texture?.Dispose(); }
            finally
            {
                try { scene?.Dispose(); }
                finally { hook?.Dispose(); }
            }
        }
    }

    private sealed class Lease(ObsGameScene scene, ObsSharedFrame texture, EventWaitHandle revoked, ObsHookTarget hook) : IObsTargetCapture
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
            finally
            {
                try { scene.Dispose(); }
                finally { hook.Dispose(); }
            }
        }
    }

    public void Dispose() { _revoked.Set(); _revoked.Dispose(); }
}
