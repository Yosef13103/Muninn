using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Muninn.Shell;

namespace Muninn.Recording;

// Window visibility is picker metadata only. Never persist it as capture identity.
internal sealed record AppAudioCandidate(AppAudioProcess Process, bool HasWindow, bool HasSession = false);

// PID alone can refer to an unrelated process after a restart. Started is UTC FILETIME.
internal sealed record AppAudioProcess(int Pid, long Started, string Name)
{
    internal bool IsValid => Pid > 4 && Pid != Environment.ProcessId && Started > 0 &&
        !string.IsNullOrWhiteSpace(Name) && Name.Length <= 260 && !Name.Any(char.IsControl) &&
        Name.IndexOfAny(['/', '\\', ':']) < 0;

    internal bool IsCurrent()
    {
        if (!IsValid) return false;
        using var self = Process.GetCurrentProcess();
        return Read(Pid, self.SessionId) == this;
    }

    // Picker hints only. No titles, commands, paths or audio samples. Capture
    // revalidates the process stamp independently, including after PID reuse.
    internal static IReadOnlyList<AppAudioCandidate> List()
    {
        using var self = Process.GetCurrentProcess();
        int session = self.SessionId;
        var windows = new HashSet<int>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindow(hwnd, 4 /* GW_OWNER */) == IntPtr.Zero &&
                GetWindowThreadProcessId(hwnd, out int pid) != 0) windows.Add(pid);
            return true;
        }, IntPtr.Zero);
        HashSet<uint> audio;
        try { audio = CoreAudio.SessionProcessIds(); }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            audio = []; // A device disappearing must not make the picker unusable.
        }

        var entries = new List<AppAudioCandidate>();
        foreach (var item in Process.GetProcesses())
        {
            using (item)
            {
                try
                {
                    int pid = item.Id;
                    if (pid <= 4 || pid == self.Id || item.SessionId != session) continue;
                    var entry = new AppAudioProcess(pid, item.StartTime.ToFileTimeUtc(), item.ProcessName);
                    if (entry.IsValid && !item.HasExited)
                        entries.Add(new(entry, windows.Contains(pid), audio.Contains((uint)pid)));
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // Inaccessible or exited since the process snapshot.
                }
            }
        }
        return entries;
    }

    private delegate bool WindowVisitor(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    internal static AppAudioProcess? Read(int pid, int session)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            long started = process.StartTime.ToFileTimeUtc();
            var entry = new AppAudioProcess(pid, started, process.ProcessName);
            return entry.IsValid && process.SessionId == session && !process.HasExited ? entry : null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null; // Already closed or inaccessible.
        }
    }
}

internal sealed record AppAudioSelection(bool Enabled = false, AppAudioProcess? Game = null,
    AppAudioProcess? Chat = null, AppAudioProcess? Music = null, string? MicrophoneId = null)
{
    public MixerConfig? Mixer { get; init; }
    // Explicitly clearing the last source means silence. Missing or damaged
    // selections must still be rejected rather than opting into desktop audio.
    public bool AllowEmpty { get; init; }
    internal bool Empty => Game == null && Chat == null && Music == null && Mixer is not { Enabled:true };
    internal bool IsValid
    {
        get
        {
            if (!Enabled) return true;
            var apps = new[] { Game, Chat, Music }.OfType<AppAudioProcess>().ToArray();
            return (Mixer is { Enabled:true } ? Mixer.Valid : (AllowEmpty || apps.Length > 0) && apps.All(p => p.IsValid) && apps.DistinctBy(p => p.Pid).Count() == apps.Length) &&
                (MicrophoneId is null || !string.IsNullOrWhiteSpace(MicrophoneId) &&
                    MicrophoneId.Length < 512 && !MicrophoneId.Contains('\0'));
        }
    }

    internal bool IsCurrent() => Enabled && IsValid &&
        (Mixer is { Enabled:true } || Game?.IsCurrent() != false && Chat?.IsCurrent() != false && Music?.IsCurrent() != false);
}
