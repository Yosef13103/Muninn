using System.Globalization;
using System.Resources;

namespace Muninn.NativeUi;

/// <summary>
/// Localization foundation for the native shell. Strings live in <c>Strings.resx</c> (English source, the fallback for
/// every culture) and are addressed by stable keys; a translation is a <c>Strings.&lt;culture&gt;.resx</c> that keeps the
/// same keys and placeholders. Plural keys carry a category suffix (<c>.one</c>, <c>.other</c>, ...). Numbers, dates and
/// sizes are formatted with the current culture. A missing key shows the key itself and never throws, so a gap is
/// visible in review instead of crashing a window. Migration is incremental: only keys that exist here are looked up.
/// </summary>
internal static class UiText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.Strings", typeof(UiText).Assembly);

    /// <summary>Test seam: the UI culture strings are read in. Null means the thread's current UI culture.</summary>
    internal static CultureInfo? Culture { get; set; }

    private static CultureInfo Ui => Culture ?? CultureInfo.CurrentUICulture;
    private static CultureInfo Format_ => Culture ?? CultureInfo.CurrentCulture;

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, Ui) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) => string.Format(Format_, Get(key), args);

    /// <summary>Picks <c>key.&lt;category&gt;</c> for <paramref name="count"/>, falling back to <c>key.other</c>; {0} is the count.</summary>
    internal static string Plural(string key, long count, params object?[] more)
    {
        var args = new object?[more.Length + 1];
        args[0] = count;
        more.CopyTo(args, 1);
        string category = Category(Ui, count);
        string text = Manager.GetString(key + "." + category, Ui) ?? Manager.GetString(key + ".other", Ui) ?? key;
        return string.Format(Format_, text, args);
    }

    /// <summary>The CLDR cardinal category for the integer <paramref name="count"/>. Only the rules the shipped catalogs need.</summary>
    internal static string Category(CultureInfo culture, long count)
    {
        // English and the other one/other languages. Languages with more categories add their own case here.
        return culture.TwoLetterISOLanguageName switch
        {
            "ja" or "zh" or "ko" or "vi" or "th" => "other",
            "fr" or "pt" => count is 0 or 1 ? "one" : "other",
            _ => count == 1 ? "one" : "other",
        };
    }
}
