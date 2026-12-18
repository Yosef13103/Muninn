namespace QuickClip.Recording;

internal enum AudioRoutingApplyResult
{
    Unchanged,
    Saved,
    Rejected,
    StaleDraft,
    Restored,
    RestoredRecorderUnavailable,
    RestoreSaveFailed,
    UnknownFailure,
    SavedDeferred,
    SavedWithoutRestart,
    WaitingForSource
}

internal sealed partial class Recorder
{
    internal Task<AudioRoutingApplyResult> ApplyAudioRoutingAsync(AudioRoutingPreferences baseline,
        AudioRoutingPreferences requested) => Task.Run(async () =>
    {
        AudioRoutingApplyResult result;
        while (true)
        {
            Task saves;
            lock (_gate)
            {
                var settings = AppSettings.Current;
                if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
                    return AudioRoutingApplyResult.Rejected;
                if (!AudioRoutingPreferences.Read(settings).Equivalent(baseline))
                    return AudioRoutingApplyResult.StaleDraft;

                // Never retire a graph while an accepted save is still using it. Wait
                // outside the recorder lock, then check both the draft and graph again.
                saves = IsRunning && !baseline.GraphEquivalent(requested)
                    ? _saveGate.WhenIdleAsync() : Task.CompletedTask;
                if (saves.IsCompleted)
                {
                    result = CommitAudioRouting(settings, requested);
                    break;
                }
            }
            await saves.ConfigureAwait(false);
        }
        try { StateChanged?.Invoke(State); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Audio, "Audio routing state notification failed", ex); }
        return result;
    });

    private AudioRoutingApplyResult CommitAudioRouting(AppSettings settings, AudioRoutingPreferences requested)
    {
        bool companion = _discordActive, manualDiscord = _discordManualRequested;
        return ApplyAudioRouting(settings, requested,
            candidate => settings.TrySave(audioRouting: candidate), IsRunning, companion,
            restart: () =>
            {
                StopCore(forgetGame: false);
                _discordManualRequested = manualDiscord && CanRequestManualDiscord(settings);
                Error = null;
                if (!settings.RecordingEnabled) return false;
                ReconcilePersonal();
                StartPolling();
                // Discord must earn a fresh asynchronous capture grant. Polling is
                // armed, but the new source is not yet confirmed to be recording.
                return Error == null && (IsRunning || companion);
            },
            failClosed: () =>
            {
                StopCore(forgetGame: false);
                Error = "Could not restore audio routing settings. Recording stopped. Review audio settings before enabling recording again.";
            });
    }

    // All arguments execute under the recorder gate in production. Kept separate
    // from the native engine so failure/rollback paths can be exercised deterministically.
    internal static AudioRoutingApplyResult ApplyAudioRouting(AppSettings settings,
        AudioRoutingPreferences requested, Func<AudioRoutingPreferences, bool> save,
        bool active, bool companion, Func<bool> restart, Action failClosed)
    {
        var before = AudioRoutingPreferences.Read(settings).Copy();
        var candidate = requested.Copy();
        if (!AudioRoutingPreferences.Valid(candidate)) return AudioRoutingApplyResult.Rejected;
        if (before.Equivalent(candidate)) return AudioRoutingApplyResult.Unchanged;
        bool needsRestart = active && !before.GraphEquivalent(candidate);
        if (!save(candidate)) return AudioRoutingApplyResult.Rejected;
        if (!active) return AudioRoutingApplyResult.SavedDeferred;
        if (!needsRestart) return AudioRoutingApplyResult.SavedWithoutRestart;
        if (TryRestart()) return companion ? AudioRoutingApplyResult.WaitingForSource : AudioRoutingApplyResult.Saved;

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
