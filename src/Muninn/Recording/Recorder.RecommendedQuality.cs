namespace Muninn.Recording;

internal sealed record RecordingQualityPreferences(int Resolution, int Fps, RecordingQuality Quality, string EncoderId)
{
    internal static RecordingQualityPreferences Read(AppSettings settings) =>
        new(settings.RecordResolution, settings.RecordFps, settings.RecordQuality, settings.RecordEncoder);

    internal void Write(AppSettings settings) =>
        (settings.RecordResolution, settings.RecordFps, settings.RecordQuality, settings.RecordEncoder) =
            (Resolution, Fps, Quality, EncoderId);
}

internal sealed partial class Recorder
{
    internal static RecordingPreferenceResult ChangeRecommendedQuality(AppSettings settings,
        RecordingQualityPreferences expected, RecordingQualityPreferences requested,
        RecordingQualityCheck check, bool running, Func<RecordingQualityPreferences, bool> persist)
    {
        if (running)
            return RecordingPreferenceResult.Rejected("Stop active capture before applying recommended quality.");
        if (RecordingQualityPreferences.Read(settings) != expected)
            return RecordingPreferenceResult.Rejected("Recording preferences changed; check capabilities again.");
        if (check.Recommendation != requested)
            return RecordingPreferenceResult.Rejected("Recommendation unavailable or stale; check capabilities again.");
        if (!persist(requested))
            return RecordingPreferenceResult.Rejected("Could not save recommended quality.");
        return RecordingPreferenceResult.Success;
    }

    internal async Task<RecordingPreferenceResult> SetRecommendedQualityAsync(RecordingQualityPreferences expected,
        RecordingQualityPreferences requested)
    {
        var check = await RecordingQualityCheck.ReadAsync().ConfigureAwait(false);
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
                return RecordingPreferenceResult.Rejected("Recording settings are not admitted.");
            return ChangeRecommendedQuality(AppSettings.Current, expected, requested, check, IsRunning,
                value => AppSettings.Current.TrySave(recommendedQuality: value));
        }
    }
}
