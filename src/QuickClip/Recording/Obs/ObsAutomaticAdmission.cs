namespace QuickClip.Recording.Obs;

// Identity values retained by the optional NT transport and its tests.
internal sealed record ObsAutomaticRuntime(string PayloadSha256, int WindowsBuild, string GraphicsIdentity)
{
    internal bool Valid => PayloadSha256 is { Length: 64 } && PayloadSha256.All(Uri.IsHexDigit) &&
        WindowsBuild >= 19045 && !string.IsNullOrWhiteSpace(GraphicsIdentity);
}
internal sealed record ObsAutomaticSource(ObsGameTarget Target, string GameId, string Executable,
    CaptureDisplay Display, ObsAutomaticRuntime Runtime);

internal static class ObsAutomaticAdmission
{
    internal static GameCaptureStart Start(AutomaticObsFallback? choice, bool windowAvailable,
        Func<string?> validate, Func<string?> displayRefusal,
        Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> start,
        Func<string?>? legacyWindowRefusal = null)
    {
        var fallback = CaptureSourcePolicy.ResolveAutomaticObsFallback(choice, windowAvailable);
        if (validate() is { } invalid) return new(invalid);
        if (displayRefusal() is { } denied)
        {
            // Migrated settings without a saved fallback may still permit the exact
            // game window on supported Windows. Never acquire OBS or the display
            // on that legacy broad grant, or fall back following revoked permission.
            if (choice != null || fallback != AutomaticObsFallback.GameWindow || legacyWindowRefusal == null)
                return new(denied);
            if ((validate() ?? legacyWindowRefusal()) is { } lost) return new(lost, HookRefusal: denied);
            var window = start(CaptureEngine.MonitorBackend.GameWindowGraphics);
            return new(window.Error, HookRefusal: denied,
                AppliedObsFallback: window.Error == null ? fallback : null);
        }
        var hook = start(CaptureEngine.MonitorBackend.ObsGame);
        if (!hook.ObsRefusedAndReleased)
            return new(hook.Error ?? (hook.ObsUnavailable ? "OBS game capture did not start." : null));

        if ((validate() ?? displayRefusal()) is { } changed) return new(changed, HookRefusal: hook.Error);
        if (!CaptureSourcePolicy.AllowsAutomaticObsFallback(fallback, windowAvailable))
            return new(hook.Error, HookRefusal: hook.Error);

        // A full-display grant permits the narrower game window first. Only a
        // definite source refusal with no adopted graph permits the next route.
        // A generic encoder/ownership failure never broadens the capture scope.
        // F8 (XI audit): ResolveAutomaticObsFallback names the FIRST permitted step.
        // A saved GameWindow choice stops there; only the unsaved default continues
        // to an individually allowed display, as AutomaticSourceNote documents and
        // Default_auto_tries_window_before_individually_allowed_display pins. The
        // explicit ObsGameHook source never reaches this method (StartRequestedObsGame).
        bool savedWindowOnly = choice == AutomaticObsFallback.GameWindow;
        if (windowAvailable)
        {
            var window = start(CaptureEngine.MonitorBackend.GameWindowGraphics);
            if (!window.WindowRefusedAndReleased || savedWindowOnly)
                return new(window.Error, HookRefusal: hook.Error,
                    AppliedObsFallback: window.Error == null ? AutomaticObsFallback.GameWindow : null);
            if ((validate() ?? displayRefusal()) is { } revoked)
                return new(revoked, HookRefusal: hook.Error);
        }
        var result = start(CaptureEngine.MonitorBackend.MonitorOnlyDuplication);
        return new(result.Error, HookRefusal: hook.Error,
            AppliedObsFallback: result.Error == null ? AutomaticObsFallback.WholeDisplay : null);
    }
}
