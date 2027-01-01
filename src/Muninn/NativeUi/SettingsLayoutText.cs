using System.Globalization;
using System.Resources;

namespace Muninn.NativeUi;

/// <summary>
/// Strings for the A2 Settings layout and the setup sentence, in <c>SettingsLayout.resx</c>. Same contract as
/// <see cref="SettingsSearchText"/>: stable keys, English fallback, and a missing key shows the key and never throws.
/// </summary>
internal static class SettingsLayoutText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.SettingsLayout", typeof(SettingsLayoutText).Assembly);

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, UiText.Culture ?? CultureInfo.CurrentUICulture) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) =>
        string.Format(UiText.Culture ?? CultureInfo.CurrentCulture, Get(key), args);
}
