using Muninn.Recording.Companion;

namespace Muninn.Recording;

internal sealed record DiscordConfiguration(
    bool Enabled,
    DiscordCaptureMode Mode,
    string Edition,
    bool CloakedMirror,
    DiscordCompositionOptions Composition)
{
    internal bool BorderChoiceMade { get; init; }
    internal bool ShowCaptureBorder { get; init; }

    internal static DiscordConfiguration FromSettings(AppSettings settings) => new(
        settings.DiscordCaptureEnabled,
        settings.DiscordCaptureMode,
        settings.DiscordEdition,
        settings.DiscordCloakedMirror,
        DiscordCompositionOptions.FromSettings(settings)) { BorderChoiceMade = settings.DiscordBorderChoiceMade, ShowCaptureBorder = settings.DiscordShowCaptureBorder };
}
