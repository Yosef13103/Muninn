using QuickClip.Recording;

namespace QuickClip.Discovery;

internal sealed record GameRecordingPreset(string Id, string Name, int Resolution, RecordingQuality Quality)
{
    internal const int FrameRate = 60;
    internal static IReadOnlyList<GameRecordingPreset> All { get; } =
    [
        new("performance", "Performance", 720, RecordingQuality.Medium),
        new("balanced", "Balanced", 1080, RecordingQuality.High),
        new("quality", "Quality", 0, RecordingQuality.Ultra)
    ];

    internal string Description => $"{(Resolution == 0 ? "Source size" : $"{Resolution}p")} · {FrameRate} fps";

    internal GameRecordingPolicy Apply(GameRecordingPolicy policy) =>
        policy with { ResolutionShortSide = Resolution, Fps = FrameRate, Quality = Quality };

    internal bool Matches(GameRecordingPolicy? policy) =>
        policy?.ResolutionShortSide == Resolution && policy.Fps == FrameRate && policy.Quality == Quality;
}
