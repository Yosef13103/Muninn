using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using QuickClip.Recording.Obs;

namespace QuickClip.ObsHost;

// Whether OBS gave the target's hook the vtable offsets each API needs. Fixed
// protocol codes only; offsets themselves are never exported.
internal readonly record struct HookOffsetPresence(bool Readable, bool Dxgi, bool D3d9)
{
    internal static HookOffsetPresence Unavailable => default;
    internal string Code => Readable
        ? "dxgi=" + (Dxgi ? "set" : "zero") + " d3d9=" + (D3d9 ? "set" : "zero")
        : "unavailable";
}

// Read-only observations of the pinned stock 33.0.3 game hook. Never signal or modify its IPC objects.
internal sealed class ObsHookTarget(ObsGameTarget target) : IDisposable
{
    private readonly string _pid = target.Pid.ToString(CultureInfo.InvariantCulture);
    private readonly Lock _open = new();
    private MemoryMappedViewAccessor? _info;
    private bool _disposed;

    // OBS creates this mutex while acquiring or holding a game. An access error
    // other than a missing object also means it is unsafe to start another source.
    internal bool IsFree()
    {
        using var existing = OpenMutex(0x00100000, false, "CaptureHook_KeepAlive" + _pid);
        return existing.IsInvalid && Marshal.GetLastPInvokeError() == 2;
    }

    // The target's hook only (re)initializes while an OBS keepalive for its PID exists.
    internal bool KeepAliveExists() => !IsFree();

    // Lazily opened read-only view of the target PID's stock hook_info. Shared by
    // the OBS graphics thread (per publication) and the host control thread (proofs).
    private MemoryMappedViewAccessor? View()
    {
        var info = Volatile.Read(ref _info);
        if (info is not null) return info;
        lock (_open)
        {
            if (_disposed) return null;
            if (_info is null)
            {
                try
                {
                    using var map = MemoryMappedFile.OpenExisting("CaptureHook_HookInfo" + _pid, MemoryMappedFileRights.Read);
                    // Through the end of graphics_offsets (byte 144 of the 648-byte hook_info).
                    Volatile.Write(ref _info, map.CreateViewAccessor(0, HookInfoViewBytes, MemoryMappedFileAccess.Read));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            }
            return _info;
        }
    }

    // graphics-hook-info.h (pinned 33.0.3, pack 8): type at byte 8, HWND at 12,
    // cx at 20, cy at 24, map ID at 40. The pointer-sized Win32 HWND is
    // transported as a uint32_t by the hook. Cached view reads only; no window
    // enumeration. Null: unmapped, no map, not a shared texture, or presented by
    // a window other than the authorized one (or its same-process child).
    internal ObsHookSurface? TryReadSurface()
    {
        try
        {
            if (View() is not { } info) return null;
            uint id = info.ReadUInt32(40);
            if (id == 0 || info.ReadUInt32(8) != 1 || !OwnsSurface(info.ReadUInt32(12))) return null;
            return new ObsHookSurface(id, info.ReadUInt32(20), info.ReadUInt32(24));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    // The target's current map ID regardless of surface type; 0 when unmapped.
    // Baseline before the scene is attached and the value at each "unhooked".
    internal uint PeekMap()
    {
        try { return View()?.ReadUInt32(40) ?? 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
        {
            return 0;
        }
    }

    // Pinned graphics-hook-info.h, pack(8): frame_interval at byte 56.
    // Sample once, after the first verified real GPU frame. This is a config
    // readback, not actual game/render/encoder FPS, and is not authorization.
    internal long? ReadFrameIntervalNs() => ReadFrameIntervalNs(Volatile.Read(ref _info));

    internal static long? ReadFrameIntervalNs(MemoryMappedViewAccessor? info)
    {
        try
        {
            if (info is null || info.Capacity < 64) return null;
            long ns = info.ReadInt64(56);
            return ns > 0 ? ns : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // Pinned graphics-hook-info.h, pack(8): graphics_offsets starts at byte 68
    // (d3d8 68; d3d9 present/present_ex/present_swap 72/76/80; dxgi
    // present/resize 92/96). OBS copies its get-graphics-offsets helper
    // results here in init_hook_info, before it sets hook_init. The hook
    // latches "not hookable" for an API whose required offsets are zero when it
    // first reads them (graphics-hook.c attempt_hook), so a zero set here means
    // that API can never be captured in this process. Diagnostic only: called
    // once after a startup refusal, never per frame, never authorization.
    internal const int HookInfoViewBytes = 144;

    internal HookOffsetPresence ReadOffsetPresence()
    {
        try
        {
            return View() is { } info ? ReadOffsetPresence(info) : HookOffsetPresence.Unavailable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
        {
            return HookOffsetPresence.Unavailable;
        }
    }

    internal static HookOffsetPresence ReadOffsetPresence(UnmanagedMemoryAccessor info)
    {
        if (info.Capacity < HookInfoViewBytes) return HookOffsetPresence.Unavailable;
        bool dxgi = info.ReadUInt32(92) != 0 && info.ReadUInt32(96) != 0;
        bool d3d9 = info.ReadUInt32(72) != 0 && info.ReadUInt32(76) != 0 && info.ReadUInt32(80) != 0;
        return new HookOffsetPresence(true, dxgi, d3d9);
    }

    private bool OwnsSurface(uint hwnd)
    {
        if (hwnd == (uint)target.Hwnd) return true;
        // OBS names the texture mapping for the surface window's root.
        // Some games present from a child owned by the same process.
        nint surface = (nint)(long)hwnd;
        return hwnd != 0 && GetWindowThreadProcessId(surface, out uint pid) != 0 &&
            pid == target.Pid && GetAncestor(surface, 2) == (nint)target.Hwnd;
    }

    // Called after the render callback and hook signals are disconnected.
    public void Dispose()
    {
        lock (_open)
        {
            _disposed = true;
            _info?.Dispose();
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "OpenMutexW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle OpenMutex(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
}
