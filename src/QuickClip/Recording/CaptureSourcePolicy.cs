namespace QuickClip.Recording;

internal enum AutomaticObsFallback { None, GameWindow, WholeDisplay, Unknown }

internal enum AutomaticGameCaptureSource { Automatic = 0, GameWindowOnly = 1, AllowDisplayFallback = 2, ObsGameHook = 3, DisplayDuplication = 4 }

// FallbackReason means game-window WGC was replaced by a display. HookRefusal separately keeps why
// Automatic skipped the OBS hook, so skipping it is never reported as a WGC failure.
internal readonly record struct GameCaptureStart(string? Error, string? FallbackReason = null, string? HookRefusal = null,
    AutomaticObsFallback? AppliedObsFallback = null);

// Evaluated at the moment each source is considered, never cached across a fallback.
internal sealed record AutomaticGameRoute(bool WindowOptionsAvailable, Func<string?> HookRefusal, Func<string?> DisplayRefusal);

internal static class CaptureSourcePolicy
{
    // Utility admission retains its Windows 11 policy; game routing checks its own capability.
    internal static bool GameWindowOptionsAvailable => SupportsAutomaticGameWindow(Environment.OSVersion.Version.Build);
    internal static bool SupportsAutomaticGameWindow(int build) => build >= 22000;
    internal static bool SupportsExplicitGameWindow(int build) => build >= 19045;
    internal static bool SupportsMonitorWgc(int build) => build >= 18362;
    internal static bool SupportsWgcBorderConsent(int build) => build >= 20348;
    // Stable beta: the new monitor WGC route is not yet runtime-qualified.
    internal static bool MonitorWgcAvailable => false;
    internal static string WgcBorderNote(int build) => SupportsWgcBorderConsent(build)
        ? "Windows may show a capture border. Border removal requires OS consent; Muninn does not request or bypass it."
        : "Windows shows a system capture border; this build does not support the border-removal consent API.";
    internal static bool ExplicitGameWindowOptionsAvailable =>
        SupportsExplicitGameWindow(Environment.OSVersion.Version.Build);

    internal static AutomaticGameCaptureSource EffectiveGameSource(AutomaticGameCaptureSource configured, bool legacyObsRequested) =>
        legacyObsRequested ? AutomaticGameCaptureSource.ObsGameHook : configured;

    internal static bool AllowsGameDisplay(AppSettings settings, string identity, bool windowOptionsAvailable, bool legacyObsRequested = false, bool explicitWgcAvailable = false)
    {
        var source = EffectiveGameSource(settings.AutomaticGameCaptureSource, legacyObsRequested);
        if (!Enum.IsDefined(source)) return false;
        // An explicit hook request requires individual physical-display consent on both OSes.
        // Capability is a separate check at graph admission; do not misreport it as permission.
        if (source is AutomaticGameCaptureSource.ObsGameHook or AutomaticGameCaptureSource.DisplayDuplication)
            return HasExplicitDisplayPermission(settings, identity);
        if (source is AutomaticGameCaptureSource.GameWindowOnly or AutomaticGameCaptureSource.AllowDisplayFallback)
            return explicitWgcAvailable && (windowOptionsAvailable ? AllowsRecordingDisplay(settings, identity) :
                HasExplicitDisplayPermission(settings, identity));
        if (settings.AutomaticObsFallback.HasValue)
            return HasExplicitDisplayPermission(settings, identity);
        return windowOptionsAvailable ? AllowsRecordingDisplay(settings, identity) :
            source == AutomaticGameCaptureSource.Automatic && HasExplicitDisplayPermission(settings, identity);
    }

    internal static bool CanSelectGameSource(AutomaticGameCaptureSource source, bool explicitWgcAvailable) =>
        source is AutomaticGameCaptureSource.Automatic or AutomaticGameCaptureSource.ObsGameHook or AutomaticGameCaptureSource.DisplayDuplication ||
        explicitWgcAvailable && (source is AutomaticGameCaptureSource.GameWindowOnly or AutomaticGameCaptureSource.AllowDisplayFallback);

    internal static bool HasExplicitDisplayPermission(AppSettings settings, string identity) =>
        !string.IsNullOrWhiteSpace(identity) && !IsDisplayExcluded(settings, identity) &&
        (settings.AllowedRecordingDisplays ?? []).Contains(identity, StringComparer.OrdinalIgnoreCase);

    internal static string? NextAuthorizedDisplay(IReadOnlyList<MonitorInfo> monitors, IReadOnlySet<string> authorized, string current)
    {
        var connected = monitors.Select(monitor => monitor.CaptureIdentity)
            .OfType<string>().Where(authorized.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        int index = Array.FindIndex(connected, display => string.Equals(display, current, StringComparison.OrdinalIgnoreCase));
        if (connected.Length == 0 || (connected.Length == 1 && index >= 0)) return null;
        return connected[(index + 1) % connected.Length];
    }
    internal static bool IsEligibleGame(GameCaptureObservation observation, Func<WindowOwner, bool> current,
        Func<string, bool, Discovery.CatalogMatch> match)
    {
        return RefreshEligibleGame(observation, current, match) != null;
    }

    internal static GameCaptureObservation? RefreshEligibleGame(GameCaptureObservation observation,
        Func<WindowOwner, bool> current, Func<string, bool, Discovery.CatalogMatch> match)
    {
        if (observation.VerifiedTarget is not { } target || target.Owner != observation.Owner ||
            observation.Match.Entry == null) return null;

        // Revalidate the retained row even when it is the foreground. The selector's
        // foreground fast path assumes the producer already observed the latest match.
        var refreshed = GameDetector.SelectVerifiedObservation(observation, null, current,
            (path, _) => match(path, observation.IsForeground));
        return refreshed == null ? null : refreshed with { IsForeground = observation.IsForeground };
    }

    internal static bool SupportsManualDesktop(CaptureEngine.MonitorBackend preference, bool? monitorWgcAvailable = null) =>
        preference is CaptureEngine.MonitorBackend.Automatic or CaptureEngine.MonitorBackend.DesktopDuplication ||
        preference == CaptureEngine.MonitorBackend.GraphicsCapture && (monitorWgcAvailable ?? MonitorWgcAvailable);

    // Only a definite monitor-item refusal before any graph is adopted permits
    // the same authorized physical display to be tried through DXGI.
    internal static GameCaptureStart StartManualDesktop(CaptureEngine.MonitorBackend preference,
        Func<string?> validate, Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> start,
        bool? monitorWgcAvailable = null)
    {
        if (validate() is { } denied) return new(denied);
        bool wgc = monitorWgcAvailable ?? MonitorWgcAvailable;
        if (!SupportsManualDesktop(preference, wgc))
            return new("The selected manual desktop method is unavailable. Choose a supported method in Capture & displays.");
        if (preference == CaptureEngine.MonitorBackend.DesktopDuplication ||
            preference == CaptureEngine.MonitorBackend.Automatic && !wgc)
            return new(start(CaptureEngine.MonitorBackend.MonitorOnlyDuplication).Error);
        var graphics = start(CaptureEngine.MonitorBackend.MonitorOnlyGraphics);
        if (preference != CaptureEngine.MonitorBackend.Automatic || !graphics.MonitorRefusedAndReleased)
            return new(graphics.Error);
        if (validate() is { } revoked) return new(revoked);
        return new(start(CaptureEngine.MonitorBackend.MonitorOnlyDuplication).Error);
    }

    // The stock-module gate always decides first; profile or trial flags cannot waive it.
    internal static string? HookCapabilityRefusal(string? gateRefusal, bool trialEnabled) =>
        gateRefusal ?? (trialEnabled ? null : "Private OBS game capture is not authorized.");

    internal static string? AutomaticHookRefusal(AppSettings settings, string identity, string? gateRefusal, bool trialEnabled) =>
        HookCapabilityRefusal(gateRefusal, trialEnabled) ?? (HasExplicitDisplayPermission(settings, identity) ? null :
            "OBS game capture requires individual permission for the game's display.");

    internal static string? AutomaticDisplayRefusal(AppSettings settings, string identity) =>
        HasExplicitDisplayPermission(settings, identity) ? null :
            "Automatic display capture requires individual permission for the game's display.";

    internal static string AutomaticSourceLabel(bool windowOptionsAvailable, bool hookAvailable) =>
        hookAvailable ? "Automatic (borderless game hook)" : "Automatic (borderless game hook unavailable)";

    internal static bool AllowsAutomaticObsFallback(AutomaticObsFallback fallback, bool windowAvailable) =>
        fallback == AutomaticObsFallback.WholeDisplay ||
        fallback == AutomaticObsFallback.GameWindow && windowAvailable;

    internal static string AutomaticSourceNote(bool windowOptionsAvailable) =>
        "Automatic tries OBS game capture first. " +
        (windowOptionsAvailable
            ? "If OBS is unavailable, permitted fallback tries the exact game window with Windows Graphics Capture (WGC, Windows border). "
            : "WGC fallback is unavailable in Automatic on Windows 10. You can select WGC separately where supported. ") +
        "Stay off uses OBS alone. An individually allowed display (DXGI) is tried only when the Automatic fallback permits it. " +
        "Whole-display capture includes other visible content.";

    // The first fallback step Automatic may take after a definite OBS refusal. For an
    // unsaved choice (null) on a build with game-window WGC that is GameWindow, and a
    // definite window refusal may then continue to an individually allowed display
    // (ObsAutomaticAdmission.Start). A saved choice is never widened.
    internal static AutomaticObsFallback ResolveAutomaticObsFallback(AutomaticObsFallback? choice, bool windowAvailable) =>
        choice switch
        {
            null or AutomaticObsFallback.GameWindow when windowAvailable => AutomaticObsFallback.GameWindow,
            null or AutomaticObsFallback.WholeDisplay => AutomaticObsFallback.WholeDisplay,
            _ => AutomaticObsFallback.None,
        };

    internal static bool MayContinueAutomaticObsFallback(AppSettings settings, string? identity,
        AutomaticObsFallback applied, bool windowAvailable, bool legacyObsRequested) =>
        settings.RecordingEnabled && !legacyObsRequested &&
        settings.AutomaticGameCaptureSource == AutomaticGameCaptureSource.Automatic &&
        identity != null && (applied switch
        {
            AutomaticObsFallback.GameWindow => windowAvailable &&
                (settings.AutomaticObsFallback is null or AutomaticObsFallback.GameWindow or AutomaticObsFallback.WholeDisplay) &&
                (settings.AutomaticObsFallback == null ? AllowsRecordingDisplay(settings, identity) : HasExplicitDisplayPermission(settings, identity)),
            AutomaticObsFallback.WholeDisplay => (settings.AutomaticObsFallback is null or AutomaticObsFallback.WholeDisplay) &&
                HasExplicitDisplayPermission(settings, identity),
            _ => false,
        });

    private static GameCaptureStart StartAutomaticGame(AutomaticGameRoute route, Func<string?> validate,
        Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> start)
    {
        string? refusal = route.HookRefusal();
        if (refusal == null)
        {
            var hook = start(CaptureEngine.MonitorBackend.ObsGame);
            // Only a source refusal permits another source; owner loss, encoder and
            // ambiguous failures stop here for the lifecycle to retry from scratch.
            if (hook.Error == null || !hook.WindowUnavailable) return new(hook.Error);
            refusal = hook.Error;
        }
        if (validate() is { } revoked) return new(revoked, HookRefusal: refusal);
        if (route.WindowOptionsAvailable)
            return new(start(CaptureEngine.MonitorBackend.GameWindowGraphics).Error, HookRefusal: refusal);
        if (route.DisplayRefusal() is { } denied) return new(denied, HookRefusal: refusal);
        return new(start(CaptureEngine.MonitorBackend.MonitorOnlyDuplication).Error, HookRefusal: refusal);
    }

    internal static GameCaptureStart StartGame(AutomaticGameCaptureSource source, Func<string?> validate,
        Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> start, AutomaticGameRoute? automatic = null)
    {
        if (source == AutomaticGameCaptureSource.ObsGameHook)
            return Recorder.StartRequestedObsGame(validate, start);
        if (validate() is { } denied) return new(denied);
        if (source == AutomaticGameCaptureSource.DisplayDuplication)
            return new(start(CaptureEngine.MonitorBackend.MonitorOnlyDuplication).Error);
        if (source == AutomaticGameCaptureSource.Automatic)
            return automatic == null ? new("Automatic game capture could not verify its source order.") :
                StartAutomaticGame(automatic, validate, start);
        if (source is not (AutomaticGameCaptureSource.GameWindowOnly or AutomaticGameCaptureSource.AllowDisplayFallback))
            return new("The automatic game capture source setting is invalid. Choose a source in Recording settings.");

        var window = start(CaptureEngine.MonitorBackend.GameWindowGraphics);
        if (source != AutomaticGameCaptureSource.AllowDisplayFallback || !window.WindowRefusedAndReleased)
            return new(window.Error);
        if (validate() is { } revoked) return new(revoked);
        var display = start(CaptureEngine.MonitorBackend.GameDisplayFallback);
        return display.Error == null ? new(null, window.Error) : new($"{window.Error} Display fallback failed. {display.Error}");
    }

    internal static void SetDisplayPermission(AppSettings settings, string identity, bool allowed)
    {
        if (string.IsNullOrWhiteSpace(identity)) return;
        var displays = new HashSet<string>(settings.AllowedRecordingDisplays ?? [], StringComparer.OrdinalIgnoreCase);
        if (allowed)
        {
            displays.Add(identity);
            settings.ExcludedGameDisplays = [.. (settings.ExcludedGameDisplays ?? [])
                .Where(blocked => !string.Equals(blocked, identity, StringComparison.OrdinalIgnoreCase))];
        }
        else
        {
            displays.Remove(identity);
            settings.ExcludedGameDisplays = [.. (settings.ExcludedGameDisplays ?? [])
                .Append(identity).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        settings.AllowedRecordingDisplays = [.. displays];
    }

    internal static MonitorInfo? ResolveGameDisplay(GameCaptureObservation game,
        IReadOnlyList<MonitorInfo> displays, Func<WindowOwner, string?> windowDisplay)
    {
        if (game.VerifiedTarget?.Owner != game.Owner || windowDisplay(game.Owner) is not { } device) return null;
        var display = displays.FirstOrDefault(m => StringComparer.OrdinalIgnoreCase.Equals(m.DeviceName, device));
        return display?.CaptureIdentity is { } identity ? Monitors.FindPhysicalDisplay(displays, identity) : null;
    }

    internal static bool MatchesGameActivation(CaptureActivation activation, GameCaptureObservation game,
        IReadOnlyList<MonitorInfo> displays, Func<WindowOwner, string?> windowDisplay)
    {
        if (activation.GameOwner != game.Owner || game.VerifiedTarget?.Owner != game.Owner ||
            !string.Equals(activation.GameId, game.Match.Entry?.Id, StringComparison.Ordinal)) return false;
        var display = ResolveGameDisplay(game, displays, windowDisplay);
        return display != null &&
            StringComparer.OrdinalIgnoreCase.Equals(display.CaptureIdentity, activation.Display.Identity) &&
            StringComparer.OrdinalIgnoreCase.Equals(display.DeviceName, activation.Display.Device);
    }

    internal static bool RequiresIndividualGameDisplay(CaptureEngine.MonitorBackend backend) =>
        backend is CaptureEngine.MonitorBackend.ObsGame or CaptureEngine.MonitorBackend.GameDisplayFallback or
            CaptureEngine.MonitorBackend.MonitorOnlyDuplication;

    // Retain the serialized name for backwards compatibility; exclusions now
    // veto either Personal capture mode, without granting any source permission.
    internal static bool IsDisplayExcluded(AppSettings settings, string identity) =>
        (settings.ExcludedGameDisplays ?? []).Contains(identity, StringComparer.OrdinalIgnoreCase);

    internal static bool AllowsRecordingDisplay(AppSettings settings, string identity) =>
        !string.IsNullOrWhiteSpace(identity) && !IsDisplayExcluded(settings, identity) &&
        (settings.AllowRecordingDisplaysByDefault ||
            (settings.AllowedRecordingDisplays ?? []).Contains(identity, StringComparer.OrdinalIgnoreCase));

    internal static bool TrySelectManualTarget(AppSettings settings, MonitorInfo selected, Func<AppSettings, bool> persist)
    {
        if (selected.CaptureIdentity is not { } identity || !HasExplicitDisplayPermission(settings, identity)) return false;
        var previous = (settings.RecordMonitor, settings.RecordMonitorIdentity);
        settings.RecordMonitor = selected.DeviceName;
        settings.RecordMonitorIdentity = selected.CaptureIdentity;
        try
        {
            if (persist(settings))
            {
                if (previous != (settings.RecordMonitor, settings.RecordMonitorIdentity))
                    settings.InvalidateManualDesktopIntents();
                return true;
            }
        }
        catch
        {
            (settings.RecordMonitor, settings.RecordMonitorIdentity) = previous;
            throw;
        }
        (settings.RecordMonitor, settings.RecordMonitorIdentity) = previous;
        return false;
    }

    internal static bool TryClearManualTarget(AppSettings settings, Func<AppSettings, bool> persist)
    {
        var previous = (settings.RecordMonitor, settings.RecordMonitorIdentity);
        settings.RecordMonitor = "";
        settings.RecordMonitorIdentity = null;
        try
        {
            if (persist(settings))
            {
                if (previous != (settings.RecordMonitor, settings.RecordMonitorIdentity))
                    settings.InvalidateManualDesktopIntents();
                return true;
            }
        }
        catch
        {
            (settings.RecordMonitor, settings.RecordMonitorIdentity) = previous;
            throw;
        }
        (settings.RecordMonitor, settings.RecordMonitorIdentity) = previous;
        return false;
    }

    internal static MonitorInfo? StoredManualTarget(AppSettings settings, IReadOnlyList<MonitorInfo> monitors)
    {
        // Resolve the unique physical path, not its transient GDI name.
        return Monitors.FindPhysicalDisplay(monitors, settings.RecordMonitorIdentity);
    }

    internal static MonitorInfo? ResolveManualDefault(AppSettings settings, IReadOnlyList<MonitorInfo> connected)
    {
        // Keep a valid explicit preference. Never migrate a transient GDI name
        // into a physical identity or treat broad legacy permission as consent.
        if (StoredManualTarget(settings, connected) is { CaptureIdentity: { } stored } preferred &&
            HasExplicitDisplayPermission(settings, stored))
            return preferred;

        return connected
            .Where(display => display.CaptureIdentity is { } identity &&
                HasExplicitDisplayPermission(settings, identity) &&
                Monitors.FindPhysicalDisplay(connected, identity) == display)
            .OrderByDescending(display => display.IsPrimary)
            .ThenBy(display => display.CaptureIdentity, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    // Persist a replacement only from uniquely identified, individually allowed
    // connected displays. With none eligible retain the historical preference
    // (not an active default), so reconnecting the same physical display is safe.
    internal static bool TryNormalizeManualDefault(AppSettings settings, IReadOnlyList<MonitorInfo> connected,
        Func<AppSettings, bool> persist, bool persistUnchanged = false)
    {
        var selected = ResolveManualDefault(settings, connected);
        if (selected == null || (StringComparer.OrdinalIgnoreCase.Equals(settings.RecordMonitorIdentity, selected.CaptureIdentity) &&
            StringComparer.OrdinalIgnoreCase.Equals(settings.RecordMonitor, selected.DeviceName)))
            return !persistUnchanged || persist(settings);
        return TrySelectManualTarget(settings, selected, persist);
    }

    internal static MonitorInfo? SelectMonitor(IReadOnlyList<MonitorInfo> monitors, string device, bool requireSelected)
    {
        if (!string.IsNullOrEmpty(device))
        {
            var selected = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, device, StringComparison.OrdinalIgnoreCase));
            if (selected != null || requireSelected) return selected;
        }
        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
    }
}
