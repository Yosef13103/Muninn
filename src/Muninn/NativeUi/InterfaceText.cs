using System.Globalization;
using System.Resources;

namespace Muninn.NativeUi;

/// <summary>
/// Native interface copy in <c>InterfaceStrings.resx</c>, moved here from literals as it is edited. Same contract as
/// <see cref="UiText"/>: stable keys, English fallback, culture-aware formatting, and a missing key shows the key and
/// never throws.
/// </summary>
internal static class InterfaceText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.InterfaceStrings", typeof(InterfaceText).Assembly);

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, UiText.Culture ?? CultureInfo.CurrentUICulture) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) =>
        string.Format(UiText.Culture ?? CultureInfo.CurrentCulture, Get(key), args);
}
