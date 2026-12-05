using System.Runtime.InteropServices;

namespace QuickClip.Recording;

public sealed record MonitorInfo(string DeviceName, string FriendlyName, int Left, int Top, int Width, int Height)
{
    internal string? CaptureIdentity { get; init; }
    public bool IsPrimary => Left == 0 && Top == 0;

    public string Label
    {
        get
        {
            string name = string.IsNullOrWhiteSpace(FriendlyName) ? DeviceName.Replace(@"\\.\", "") : FriendlyName;
            return $"{name} — {Width}×{Height}{(IsPrimary ? " (main)" : "")}";
        }
    }
}

/// <summary>Monitors the engine can capture, with the names Windows shows in display settings.</summary>
internal static class Monitors
{
    internal sealed record DisplayMode(string Name, int SourceWidth, int SourceHeight, int SignalWidth, int SignalHeight, double Refresh, string? Identity)
    {
        internal Obs.ObsNtAdapterLuid Adapter { get; init; }
    }

    internal static Obs.ObsNtAdapterLuid? AdapterFor(CaptureDisplay display) =>
        ReadModes().TryGetValue(display.Device, out var mode) &&
        StringComparer.OrdinalIgnoreCase.Equals(mode.Identity, display.Identity) ? mode.Adapter : null;

    internal static CaptureDisplay? CurrentPhysicalDisplay(string? device)
    {
        if (string.IsNullOrEmpty(device)) return null;
        var modes = ReadModes();
        if (!modes.TryGetValue(device, out var mode) || string.IsNullOrEmpty(mode.Identity) ||
            modes.Values.Count(m => StringComparer.OrdinalIgnoreCase.Equals(m.Identity, mode.Identity)) != 1) return null;
        return new CaptureDisplay(device, mode.Identity);
    }
    internal static string Diagnostics()
    {
        var modes = ReadModes();
        return CaptureEngine.DisplayDiagnostics() + string.Join("\n", modes.Select(p =>
            $"{p.Key} {p.Value.Name} | QueryDisplayConfig source {p.Value.SourceWidth}×{p.Value.SourceHeight}; signal {p.Value.SignalWidth}×{p.Value.SignalHeight} @ {p.Value.Refresh:0.##} Hz"));
    }

    internal static (int Width, int Height) PhysicalSize(int nativeWidth, int nativeHeight, int sourceWidth, int sourceHeight) =>
        sourceWidth > 0 && sourceHeight > 0 ? (sourceWidth, sourceHeight) : (nativeWidth, nativeHeight);

    public static IReadOnlyList<MonitorInfo> List()
    {
        if (!CaptureEngine.IsAvailable) return [];
        CaptureEngine.Initialize();
        var names = ReadModes();
        var displays = CaptureEngine.EnumOutputs()
            .Select(o =>
            {
                var mode = names.GetValueOrDefault(o.DeviceName);
                var size = PhysicalSize(o.Right - o.Left, o.Bottom - o.Top, mode?.SourceWidth ?? 0, mode?.SourceHeight ?? 0);
                return new MonitorInfo(o.DeviceName, mode?.Name ?? "", o.Left, o.Top, size.Width, size.Height)
                { CaptureIdentity = mode?.Identity };
            })
            .OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Left)
            .ToList();
        return displays.Select(display =>
            display.CaptureIdentity is { } identity && FindPhysicalDisplay(displays, identity) == null
                ? display with { CaptureIdentity = null } : display).ToList();
    }

    internal static MonitorInfo? FindPhysicalDisplay(IReadOnlyList<MonitorInfo> displays, string? identity)
    {
        if (string.IsNullOrWhiteSpace(identity)) return null;
        var matches = displays.Where(m =>
            StringComparer.OrdinalIgnoreCase.Equals(m.CaptureIdentity, identity)).Take(2).ToArray();
        if (matches.Length != 1 || string.IsNullOrWhiteSpace(matches[0].DeviceName)) return null;
        var match = matches[0];
        return displays.Count(m => StringComparer.OrdinalIgnoreCase.Equals(m.DeviceName, match.DeviceName)) == 1
            ? match : null;
    }

    internal static string? ForWindow(WindowOwner owner) => ForWindow(owner, out _, includeHidden: false);

    internal static string? ForWindow(WindowOwner owner, out IntPtr monitor, bool includeHidden)
    {
        monitor = IntPtr.Zero;
        if (!(includeHidden ? GameDetector.IsCurrent(owner) : GameDetector.IsObservableOwner(owner))) return null;
        var info = new MonitorDevice { Size = (uint)Marshal.SizeOf<MonitorDevice>() };
        // Windows chooses the largest intersection. An off-screen window has no capture display.
        monitor = MonitorFromWindow(owner.Handle, 0);
        return monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info) ? info.Device : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorDevice
    {
        public uint Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorDevice info);

    /// <summary>GDI device name (\\.\DISPLAY1) → monitor's friendly name, via the display configuration API.</summary>
    private static Dictionary<string, DisplayMode> ReadModes()
    {
        var result = new Dictionary<string, DisplayMode>(StringComparer.OrdinalIgnoreCase);
        try
        {
            DISPLAYCONFIG_PATH_INFO[] paths = [];
            DISPLAYCONFIG_MODE_INFO[] modes = [];
            uint pathCount = 0, modeCount = 0;
            int status = 122;
            for (int retry = 0; retry < 3 && status == 122; retry++)
            {
                if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) != 0) return result;
                paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
                status = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            }
            if (status != 0) return result;
            var activePaths = paths.Take((int)pathCount).ToArray();
            var clonedSources = activePaths.GroupBy(p => (p.sourceInfo.adapterId, p.sourceInfo.id))
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var duplicateTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in activePaths)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 1, // GET_SOURCE_NAME
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = path.sourceInfo.adapterId,
                        id = path.sourceInfo.id,
                    },
                };
                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 2, // GET_TARGET_NAME
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id,
                    },
                };
                bool targetVerified = DisplayConfigGetDeviceInfo(ref target) == 0 && path.targetInfo.targetAvailable != 0;
                string? identity = targetVerified ? target.monitorDevicePath : null;
                if (!string.IsNullOrWhiteSpace(identity) && !seenTargets.Add(identity))
                    duplicateTargets.Add(identity);
                if (DisplayConfigGetDeviceInfo(ref source) != 0 || string.IsNullOrWhiteSpace(source.viewGdiDeviceName)) continue;
                if (clonedSources.Contains((path.sourceInfo.adapterId, path.sourceInfo.id)) ||
                    result.ContainsKey(source.viewGdiDeviceName)) identity = null;
                var sm = path.sourceInfo.modeInfoIdx < modeCount ? modes[path.sourceInfo.modeInfoIdx] : default;
                var tm = path.targetInfo.modeInfoIdx < modeCount ? modes[path.targetInfo.modeInfoIdx] : default;
                result[source.viewGdiDeviceName] = new(target.monitorFriendlyDeviceName ?? "",
                    sm.infoType == 1 ? (int)sm.sourceWidth : 0, sm.infoType == 1 ? (int)sm.sourceHeight : 0,
                    tm.infoType == 2 ? (int)tm.signalWidth : 0, tm.infoType == 2 ? (int)tm.signalHeight : 0,
                    path.targetInfo.refreshDenominator == 0 ? 0 : (double)path.targetInfo.refreshNumerator / path.targetInfo.refreshDenominator,
                    string.IsNullOrWhiteSpace(identity) ? null : identity)
                    { Adapter = new(path.sourceInfo.adapterId.LowPart, path.sourceInfo.adapterId.HighPart) };
            }
            foreach (var device in result.Keys.ToArray())
            {
                var mode = result[device];
                if (mode.Identity is { } identity && duplicateTargets.Contains(identity))
                    result[device] = mode with { Identity = null };
            }
        }
        catch (Exception ex)
        {
            result.Clear();
            Log.Failure(DiagnosticCategory.Capture, "Reading monitor names failed", ex);
        }
        return result;
    }

    private const uint QDC_ONLY_ACTIVE_PATHS = 2;

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation;
        public uint scaling; public uint refreshNumerator; public uint refreshDenominator; public uint scanLineOrdering;
        public int targetAvailable; public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO { public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo; public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo; public uint flags; }

    // 48-byte union after a 16-byte header: source mode and target VIDEO_SIGNAL_INFO overlap.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        [FieldOffset(0)] public uint infoType;
        [FieldOffset(16)] public uint sourceWidth;
        [FieldOffset(20)] public uint sourceHeight;
        [FieldOffset(40)] public uint signalWidth;
        [FieldOffset(44)] public uint signalHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);
    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths,
        ref uint modeCount, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topologyId);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME info);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME info);
}
