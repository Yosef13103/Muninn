using System.Globalization;
using System.Resources;

namespace Muninn.NativeUi;

/// <summary>
/// Strings for game folders, tags, tag filters and montage projects, in <c>OrganizeStrings.resx</c>. Same contract
/// as <see cref="UiText"/> (stable dotted keys, whole sentences, positional placeholders, plural suffixes, the key
/// itself when missing, never throws), kept as its own catalog so library organization ships independently.
/// </summary>
internal static class OrganizeText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.OrganizeStrings", typeof(OrganizeText).Assembly);

    private static CultureInfo Ui => UiText.Culture ?? CultureInfo.CurrentUICulture;
    private static CultureInfo Formatting => UiText.Culture ?? CultureInfo.CurrentCulture;

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, Ui) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) => string.Format(Formatting, Get(key), args);

    /// <summary>Picks <c>key.&lt;category&gt;</c> for <paramref name="count"/>, falling back to <c>key.other</c>; {0} is the count, later arguments follow.</summary>
    internal static string Plural(string key, long count, params object?[] more)
    {
        string text;
        try
        {
            text = Manager.GetString(key + "." + UiText.Category(Ui, count), Ui) ??
                   Manager.GetString(key + ".other", Ui) ?? key;
        }
        catch (MissingManifestResourceException) { text = key; }
        return string.Format(Formatting, text, new object?[] { count }.Concat(more).ToArray());
    }

    /// <summary>Every key in the English source catalog, for catalog tests.</summary>
    internal static IReadOnlyCollection<string> Keys()
    {
        var set = Manager.GetResourceSet(CultureInfo.InvariantCulture, true, true);
        return set == null ? [] : set.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToArray();
    }
}
