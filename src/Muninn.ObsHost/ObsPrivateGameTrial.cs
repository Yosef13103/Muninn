using System.Diagnostics;
using System.Security.Principal;
using Muninn.Recording.Obs;

namespace Muninn.ObsHost;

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
            fps is < 10 or > 240 || !ObsStockModuleGate.ValidRevokeEvent(eventName)) return false;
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
        // Full selector + lifetime: admission, scene attach, first frame and the
        // 250 ms control poll (Lease.IsValid). Never per render callback.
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
            // Hook epoch for the KMT publisher: the target's map ID before the scene
            // is attached is the baseline the first real frame must advance from.
            ObsHookEpoch? epoch = publisher is null ? new ObsHookEpoch(hook.PeekMap()) : null;
            scene = ObsGameScene.Start(obs, selector.Value, Width, Height, Current, HookFree, _cursor, _limitHookFramerate,
                epoch is null ? null : new ObsHookSignals(epoch, hook));
            emit?.Invoke($"game-hook-limiter {(_limitHookFramerate ? "on" : "off")} output-fps={Fps}");
            texture = new ObsSharedFrame(obs, scene, Width, Height, (IntPtr)target.Hwnd, publisher,
                publisher == null ? hook : null, _revoked,
                publisher is null && Environment.GetEnvironmentVariable("MUNINN_OBS_PACING_DIAGNOSTICS") == "1" ? emit : null,
                epoch);
            if (emitHandle != null && !texture.WaitForGameFrame(TimeSpan.FromSeconds(12)))
            {
                emit?.Invoke("game-frame-stage " + texture.StartupStageCode);
                // One read-only acquisition diagnostic after the refusal: did OBS
                // hand the hook the DXGI/D3D9 vtable offsets (GL needs none)?
                emit?.Invoke("game-hook-offsets " + hook.ReadOffsetPresence().Code);
                emit?.Invoke("game-hook-pipe " + Program.GameHookPipeSummary());
                emit?.Invoke(texture.IsValid ? "game-frame-timeout" : "game-frame-refused");
                return null;
            }
            if (!Current() || !texture.IsValid) return null;
            var lease = new Lease(scene, texture, _revoked, hook, selector, emit);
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

    private sealed class Lease(ObsGameScene scene, ObsSharedFrame texture, EventWaitHandle revoked, ObsHookTarget hook,
        ObsExactSelector selector, Action<string>? emit) : IObsTargetCapture
    {
        private bool _disposed;
        private ObsLeaseFailure _failure;
        // Control thread, 250 ms: exact selector/collision/lifetime (scene.IsValid),
        // then any pending re-hook proof, which relies on that selector result.
        public bool IsValid
        {
            get
            {
                if (_disposed || _failure != ObsLeaseFailure.None) return false;
                if (!texture.IsValid) _failure = ObsLeaseFailure.Publication;
                else if (!scene.IsValid)
                    _failure = revoked.WaitOne(0) ? ObsLeaseFailure.Revoked :
                        selector.Failure == ObsLeaseFailure.None ? ObsLeaseFailure.Admission : selector.Failure;
                else if (revoked.WaitOne(0)) _failure = ObsLeaseFailure.Revoked;
                else if (!texture.HookCurrent()) _failure = ObsLeaseFailure.HookProof;
                else return true;
                // Stop the native consumer at the failed check, before the
                // controller discards this target and tears down the scene.
                revoked.Set();
                return false;
            }
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed=true;
            // Signal native consumer before detaching or freeing any GPU resource.
            revoked.Set();
            if (_failure != ObsLeaseFailure.None)
            {
                try { emit?.Invoke("game-lease-lost " + _failure); }
                catch { /* Optional diagnostics cannot prevent teardown. */ }
            }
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
