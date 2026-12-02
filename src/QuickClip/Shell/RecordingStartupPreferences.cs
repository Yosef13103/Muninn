using QuickClip.Recording;

namespace QuickClip.Shell;

internal sealed record RecordingStartupPreferences(bool? ReplayAtWindowsStartup, bool StartInTray, bool CloseToTray)
{
    internal static RecordingStartupPreferences Read(AppSettings settings) =>
        new(settings.EnableReplayOnStartup, settings.StartInTray, settings.CloseToTray);

    internal void Write(AppSettings settings) =>
        (settings.EnableReplayOnStartup, settings.StartInTray, settings.CloseToTray) =
        (ReplayAtWindowsStartup, StartInTray, CloseToTray);

    internal static RecordingPreferenceResult Change(AppSettings settings, RecordingStartupPreferences expected,
        RecordingStartupPreferences requested, Func<RecordingStartupPreferences, bool> persist)
    {
        if (Read(settings) != expected)
            return RecordingPreferenceResult.Rejected("Startup preferences changed; refresh before applying.");
        if (requested == expected) return RecordingPreferenceResult.Success;
        return persist(requested) ? RecordingPreferenceResult.Success :
            RecordingPreferenceResult.Rejected("Could not save startup preferences.");
    }
}

// Null Registered means unknown/unavailable, never a false claim of disabled.
internal sealed record WindowsStartupStatus(bool Available, bool? Registered, string? Message)
{
    internal static WindowsStartupStatus FromEntry(string? command, object? entry)
    {
        if (command == null) return new(false, null, "Windows startup requires a valid installed copy.");
        if (entry == null) return new(true, false, null);
        if (entry is string value && string.Equals(value, command, StringComparison.OrdinalIgnoreCase))
            return new(true, true, null);
        return new(false, null, "An unrecognized startup entry exists; it was not changed.");
    }

    internal static RecordingPreferenceResult Change(bool expected, bool requested,
        Func<WindowsStartupStatus> read, Action<bool> write)
    {
        var before = read();
        if (!before.Available || before.Registered != expected)
            return RecordingPreferenceResult.Rejected(before.Message ?? "Windows startup changed; refresh before applying.");
        if (expected == requested) return RecordingPreferenceResult.Success;
        try { write(requested); }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Settings, "Windows startup registration failed", ex);
        }
        // Verify actual registry state, including a write that reported an error.
        // Never blindly overwrite a conflicting entry in an attempted rollback.
        var after = read();
        if (after.Available && after.Registered == requested) return RecordingPreferenceResult.Success;
        return RecordingPreferenceResult.Rejected(after.Message ?? "Windows startup change could not be confirmed.");
    }
}
