namespace QuickClip.Web;

/// <summary>Only canonical, session-scoped image URLs. No filesystem routing.</summary>
internal static class WebThumbnailRoute
{
    internal const string Capability = "media.thumbnail";
    internal const string FilmstripCapability = "media.filmstrip";
    internal const int FilmstripFrames = 8;
    internal const string Host = "muninn-media.invalid";
    private const string Origin = "https://" + Host;
    private const string Prefix = "/media/thumbnail/";
    internal static bool IsWidth(int width) => width is 480 or 720 or 960;
    internal static string Url(string id, int width) => $"{Origin}{Prefix}{id}/{width}.jpg";
    internal static bool IsRoute(Uri uri) => string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase);
    internal static bool TryParseFilmstrip(string raw, out string id, out int sample)
    {
        id = ""; sample = -1;
        const string prefix = Origin + "/media/filmstrip/";
        if (!raw.StartsWith(prefix, StringComparison.Ordinal) || raw.Length != prefix.Length + 40) return false;
        string[] parts = raw[prefix.Length..].Split('/');
        if (parts.Length != 2 || parts[0].Length != 34 || !parts[0].StartsWith("m_", StringComparison.Ordinal) ||
            parts[0].AsSpan(2).ContainsAnyExcept("0123456789abcdef") || parts[1].Length != 5 ||
            !parts[1].EndsWith(".jpg", StringComparison.Ordinal) || parts[1][0] is < '0' or > '7') return false;
        id = parts[0]; sample = parts[1][0] - '0';
        return true;
    }

    internal static bool TryParse(string raw, out string id, out int width)
    {
        id = "";
        width = 0;
        if (raw.Length > 160 || !raw.StartsWith(Origin + Prefix, StringComparison.Ordinal)) return false;
        string tail = raw[(Origin.Length + Prefix.Length)..];
        string[] parts = tail.Split('/');
        if (parts.Length != 2 || parts[0].Length != 34 || !parts[0].StartsWith("m_", StringComparison.Ordinal) ||
            parts[0].AsSpan(2).ContainsAnyExcept("0123456789abcdef")) return false;
        width = parts[1] switch { "480.jpg" => 480, "720.jpg" => 720, "960.jpg" => 960, _ => 0 };
        if (width == 0) return false;
        id = parts[0];
        return true;
    }
}
