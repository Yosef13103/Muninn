namespace QuickClip.Recording;

internal enum ManualDesktopAvailability
{
    HostUnavailable, MasterOff, DesktopDisabled, MethodUnavailable, EngineUnavailable,
    TargetUnavailable, DisplayPermissionRequired, DisplayEnumerationFailed, Eligible
}

internal enum ManualDesktopPhase { Idle, Requested, Filling, Ready, Recovering, Unavailable }

internal sealed record ManualDesktopAdmission(ManualDesktopAvailability Availability, MonitorInfo? Target = null)
{
    internal string? Reason => Availability switch
    {
        ManualDesktopAvailability.HostUnavailable => "Recording commands are unavailable.",
        ManualDesktopAvailability.MasterOff => "Enable instant replay before starting desktop capture.",
        ManualDesktopAvailability.DesktopDisabled => "Enable desktop recording in Recording settings first.",
        ManualDesktopAvailability.MethodUnavailable => "Choose an available manual capture method in Capture & displays.",
        ManualDesktopAvailability.EngineUnavailable => "The recording engine is unavailable.",
        ManualDesktopAvailability.TargetUnavailable => "Choose a connected, verified manual display in Capture & displays.",
        ManualDesktopAvailability.DisplayPermissionRequired => "Allow recording on the selected display in Capture & displays first.",
        ManualDesktopAvailability.DisplayEnumerationFailed => "Could not verify connected displays. Try again in Capture & displays.",
        _ => null
    };

    // A single connected screen may be a candidate, never an implicit grant.
    // Do not enumerate or initialize capture dependencies just to report an off state.
    internal static ManualDesktopAdmission Inspect(AppSettings settings, bool hostAvailable,
        bool engineAvailable, Func<IReadOnlyList<MonitorInfo>> connected)
    {
        if (!hostAvailable) return new(ManualDesktopAvailability.HostUnavailable);
        if (!settings.RecordingEnabled) return new(ManualDesktopAvailability.MasterOff);
        if (!settings.DesktopCaptureEnabled) return new(ManualDesktopAvailability.DesktopDisabled);
        if (!CaptureSourcePolicy.SupportsManualDesktop(settings.CaptureBackend))
            return new(ManualDesktopAvailability.MethodUnavailable);
        if (!engineAvailable) return new(ManualDesktopAvailability.EngineUnavailable);
        MonitorInfo? target;
        try { target = Shell.AppHost.ResolveManualTarget(settings, connected()); }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Could not enumerate manual desktop displays", ex);
            return new(ManualDesktopAvailability.DisplayEnumerationFailed);
        }
        if (target == null) return new(ManualDesktopAvailability.TargetUnavailable);
        if (!Shell.AppHost.CanRequestManualDisplay(settings, target, settings.RecordingDisableRevision))
            return new(ManualDesktopAvailability.DisplayPermissionRequired, target);
        return new(ManualDesktopAvailability.Eligible, target);
    }
}

// A preference, an available default, an admitted manual request, and a
// running/ready graph are independent facts. No UI should infer one from another.
internal sealed record ManualDesktopStatus(bool MasterEnabled, bool DesktopEnabled,
    ManualDesktopAvailability Availability, string? DefaultDisplayLabel, bool Requested,
    bool Running, bool ReplayReady, ManualDesktopPhase Phase, bool CanStart, bool CanStop, string? Reason)
{
    internal static ManualDesktopStatus Project(AppSettings settings, ManualDesktopAdmission admission,
        RecorderState? state, bool requested)
    {
        bool hostAvailable = admission.Availability != ManualDesktopAvailability.HostUnavailable;
        requested = hostAvailable && requested && settings.AllowsManualDesktop(settings.RecordingDisableRevision);
        bool running = requested && state is { Running: true, Mode: RecordingMode.ManualDesktop };
        bool ready = running && state!.ReadyEpoch.HasValue;
        var phase = !requested ? ManualDesktopPhase.Idle : ready ? ManualDesktopPhase.Ready :
            running ? ManualDesktopPhase.Filling :
            state?.Mode == RecordingMode.Recovering ? ManualDesktopPhase.Recovering :
            state?.Mode == RecordingMode.Unavailable ? ManualDesktopPhase.Unavailable : ManualDesktopPhase.Requested;
        string? reason = !requested ? admission.Reason : running ? null :
            phase is ManualDesktopPhase.Recovering or ManualDesktopPhase.Unavailable
                ? state?.Error ?? "The authorized desktop source is unavailable."
                : "Desktop capture requested; waiting for the authorized source.";
        return new(settings.RecordingEnabled, settings.DesktopCaptureEnabled, admission.Availability,
            admission.Target?.Label, requested, running, ready, phase,
            !requested && admission.Availability == ManualDesktopAvailability.Eligible,
            requested, reason);
    }
}