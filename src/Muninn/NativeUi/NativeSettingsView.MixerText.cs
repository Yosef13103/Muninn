using System.Globalization;
using System.Resources;

namespace Muninn.NativeUi;

/// <summary>
/// Strings for the Settings app mixer, in <c>MixerStrings.resx</c>. Same contract as <see cref="UiText"/> (stable keys,
/// English fallback, a missing key shows the key and never throws, culture-aware numbers), in its own catalog so the
/// mixer does not share a file with other workstreams.
/// </summary>
internal static class MixerText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.MixerStrings", typeof(MixerText).Assembly);

    private static CultureInfo Ui => UiText.Culture ?? CultureInfo.CurrentUICulture;
    private static CultureInfo Formatting => UiText.Culture ?? CultureInfo.CurrentCulture;

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, Ui) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) => string.Format(Formatting, Get(key), args);

    /// <summary>English-style plural family: <c>key.one</c> for exactly one, otherwise <c>key.other</c>.</summary>
    internal static string Plural(string key, int count) => Format(count == 1 ? key + ".one" : key + ".other", count);

    /// <summary>Display name for an exact channel name (Game, Chat, Media, Aux, Solo, Off).</summary>
    internal static string Channel(string channel) => Get("mixer.channel." + channel.ToLowerInvariant());

    internal static string Level(int percent) => Format("mixer.level.value", percent);
}
