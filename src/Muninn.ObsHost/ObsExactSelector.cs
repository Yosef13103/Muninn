using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text;
using Muninn.Recording.Obs;

namespace Muninn.ObsHost;

// Stock game_capture accepts a string selector, not a HWND. Never pass a loose
// class/executable fallback. Reject colliding window titles, unrepresentable
// selectors and identity changes instead of permitting a retarget.
internal sealed class ObsExactSelector
{
    private readonly ObsGameTarget _target;
    private readonly string _title, _class, _exe;
    private ObsExactSelector(ObsGameTarget target, string title, string cls, string exe)
        => (_target, _title, _class, _exe) = (target, title, cls, exe);

    internal string Value => EncodeSelector(_title, _class, _exe)!;

    // OBS 32.2.2 window-helpers.c: encode '#' first, then ':'. Identity and
    // collision checks still use the original, unescaped window title.
    internal static string? EncodeSelector(string title, string cls, string exe)
    {
        string[] parts = [title, cls, exe];
        if (parts.Any(s => string.IsNullOrEmpty(s) || s.IndexOfAny(['\r', '\n', '\0']) >= 0)) return null;
        return string.Join(":", parts.Select(s => s.Replace("#", "#22", StringComparison.Ordinal)
            .Replace(":", "#3A", StringComparison.Ordinal)));
    }

    internal static ObsExactSelector? TryCreate(ObsGameTarget target)
    {
        string title = Title((IntPtr)target.Hwnd);
        var cls = new StringBuilder(256);
        if (title.Length == 0 || GetClassNameW((IntPtr)target.Hwnd,cls,cls.Capacity) <= 0) return null;
        string exe;
        try { using var p = Process.GetProcessById((int)target.Pid); exe = Path.GetFileName(p.MainModule?.FileName) ?? ""; }
        catch { return null; }
        if (EncodeSelector(title, cls.ToString(), exe) is null) return null;
        var result = new ObsExactSelector(target,title,cls.ToString(),exe);
        return result.IsCurrent() ? result : null;
    }

    internal ObsLeaseFailure Failure { get; private set; }

    internal bool IsCurrent()
    {
        Failure = Check();
        return Failure == ObsLeaseFailure.None;
    }

    private ObsLeaseFailure Check()
    {
        if (ObsTargetAdmission.Evaluate(_target,Win32TargetProbe.Instance,(uint)Environment.ProcessId) != TargetVerdict.Admitted)
            return ObsLeaseFailure.SelectorLifetime;
        if (!string.Equals(Title((IntPtr)_target.Hwnd),_title,StringComparison.OrdinalIgnoreCase))
            return ObsLeaseFailure.SelectorTitle;
        var cls = new StringBuilder(256);
        if (GetClassNameW((IntPtr)_target.Hwnd,cls,cls.Capacity)<=0 ||
            !string.Equals(cls.ToString(),_class,StringComparison.OrdinalIgnoreCase)) return ObsLeaseFailure.SelectorClass;
        bool collision=false, found=false;
        bool enumerated=EnumWindows((hwnd, _) =>
        {
            if (hwnd==(IntPtr)_target.Hwnd) found=true;
            else if (string.Equals(Title(hwnd),_title,StringComparison.OrdinalIgnoreCase)) collision=true;
            return !collision;
        },IntPtr.Zero);
        if (collision) return ObsLeaseFailure.SelectorCollision;
        if (!enumerated || !found) return ObsLeaseFailure.SelectorEnumeration;
        return ObsTargetAdmission.Evaluate(_target,Win32TargetProbe.Instance,(uint)Environment.ProcessId)==TargetVerdict.Admitted
            ? ObsLeaseFailure.None : ObsLeaseFailure.SelectorLifetime;
    }

    private static unsafe string Title(IntPtr hwnd)
    {
        // The caption can change between a length query and the read. A
        // truncated prefix can look like an exact match and revoke a live game.
        // Reserve one extra code unit beyond the limit, plus the terminator,
        // so an overlong caption cannot be accepted as a 2048-unit selector.
        const int limit = 2048;
        char* buffer = stackalloc char[limit + 2];
        int length = GetWindowTextW(hwnd, buffer, limit + 2);
        return length is > 0 and <= limit ? new string(buffer, 0, length) : "";
    }
    private delegate bool EnumProc(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumProc proc,IntPtr data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern unsafe int GetWindowTextW(IntPtr hwnd, char* text, int max);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd,StringBuilder text,int max);
}
