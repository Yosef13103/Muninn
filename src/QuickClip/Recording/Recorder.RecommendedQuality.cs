using QuickClip.Media;

namespace QuickClip.Recording;

internal sealed record RecordingQualityPreferences(int Resolution, int Fps, RecordingQuality Quality, string EncoderId)
{
    internal static RecordingQualityPreferences Read(AppSettings settings) =>
        new(settings.RecordResolution, settings.RecordFps, settings.RecordQuality, settings.RecordEncoder);

    internal void Write(AppSettings settings) =>
        (settings.RecordResolution, settings.RecordFps, settings.RecordQuality, settings.RecordEncoder) =
            (Resolution, Fps, Quality, EncoderId);

    internal static RecordingQualityPreferences? Recommend(RecordingEncoderCapabilities capabilities)
    {
        if (!capabilities.Probed) return null;
        var available = capabilities.Choices.Where(c => c.Available && c.Id.Length > 0)
            .Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var encoder = RecordingPresets.DefaultEncoder(available);
        if (encoder == null) return null;
        // Availability is evidence of a bounded encoder probe, not sustained throughput.
        bool mediaFoundation = encoder.Id.EndsWith("_mf", StringComparison.Ordinal);
        return new(mediaFoundation ? 720 : 1080, 30, RecordingQuality.Medium, encoder.Id);
    }

    internal string Reason => EncoderId.EndsWith("_mf", StringComparison.Ordinal)
        ? "A Windows hardware encoder is available. Start conservatively at 720p / 30 fps."
        : "A direct GPU encoder is available. Start conservatively at 1080p / 30 fps.";
}

internal sealed partial class Recorder
{
    internal static RecordingPreferenceResult ChangeRecommendedQuality(AppSettings settings,
        RecordingQualityPreferences expected, RecordingQualityPreferences requested,
        RecordingEncoderCapabilities capabilities, bool running, Func<RecordingQualityPreferences, bool> persist)
    {
        if (settings.RecordingEnabled || running)
            return RecordingPreferenceResult.Rejected("Turn Instant Replay off before applying recommended quality.");
        if (RecordingQualityPreferences.Read(settings) != expected)
            return RecordingPreferenceResult.Rejected("Recording preferences changed; check capabilities again.");
        if (RecordingQualityPreferences.Recommend(capabilities) != requested)
            return RecordingPreferenceResult.Rejected("Recommendation unavailable or stale; check capabilities again.");
        if (!persist(requested))
            return RecordingPreferenceResult.Rejected("Could not save recommended quality.");
        return RecordingPreferenceResult.Success;
    }

    internal async Task<RecordingPreferenceResult> SetRecommendedQualityAsync(RecordingQualityPreferences expected,
        RecordingQualityPreferences requested)
    {
        var capabilities = await ReadEncoderCapabilitiesAsync().ConfigureAwait(false);
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
                return RecordingPreferenceResult.Rejected("Recording settings are not admitted.");
            return ChangeRecommendedQuality(AppSettings.Current, expected, requested, capabilities, IsRunning,
                value => AppSettings.Current.TrySave(recommendedQuality: value));
        }
    }
}
