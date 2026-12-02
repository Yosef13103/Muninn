namespace QuickClip.Recording.Obs;

// Evidence contract for a future trusted contained-module broker. These are
// in-process facts, not a settings/JSON/environment manifest or permission
// to load a DLL. The current build has no such broker or ordinary transport.
internal sealed record ObsAutomaticRuntime(string PayloadSha256, int WindowsBuild, string GraphicsIdentity)
{
    internal bool Valid => PayloadSha256 is { Length: 64 } && PayloadSha256.All(Uri.IsHexDigit) &&
        WindowsBuild >= 19045 && !string.IsNullOrWhiteSpace(GraphicsIdentity);
}

internal sealed record ObsAutomaticSource(ObsGameTarget Target, string GameId, string Executable,
    CaptureDisplay Display, ObsAutomaticRuntime Runtime);

internal sealed record ObsAutomaticQualification(ObsAutomaticSource Source,
    bool VerifiedPayload, bool ContainedInitialization, bool ExactSourceIsolation, bool VerifiedNativeCapture,
    bool OrdinaryTransportReady);

internal enum ObsAutomaticDecisionKind { Denied, Unavailable, Qualified }
internal sealed record ObsAutomaticDecision(ObsAutomaticDecisionKind Kind, string? Reason,
    ObsAutomaticQualification? Qualification = null);

internal enum ObsAutomaticHookOutcome { Failed, Started, RefusedAndReleased }
internal readonly record struct ObsAutomaticHookStart(ObsAutomaticHookOutcome Outcome, string? Error);

internal static class ObsAutomaticAdmission
{
    internal const string TransportRefusal =
        "Ordinary OBS game capture unavailable: verified contained initialization, exact-source isolation and ordinary native transport are required.";

    // No runtime provider exists in this build. Never derive this from
    // ObsTrialSession.Enabled, a portable profile, module pins or an env flag.
    internal static bool OrdinaryTransportAvailable => false;
    internal static ObsAutomaticDecision Current(AppSettings settings, CaptureActivation activation,
        GameCaptureObservation? game) =>
        Decide(settings, activation, game, ObsTrialSession.Requested, null, () => null);

    internal static ObsAutomaticDecision Decide(AppSettings settings, CaptureActivation activation,
        GameCaptureObservation? game, bool privateTrialRequested, ObsAutomaticQualification? qualification,
        Func<ObsAutomaticSource?> readCurrent)
    {
        if (!settings.RecordingEnabled || privateTrialRequested ||
            settings.AutomaticGameCaptureSource != AutomaticGameCaptureSource.Automatic)
            return Deny("Ordinary Automatic game capture is no longer selected or authorized.");
        if (activation.GameOwner is not { } owner || owner.Handle == IntPtr.Zero || owner.ThreadId == 0 ||
            owner.ProcessId is 0 or 4 || owner.Started <= 0 || game?.Owner != owner ||
            game.VerifiedTarget?.Owner != owner || string.IsNullOrWhiteSpace(activation.GameId) ||
            !string.Equals(activation.GameId, game.Match.Entry?.Id, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(game.Executable) || string.IsNullOrWhiteSpace(activation.Display.Device) ||
            string.IsNullOrWhiteSpace(activation.Display.Identity) ||
            !CaptureSourcePolicy.AllowsRecordingDisplay(settings, activation.Display.Identity))
            return Deny("The exact game owner, catalog identity or authorized physical display is unavailable.");
        // On Win11 legacy broad permission may still admit exact-window WGC,
        // but it never admits an OBS hook or a whole-display fallback.
        if (!CaptureSourcePolicy.HasExplicitDisplayPermission(settings, activation.Display.Identity))
            return Skip("OBS game capture requires individual permission for the game's display.");
        if (qualification is null)
            return Skip(TransportRefusal);
        if (!qualification.VerifiedPayload || !qualification.ContainedInitialization ||
            !qualification.ExactSourceIsolation || !qualification.VerifiedNativeCapture ||
            !qualification.OrdinaryTransportReady || !qualification.Source.Runtime.Valid)
            return Skip(TransportRefusal);

        var q = qualification.Source;
        if (q.Target.Hwnd != owner.Handle.ToInt64() || q.Target.Pid != owner.ProcessId ||
            q.Target.ProcessCreated != owner.Started || q.Target.Window.ThreadId != owner.ThreadId ||
            q.Target.Window.ThreadCreated <= 0 || q.Target.Window.ClassAtom == 0 ||
            !string.Equals(q.GameId, activation.GameId, StringComparison.Ordinal) ||
            !Same(q.Executable, game.Executable) || !Same(q.Display.Identity, activation.Display.Identity) ||
            !Same(q.Display.Device, activation.Display.Device))
            return Deny("The qualified OBS source does not match the exact authorized game activation.");

        // The trusted broker must freshly re-read the owner incarnation,
        // catalog/executable, unique physical display and verified runtime
        // closure/platform identity, not return the stored qualification.
        var current = readCurrent();
        if (current == null || current.Target != q.Target || current.GameId != q.GameId ||
            !Same(current.Executable, q.Executable) || !Same(current.Display.Identity, q.Display.Identity) ||
            !Same(current.Display.Device, q.Display.Device) || current.Runtime != q.Runtime)
            return Deny("The qualified OBS source or runtime changed before admission.");
        return new(ObsAutomaticDecisionKind.Qualified, null, qualification);
    }

    // This is the ordinary Automatic coordinator. Private trials must go
    // through their existing explicit route; they cannot supply this hook.
    // A refusal AFTER launch must explicitly attest release/no graph adopted.
    // Native WGC's WindowUnavailable flag is not an OBS refusal receipt.
    internal static GameCaptureStart Start(bool windowOptionsAvailable, Func<string?> validate,
        Func<ObsAutomaticDecision> admit, Func<ObsAutomaticQualification, ObsAutomaticHookStart> startQualifiedHook,
        Func<string?> displayRefusal, Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> startFallback,
        bool allowWindowToDisplayFallback = true)
    {
        if (validate() is { } invalid) return new(invalid);
        var decision = admit();
        if (decision.Kind == ObsAutomaticDecisionKind.Denied)
            return new(decision.Reason ?? "Ordinary OBS admission was denied.");
        string? refusal = decision.Reason;
        if (decision.Kind == ObsAutomaticDecisionKind.Qualified)
        {
            if (decision.Qualification is not { } qualification)
                return new("Ordinary OBS admission has no verified qualification.");
            if (validate() is { } changed) return new(changed);
            if (displayRefusal() is { } revoked) return new(revoked);
            var result = startQualifiedHook(qualification);
            if (result.Outcome == ObsAutomaticHookOutcome.Started && result.Error == null) return default;
            if (result.Outcome != ObsAutomaticHookOutcome.RefusedAndReleased || string.IsNullOrWhiteSpace(result.Error))
                return new(result.Error ?? "Ordinary OBS startup was not definitively refused and released.");
            refusal = result.Error;
        }
        else if (decision.Kind != ObsAutomaticDecisionKind.Unavailable || string.IsNullOrWhiteSpace(refusal))
            return new("Ordinary OBS admission returned an invalid decision.");

        if (validate() is { } lost) return new(lost, HookRefusal: refusal);
        if (windowOptionsAvailable)
        {
            var window = startFallback(CaptureEngine.MonitorBackend.GameWindowGraphics);
            if (!window.WindowRefusedAndReleased || !allowWindowToDisplayFallback)
                return new(window.Error, HookRefusal: refusal);
            if (validate() is { } changed) return new(changed, HookRefusal: refusal);
            if (displayRefusal() is { } deniedDisplay) return new(deniedDisplay, HookRefusal: refusal);
            var display = startFallback(CaptureEngine.MonitorBackend.GameDisplayFallback);
            return display.Error == null
                ? new(null, window.Error, refusal)
                : new($"{window.Error} Display fallback failed. {display.Error}", HookRefusal: refusal);
        }
        if (displayRefusal() is { } denied) return new(denied, HookRefusal: refusal);
        return new(startFallback(CaptureEngine.MonitorBackend.MonitorOnlyDuplication).Error, HookRefusal: refusal);
    }

    // Deliberately no call to ObsTrialSession.Start or StartCore(ObsGame).
    // The existing transport cannot supply an ordinary, qualified session.
    internal static ObsAutomaticHookStart StartQualified(ObsAutomaticQualification _) =>
        new(ObsAutomaticHookOutcome.Failed, TransportRefusal);

    private static bool Same(string? a, string? b) => StringComparer.OrdinalIgnoreCase.Equals(a, b);
    private static ObsAutomaticDecision Deny(string reason) => new(ObsAutomaticDecisionKind.Denied, reason);
    private static ObsAutomaticDecision Skip(string reason) => new(ObsAutomaticDecisionKind.Unavailable, reason);
}
