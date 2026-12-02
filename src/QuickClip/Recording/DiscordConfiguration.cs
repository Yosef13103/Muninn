using QuickClip.Recording.Companion;

namespace QuickClip.Recording;

internal sealed record DiscordConfiguration(
    bool Enabled,
    DiscordCaptureMode Mode,
    string Edition,
    bool CloakedMirror,
    DiscordCompositionOptions Composition)
{
    internal static DiscordConfiguration FromSettings(AppSettings settings) => new(
        settings.DiscordCaptureEnabled,
        settings.DiscordCaptureMode,
        settings.DiscordEdition,
        settings.DiscordCloakedMirror,
        DiscordCompositionOptions.FromSettings(settings));
}
