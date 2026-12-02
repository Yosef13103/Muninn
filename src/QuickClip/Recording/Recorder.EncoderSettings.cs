using QuickClip.Media;

namespace QuickClip.Recording;

internal sealed record RecordingEncoderPreferences(string EncoderId, CaptureEngine.NvencSpeed Preset)
{
    internal static RecordingEncoderPreferences Read(AppSettings settings) =>
        new(settings.RecordEncoder, settings.NvencPreset);

    internal void Write(AppSettings settings) =>
        (settings.RecordEncoder, settings.NvencPreset) = (EncoderId, Preset);
}

internal sealed record RecordingEncoderChoice(string Id, string Label, bool Available);
internal sealed record RecordingEncoderCapabilities(RecordingEncoderPreferences Saved,
    IReadOnlyList<RecordingEncoderChoice> Choices, bool Probed, string? ResolvedGlobalEncoder,
    string? ActiveEncoder, string? Message)
{
    internal bool NvencPresetAvailable =>
        ResolvedGlobalEncoder?.EndsWith("_nvenc", StringComparison.Ordinal) == true &&
        Choices.Any(x => x.Id == Saved.EncoderId && x.Available);

    internal static RecordingEncoderCapabilities Create(RecordingEncoderPreferences saved,
        IReadOnlySet<string>? available, string? active)
    {
        string? automatic = available == null ? null : RecordingPresets.DefaultEncoder(available)?.Id;
        bool exactAvailable = available != null && RecordingPresets.RecordingEncoderOrder.Contains(saved.EncoderId)
            && available.Contains(saved.EncoderId);
        string? resolved = exactAvailable ? saved.EncoderId : automatic;
        var rows = new List<RecordingEncoderChoice> { new("", "Automatic", automatic != null) };
        foreach (string id in RecordingPresets.RecordingEncoderOrder)
            rows.Add(new(id, VideoEncoders.Find(id)!.Label, available?.Contains(id) == true));
        if (!string.IsNullOrEmpty(saved.EncoderId) && rows.All(x => x.Id != saved.EncoderId))
            rows.Add(new(saved.EncoderId, "Previously selected encoder (unsupported)", false));
        string? message = available == null ? "Encoder capabilities have not been checked."
            : automatic == null ? "No supported recording encoder is available."
            : !string.IsNullOrEmpty(saved.EncoderId) && !exactAvailable
                ? "Saved encoder unavailable; automatic fallback is used for global recording."
                : null;
        return new(saved, rows.AsReadOnly(), available != null, resolved, active, message);
    }
}

internal sealed record RecordingPreferenceResult(bool Accepted, string? Message = null)
{
    internal static RecordingPreferenceResult Rejected(string message) => new(false, message);
    internal static RecordingPreferenceResult Success { get; } = new(true);
}

internal sealed partial class Recorder
{
    private string? _activeEncoderId;

    internal async Task<RecordingEncoderCapabilities> ReadEncoderCapabilitiesAsync()
    {
        if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
            return RecordingEncoderCapabilities.Create(RecordingEncoderPreferences.Read(AppSettings.Current), null, null);
        var available = CaptureEngine.IsAvailable ? await VideoEncoders.GetAvailableAsync().ConfigureAwait(false) : null;
        lock (_gate)
            return RecordingEncoderCapabilities.Create(RecordingEncoderPreferences.Read(AppSettings.Current),
                available, IsRunning ? _activeEncoderId : null);
    }

    internal Task<RecordingPreferenceResult> SetEncoderPreferencesAsync(RecordingEncoderPreferences expected,
        RecordingEncoderPreferences requested) => Task.Run(() =>
    {
        if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
            return RecordingPreferenceResult.Rejected("Recording settings are not admitted.");
        // Probe outside the recorder gate; never delay Discord evidence renewal.
        var available = expected != requested && CaptureEngine.IsAvailable
            ? VideoEncoders.GetAvailableAsync().GetAwaiter().GetResult() : null;
        RecordingPreferenceResult result;
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
                return RecordingPreferenceResult.Rejected("Recording settings are not admitted.");
            var settings = AppSettings.Current;
            bool wasRunning = IsRunning;
            bool manualDiscord = _discordManualRequested;
            bool restartAttempted = false;
            result = ChangeEncoderPreferences(settings, expected, requested, available,
                next => settings.TrySave(encoder: next), () =>
                {
                    if (!restartAttempted && IsRunning && _activeVideoOptions is { } active && available != null)
                    {
                        var policy = _lifecycle.Mode == RecordingMode.GameTriggered
                            ? RecordingVideoOptions.LoadPolicy(_sessionGameId, settings) : null;
                        var next = RecordingVideoOptions.Resolve(settings, policy);
                        if (!EncoderGraphNeedsRestart(active, _activeEncoderId, next, available,
                                policy?.EncoderId is { Length: > 0 }))
                            return null;
                    }
                    restartAttempted = true;
                    StopCore(forgetGame: false);
                    _discordManualRequested = manualDiscord && CanRequestManualDiscord(settings);
                    Error = null;
                    ReconcilePersonal();
                    if (settings.RecordingEnabled) StartPolling();
                    return State.Error;
                }, () => StopCore(forgetGame: false), wasRunning);
            if (result.Accepted && settings.RecordingEnabled && !IsRunning)
                result = new(true, "Encoder preference saved; waiting for an authorized recording source.");
            else if (result.Accepted && wasRunning && !restartAttempted)
                result = new(true, "Encoder preference saved; the active recording does not require a restart.");
            else if (!result.Accepted && restartAttempted && !IsRunning && _poll == null)
                Error = result.Message;
        }
        StateChanged?.Invoke(State);
        return result;
    });

    internal static bool EncoderGraphNeedsRestart(RecordingVideoOptions active, string? actualEncoder,
        RecordingVideoOptions next, IReadOnlySet<string> available, bool exactOverride)
    {
        string? selected = next.SelectEncoder(available, exactOverride);
        return selected == null || selected != actualEncoder ||
            (selected.EndsWith("_nvenc", StringComparison.Ordinal) && active.NvencPreset != next.NvencPreset);
    }

    // Off or merely armed recorders stay off/armed; their next graph reads the preference.
    internal static RecordingPreferenceResult ChangeEncoderPreferences(AppSettings settings,
        RecordingEncoderPreferences expected, RecordingEncoderPreferences requested,
        IReadOnlySet<string>? available, Func<RecordingEncoderPreferences, bool> persist,
        Func<string?> apply, Action stop, bool activeGraph)
    {
        var before = RecordingEncoderPreferences.Read(settings);
        if (before != expected) return RecordingPreferenceResult.Rejected("Settings changed; refresh before applying.");
        if (requested == before) return RecordingPreferenceResult.Success;
        if (requested.EncoderId == null || !Enum.IsDefined(requested.Preset) || available == null ||
            (requested.EncoderId.Length == 0 ? RecordingPresets.DefaultEncoder(available) == null :
                !RecordingPresets.RecordingEncoderOrder.Contains(requested.EncoderId) || !available.Contains(requested.EncoderId)))
            return RecordingPreferenceResult.Rejected("Choose an available recording encoder and valid preset.");
        var capability = RecordingEncoderCapabilities.Create(requested, available, null);
        if (requested.Preset != before.Preset && !capability.NvencPresetAvailable)
            return RecordingPreferenceResult.Rejected("The speed preset applies only to NVIDIA NVENC.");
        if (!persist(requested))
            return RecordingPreferenceResult.Rejected("Could not save encoder preferences; previous settings retained.");
        if (!settings.RecordingEnabled || !activeGraph) return RecordingPreferenceResult.Success;

        string? error;
        try { error = apply(); }
        catch (Exception ex)
        {
            Log.Essential(DiagnosticCategory.Settings, "Encoder reconfiguration failed", ex);
            error = "Could not reconfigure the recorder.";
        }
        if (error == null) return RecordingPreferenceResult.Success;
        // If the durable rollback fails, never pretend the old preference was
        // restored. Stop the graph and expose the actually committed preference.
        bool restored = false;
        try
        {
            restored = RecordingEncoderPreferences.Read(settings) == requested && persist(before);
        }
        catch (Exception ex) { Log.Essential(DiagnosticCategory.Settings, "Encoder rollback persistence failed", ex); }
        if (restored)
        {
            try
            {
                if (apply() == null)
                    return RecordingPreferenceResult.Rejected("Encoder change failed; previous settings restored. " + error);
            }
            catch (Exception ex) { Log.Essential(DiagnosticCategory.Settings, "Encoder rollback restart failed", ex); }
            stop();
            return RecordingPreferenceResult.Rejected("Previous encoder settings restored, but recording could not restart.");
        }
        stop();
        return RecordingPreferenceResult.Rejected("Encoder change failed and rollback could not be saved. Recording stopped; review the saved selection.");
    }
}
