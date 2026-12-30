using System.Collections.Immutable;
using Muninn.Shell;

namespace Muninn.Recording;

internal enum AudioRoutingApplyResult
{
    Unchanged, Saved, Rejected, StaleDraft, UnknownFailure, SavedDeferred,
    SavedWithoutRestart, SavedPendingLayout, AppUnavailable
}

// qc_replace_audio_v1 ABI
internal enum AudioInputMode { Mute, Exact, Desktop, Selected, Mixer }
internal enum AudioReplacement { Stale, Applied, Partial, Muted }

internal sealed partial class Recorder
{
    // The muxer owns a fixed set of streams until the graph restarts.
    // Keep their identities separate from the user's latest source selections.
    private AudioSourcePlan? _outputAudio;
    private (string Key, string Title)[]? _mixerOutputs;
    private bool _refreshLiveMixer;
    internal bool AudioInputsMuted { get; private set; }
    internal bool AudioLayoutPending { get; private set; }

    internal Task<AudioRoutingApplyResult> ApplyAudioRoutingAsync(AudioRoutingPreferences baseline,
        AudioRoutingPreferences requested) => Task.Run(() =>
    {
        AudioRoutingApplyResult result;
        lock (_gate)
        {
            var settings = AppSettings.Current;
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled || _ownedFixture != null)
                return AudioRoutingApplyResult.Rejected;
            if (!AudioRoutingPreferences.Read(settings).Equivalent(baseline))
                return AudioRoutingApplyResult.StaleDraft;

            // Revoke old inputs now. Reconciliation restarts an incompatible
            // layout once existing clip saves and manual recordings are safe.
            result = ApplyAudioRouting(settings, requested, candidate => settings.TrySave(audioRouting: candidate),
                IsRunning, () => ReplaceInputs(settings), () =>
                {
                    // Only an engine that cannot confirm revocation requires shutdown.
                    StopCore(forgetGame: false);
                    Error = AppAudioUnavailable;
                });
            if (result == AudioRoutingApplyResult.SavedPendingLayout ||
                (result == AudioRoutingApplyResult.SavedDeferred && baseline.AppAudio.Enabled && !requested.AppAudio.Enabled))
                _poll?.Change(0, _pollPeriod);
        }
        try { StateChanged?.Invoke(State); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Audio, "Audio routing state notification failed", ex); }
        return result;
    });

    internal static AudioRoutingApplyResult ApplyAudioRouting(AppSettings settings,
        AudioRoutingPreferences requested, Func<AudioRoutingPreferences, bool> save,
        bool active, Func<AudioRoutingApplyResult> replace, Action failClosed, bool? appAudioSupported = null)
    {
        var before = AudioRoutingPreferences.Read(settings).Copy();
        var candidate = requested.Copy();
        if (!AudioRoutingPreferences.Valid(candidate) ||
            AudioRouting.RequiresUnavailableAppAudio(candidate.AppAudio, appAudioSupported ?? AudioRouting.AppAudioSupported))
            return AudioRoutingApplyResult.Rejected;
        if (before.Equivalent(candidate)) return AudioRoutingApplyResult.Unchanged;
        if (!save(candidate)) return AudioRoutingApplyResult.Rejected;
        if (!active) return AudioRoutingApplyResult.SavedDeferred;
        if (before.GraphEquivalent(candidate)) return AudioRoutingApplyResult.SavedWithoutRestart;

        try { return replace(); }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Could not confirm removal of previous audio sources", ex);
            failClosed();
            return AudioRoutingApplyResult.AppUnavailable;
        }
    }

    internal static bool TryRetireAudioLayout(ReplaySaveGate saves, bool manualRecording, Action retire)
    {
        if (manualRecording) return false;
        return saves.TryWithRemuxIdleVersion(_ =>
        {
            retire();
            return true;
        });
    }

    private void RetireAudioLayout()
    {
        if (_discordActive || _utilityActive != null) StopGraph();
        else _lifecycle.InvalidateGraph();
    }

    private AudioRoutingApplyResult ReplaceInputs(AppSettings settings)
    {
        long session = CaptureEngine.qc_audio_session_v1();
        if (session <= 0 || _outputAudio == null) throw new InvalidOperationException("No active audio session.");
        var previous = _runningApps;
        _runningApps = settings.AppAudio.Enabled ? settings.AppAudio : null;
        _refreshLiveMixer = false;
        var output = _outputAudio;
        bool mixerOnly = previous?.Mixer is { Enabled: true } && _runningApps?.Mixer is { Enabled: true } &&
            previous.MicrophoneId == _runningApps.MicrophoneId && !AudioLayoutPending;
        var voice = mixerOnly ? null : Volatile.Read(ref _voiceClipping);
        voice?.Disconnect();
        try
        {
            var plan = AudioSourcePlan.Create(settings, CaptureEngine.EnumMicrophones);
            var mode = plan.Apps switch
            {
                { Mixer.Enabled: true } => AudioInputMode.Mixer,
                { Empty: false } => AudioInputMode.Selected,
                { Empty: true } when output.Apps is { Empty: false } =>
                    output.Apps.Mixer is { Enabled:true } ? AudioInputMode.Mixer : AudioInputMode.Selected,
                _ => plan.Endpoints == null ? AudioInputMode.Desktop : AudioInputMode.Exact
            };
            var result = CaptureEngine.ReplaceAudio(session, mode, plan);
            if (result == AudioReplacement.Stale) throw new InvalidOperationException("Stale audio session.");
            bool pending = result != AudioReplacement.Applied || (plan.Mics.Count > 1 && plan.SeparateMics != output.SeparateMics);
            if (result != AudioReplacement.Muted && mode == AudioInputMode.Mixer && _mixerOutputs != null)
            {
                if (_runningApps?.Mixer is { Enabled: true } mixer)
                {
                    CaptureEngine.RefreshMixer(mixer, _mixerOutputs);
                    _refreshLiveMixer = true;
                    pending |= mixer.Layout().Except(_mixerOutputs).Any();
                }
                else CaptureEngine.ClearMixer();
            }
            if (result != AudioReplacement.Muted)
            {
                _runningEndpointPlan = MapLiveLanes(output, plan);
                if (voice != null) voice.Connect();
            }
            PublishAudioChange(settings, pending, result == AudioReplacement.Muted);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Audio replacement failed, silencing current inputs", ex);
            if (CaptureEngine.ReplaceAudio(session, AudioInputMode.Mute, null) != AudioReplacement.Muted) throw;
            _refreshLiveMixer = false;
            PublishAudioChange(settings, true, true);
        }
        return AudioLayoutPending ? AudioRoutingApplyResult.SavedPendingLayout : AudioRoutingApplyResult.SavedWithoutRestart;
    }

    private void PublishAudioChange(AppSettings settings, bool pending, bool muted)
    {
        ++_audioGeneration;
        AudioInputsMuted = muted;
        AudioLayoutPending = pending;
        if (muted) _runningEndpointPlan = [];
        var selected = MicrophoneIndicatorSignal.SelectedMicrophones(settings);
        _captureMicrophones = muted ? [] : _outputAudio?.Lanes != null
            ? [.. selected.Where(id => _runningEndpointPlan.Any(track => track.Enabled &&
                EndpointAudio.SameDevice(track.Flow, track.DeviceId, EndpointFlow.Microphone, id)))]
            : pending && _outputAudio?.Mics.Count == 0 ? [] : selected;
        if (_readyCapture is { } ready)
            Volatile.Write(ref _readyCapture, ready with { Microphones = _captureMicrophones });
    }

    // The native engine keeps the original encoder index. Bind meter readings
    // by identity first, then by named slot, never by the new UI list order.
    internal static ImmutableArray<EndpointTrack> MapLiveLanes(AudioSourcePlan output, AudioSourcePlan plan)
    {
        if (output.Lanes == null || plan.Lanes == null) return [];
        var lanes = output.Lanes.ToArray();
        var taken = new bool[lanes.Length];
        var remaining = plan.Lanes.ToList();
        foreach (bool byId in new[] { true, false })
        {
            foreach (var next in remaining.ToArray())
            {
                // App outputs are keyed by role or executable. Two solo apps can share a display name.
                if (!byId && output.Apps != null && next.Flow == EndpointFlow.Playback) continue;
                for (int i = 0; i < lanes.Length; i++)
                {
                    var old = lanes[i];
                    if (taken[i] || old.Flow != next.Flow) continue;
                    if (byId ? !EndpointAudio.SameDevice(old.Flow, old.DeviceId, next.Flow, next.DeviceId)
                             : old.Label != next.Label) continue;
                    taken[i] = true;
                    lanes[i] = next with { Label = old.Label };
                    remaining.Remove(next);
                    break;
                }
            }
        }
        for (int i = 0; i < lanes.Length; i++)
            if (!taken[i]) lanes[i] = lanes[i] with { Enabled = false };
        return [.. lanes];
    }
}
