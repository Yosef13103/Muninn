using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using QuickClip.Recording.Obs;

namespace QuickClip.ObsHost;

// Read-only observations of the pinned stock 33.0.3 game hook. Never signal or modify its IPC objects.
internal sealed class ObsHookTarget(ObsGameTarget target) : IDisposable
{
    private readonly string _pid = target.Pid.ToString(CultureInfo.InvariantCulture);
    private MemoryMappedViewAccessor? _info;

    // OBS creates this mutex while acquiring or holding a game. An access error
    // other than a missing object also means it is unsafe to start another source.
    internal bool IsFree()
    {
        using var existing = OpenMutex(0x00100000, false, "CaptureHook_KeepAlive" + _pid);
        return existing.IsInvalid && Marshal.GetLastPInvokeError() == 2;
    }

    // graphics-hook-info.h: type at byte 8, HWND at byte 12, map ID at byte 40.
    // The pointer-sized Win32 HWND is transported as a uint32_t by the hook.
    internal uint VerifyGpuSurface()
    {
        if (_info == null)
        {
            using var map = MemoryMappedFile.OpenExisting("CaptureHook_HookInfo" + _pid, MemoryMappedFileRights.Read);
            _info = map.CreateViewAccessor(0, 64, MemoryMappedFileAccess.Read);
        }
        uint id = _info.ReadUInt32(40);
        if (id == 0 || _info.ReadUInt32(8) != 1 || !OwnsSurface(_info.ReadUInt32(12)))
            throw new IOException("OBS did not identify the authorized game GPU surface.");
        return id;
    }

    // Pinned graphics-hook-info.h, pack(8): frame_interval at byte 56.
    // Sample once, after the first verified real GPU frame. This is a config
    // readback, not actual game/render/encoder FPS, and is not authorization.
    internal long? ReadFrameIntervalNs() => ReadFrameIntervalNs(_info);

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

    private bool OwnsSurface(uint hwnd)
    {
        if (hwnd == (uint)target.Hwnd) return true;
        // OBS names the texture mapping for the surface window's root.
        // Some games present from a child owned by the same process.
        nint surface = (nint)(long)hwnd;
        return hwnd != 0 && GetWindowThreadProcessId(surface, out uint pid) != 0 &&
            pid == target.Pid && GetAncestor(surface, 2) == (nint)target.Hwnd;
    }

    public void Dispose() => _info?.Dispose();

    [DllImport("kernel32.dll", EntryPoint = "OpenMutexW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle OpenMutex(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
}
