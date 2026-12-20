using System.Globalization;
using System.Resources;

namespace Muninn.NativeUi;

/// <summary>
/// Strings for Settings search and jump-to-setting, in <c>SettingsSearch.resx</c>. Same contract as <see cref="UiText"/>
/// (stable keys, English fallback, a missing key shows the key and never throws, culture-aware numbers and plural
/// categories), kept as a separate catalog so the Settings page does not share a file with other workstreams.
/// </summary>
internal static class SettingsSearchText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.SettingsSearch", typeof(SettingsSearchText).Assembly);

    private static CultureInfo Ui => UiText.Culture ?? CultureInfo.CurrentUICulture;
    private static CultureInfo Formatting => UiText.Culture ?? CultureInfo.CurrentCulture;

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, Ui) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) => string.Format(Formatting, Get(key), args);

    /// <summary>Picks <c>key.&lt;category&gt;</c> for <paramref name="count"/> (falling back to <c>key.other</c>); {0} is the count.</summary>
    internal static string Plural(string key, long count, params object?[] more)
    {
        var args = new object?[more.Length + 1];
        args[0] = count;
        more.CopyTo(args, 1);
        string? text;
        try
        {
            text = Manager.GetString(key + "." + UiText.Category(Ui, count), Ui) ?? Manager.GetString(key + ".other", Ui);
        }
        catch (MissingManifestResourceException) { text = null; }
        return string.Format(Formatting, text ?? key, args);
    }

    /// <summary>A |-separated list (search synonyms, stop words) for the current language, trimmed and without blanks.</summary>
    internal static string[] List(string key) =>
        Get(key) is var value && value != key
            ? value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
}
