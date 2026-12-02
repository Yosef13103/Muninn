namespace QuickClip.Recording;

internal enum AudioRoutingApplyResult
{
    Unchanged,
    Saved,
    Rejected,
    CompanionBusy,
    StaleDraft,
    Restored,
    RestoredRecorderUnavailable,
    RestoreSaveFailed,
    UnknownFailure,
    SavedDeferred,
    SavedWithoutRestart,
    ConfirmationRequired
}

internal sealed partial class Recorder
{
    // Serialize the entire transaction with polling, master changes and save admission.
    // A running Discord graph requires fresh asynchronous consent evidence to restart;
    // refuse the change rather than reporting an unconfirmed replacement as successful.
    // UI snapshot only. The authoritative check is under _gate immediately
    // before persistence. A racing start/stop invalidates this generation.
    internal long? AudioRestartGeneration => IsRunning ? Volatile.Read(ref _replayGeneration) : null;

    internal Task<AudioRoutingApplyResult> ApplyAudioRoutingAsync(AudioRoutingPreferences baseline, AudioRoutingPreferences requested,
        long? confirmedGeneration = null) => Task.Run(() =>
    {
        AudioRoutingApplyResult result;
        lock (_gate)
        {
            var settings = AppSettings.Current;
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
                return AudioRoutingApplyResult.Rejected;
            if (!AudioRoutingPreferences.Read(settings).Equivalent(baseline))
                return AudioRoutingApplyResult.StaleDraft;
            result = ApplyAudioRouting(settings, requested,
                candidate => settings.TrySave(audioRouting: candidate),
                active: IsRunning, companion: _discordActive,
                restart: () =>
                {
                    StopCore(forgetGame: false);
                    Error = null;
                    if (settings.RecordingEnabled)
                    {
                        ReconcilePersonal();
                        StartPolling();
                    }
                    return IsRunning && Error == null;
                },
                failClosed: () =>
                {
                    StopCore(forgetGame: false);
                    Error = "Could not restore audio routing settings. Recording stopped; review audio settings before enabling recording again.";
                }, confirmedGeneration: confirmedGeneration, activeGeneration: _replayGeneration);
        }
        try { StateChanged?.Invoke(State); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Audio, "Audio routing state notification failed", ex); }
        return result;
    });

    // All arguments execute under the recorder gate in production. Kept separate
    // from the native engine so failure/rollback paths can be exercised deterministically.
    internal static AudioRoutingApplyResult ApplyAudioRouting(AppSettings settings,
        AudioRoutingPreferences requested, Func<AudioRoutingPreferences, bool> save,
        bool active, bool companion, Func<bool> restart, Action failClosed,
        long? confirmedGeneration = null, long activeGeneration = 0)
    {
        var before = AudioRoutingPreferences.Read(settings).Copy();
        var candidate = requested.Copy();
        if (!AudioRoutingPreferences.Valid(candidate)) return AudioRoutingApplyResult.Rejected;
        if (before.Equivalent(candidate)) return AudioRoutingApplyResult.Unchanged;
        bool needsRestart = active && !before.GraphEquivalent(candidate);
        if (needsRestart && companion) return AudioRoutingApplyResult.CompanionBusy;
        // No persistence, restart or rollback is admitted on stale or missing
        // consent, including a recording that began while a UI request queued.
        if (needsRestart && confirmedGeneration != activeGeneration)
            return AudioRoutingApplyResult.ConfirmationRequired;
        if (!save(candidate)) return AudioRoutingApplyResult.Rejected;
        if (!active) return AudioRoutingApplyResult.SavedDeferred;
        if (!needsRestart) return AudioRoutingApplyResult.SavedWithoutRestart;
        if (TryRestart()) return AudioRoutingApplyResult.Saved;

        if (!save(before))
        {
            failClosed();
            return AudioRoutingApplyResult.RestoreSaveFailed;
        }
        return TryRestart() ? AudioRoutingApplyResult.Restored : AudioRoutingApplyResult.RestoredRecorderUnavailable;

        bool TryRestart()
        {
            try { return restart(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Audio, "Audio routing graph restart failed", ex);
                return false;
            }
        }
    }
}
