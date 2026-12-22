using System.Globalization;
using System.Resources;

namespace Muninn.NativeUi;

/// <summary>
/// Strings for the live recording controls, in <c>RecordingStrings.resx</c>. Same contract as <see cref="UiText"/>
/// (stable keys, English fallback, a missing key shows the key and never throws, culture-aware numbers), in its own
/// catalog so the capture pill does not share a file with other workstreams.
/// </summary>
internal static class RecordingText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.RecordingStrings", typeof(RecordingText).Assembly);

    private static CultureInfo Ui => UiText.Culture ?? CultureInfo.CurrentUICulture;
    private static CultureInfo Formatting => UiText.Culture ?? CultureInfo.CurrentCulture;

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, Ui) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) => string.Format(Formatting, Get(key), args);
}
