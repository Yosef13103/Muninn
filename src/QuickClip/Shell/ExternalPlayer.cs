using System.Diagnostics;

namespace QuickClip.Shell;

/// <summary>QuickClip-only external player preference. Never changes Windows associations.</summary>
internal static class ExternalPlayer
{
    internal const string ClipUnavailable = "The saved clip is missing or unavailable.";
    internal const string PlayerUnavailable = "The selected player is unavailable. Change it in General settings or choose another player.";

    internal static string Label(string? executable)
    {
        if (executable == null) return "Windows default app";
        var name = Path.GetFileNameWithoutExtension(executable);
        if (string.IsNullOrWhiteSpace(name)) return "Unavailable player";
        return name.Equals("vlc", StringComparison.OrdinalIgnoreCase) ? "VLC media player" : name;
    }

    internal static string? FindVlc()
    {
        foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(folder)) continue;
            string candidate = Path.Combine(folder, "VideoLAN", "VLC", "vlc.exe");
            if (IsExecutablePath(candidate)) return candidate;
        }
        return null;
    }

    internal static bool IsExecutablePath(string? executable) => ResolveExecutablePath(executable) != null;

    private static string? ResolveExecutablePath(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
            !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            var full = Path.GetFullPath(executable);
            // Only a file path is accepted. A colon beyond the root denotes a stream.
            if (full.AsSpan(Path.GetPathRoot(full)!.Length).Contains(':') ||
                string.Equals(full, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return null;
            return File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    internal static ProcessStartInfo BuildStartInfo(string path, string? executable)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new IOException(ClipUnavailable);
        if (executable == null)
            return new ProcessStartInfo(path) { UseShellExecute = true };
        var player = ResolveExecutablePath(executable) ?? throw new IOException(PlayerUnavailable);
        var start = new ProcessStartInfo(player) { UseShellExecute = false };
        start.ArgumentList.Add(Path.GetFullPath(path));
        return start;
    }
}
