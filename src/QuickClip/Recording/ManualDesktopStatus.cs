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
        ManualDesktopAvailability.TargetUnavailable => "Manual capture unavailable. Allow a connected, verified display in Capture & displays.",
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
    // Persisted desktop recording intent is distinct from consent and actual frames.
    internal static ManualDesktopStatus ProjectPersistent(AppSettings settings, bool hostAvailable, bool engineAvailable,
        Func<IReadOnlyList<MonitorInfo>> connected, RecorderState? state, bool persistentActive)
    {
        bool enabled = settings.PersistentDesktopEnabled;
        MonitorInfo? target = null;
        var availability = ManualDesktopAvailability.Eligible;
        if (!hostAvailable) availability = ManualDesktopAvailability.HostUnavailable;
        else if (!engineAvailable) availability = ManualDesktopAvailability.EngineUnavailable;
        else if (!CaptureSourcePolicy.SupportsManualDesktop(settings.CaptureBackend))
            availability = ManualDesktopAvailability.MethodUnavailable;
        else
        {
            try
            {
                var displays = connected();
                target = enabled ? Monitors.FindPhysicalDisplay(displays, settings.PersistentDesktopDisplay)
                    : CaptureSourcePolicy.ResolveManualDefault(settings, displays);
                if (target == null) availability = ManualDesktopAvailability.TargetUnavailable;
                else if (target.CaptureIdentity is not { } identity || !CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity))
                    availability = ManualDesktopAvailability.DisplayPermissionRequired;
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Capture, "Could not enumerate desktop recording displays", ex);
                availability = ManualDesktopAvailability.DisplayEnumerationFailed;
            }
        }
        bool running = enabled && persistentActive && state is { Running: true, Mode: RecordingMode.ManualDesktop };
        bool ready = running && state!.ReadyEpoch.HasValue;
        var phase = !enabled ? ManualDesktopPhase.Idle : ready ? ManualDesktopPhase.Ready :
            running ? ManualDesktopPhase.Filling : ManualDesktopPhase.Requested;
        string? reason = availability switch
        {
            ManualDesktopAvailability.TargetUnavailable => enabled
                ? "Your recording display is unavailable. Reconnect it, or turn desktop recording off and select another allowed display."
                : "Allow recording on a display in Desktop Capture first.",
            ManualDesktopAvailability.DisplayPermissionRequired => "Allow recording on your selected display in Desktop Capture first.",
            ManualDesktopAvailability.HostUnavailable => "Recording controls are unavailable.",
            ManualDesktopAvailability.EngineUnavailable => "The recording engine is unavailable.",
            ManualDesktopAvailability.MethodUnavailable => "Choose a supported display capture method.",
            ManualDesktopAvailability.DisplayEnumerationFailed => "Could not check connected displays. Refresh them in Desktop Capture.",
            _ => !enabled ? "Record " + target?.Label + " when no game is recording."
                : !settings.RecordingEnabled ? "Instant Replay is off. Desktop recording will start when replay is turned on."
                : !settings.DesktopCaptureEnabled ? "Desktop recording is paused. Turn it off and on to resume."
                : running ? ready ? "Desktop replay is ready." : "Desktop recording is filling the replay buffer."
                : state?.Mode == RecordingMode.GameTriggered ? "Desktop recording will resume when the game stops."
                : state?.Mode is RecordingMode.Recovering or RecordingMode.Unavailable
                    ? state?.Error ?? "Waiting for the recording display."
                    : "Desktop recording is starting."
        };
        return new(settings.RecordingEnabled, enabled, availability, target?.Label, enabled,
            running, ready, phase, !enabled && availability == ManualDesktopAvailability.Eligible,
            enabled && hostAvailable, reason);
    }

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