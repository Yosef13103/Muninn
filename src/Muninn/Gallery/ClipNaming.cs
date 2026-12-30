using System.Globalization;
using System.Text.RegularExpressions;

namespace Muninn.Gallery;

internal static partial class ClipNaming
{
    public const string DefaultTemplate = "{game}__{yyyy-MM-dd}-{HH-mm-ss} - {custom_title}";
    private const int MaxPath = 240;

    public static string Stem(string? template, string game, DateTimeOffset capture, string? title)
    {
        template = (template ?? DefaultTemplate).Trim();
        if (template.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
            template.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
            template = template[..^4];
        else if (template.EndsWith(".qclip", StringComparison.OrdinalIgnoreCase))
            template = template[..^6];
        if (string.IsNullOrWhiteSpace(template) || Tokens().Replace(template, "").IndexOfAny(['{', '}']) >= 0)
            throw new ArgumentException("Use {game}, {yyyy-MM-dd}, {HH-mm-ss}, and {custom_title} as tokens.");

        if (string.IsNullOrWhiteSpace(title))
            template = EmptyTitle().Replace(template, m =>
            {
                if (m.Index == 0 || m.Index + m.Length == template.Length) return "";
                return m.Groups[2].Length > 0 ? m.Groups[2].Value : m.Groups[1].Value;
            });

        return SafeComponent(Tokens().Replace(template, m => m.Value switch
        {
            "{game}" => game,
            "{yyyy-MM-dd}" => capture.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "{HH-mm-ss}" => capture.ToString("HH-mm-ss", CultureInfo.InvariantCulture),
            _ => title ?? "",
        }));
    }

    public static string SafeComponent(string value, int limit = 200)
    {
        const string invalid = "<>:\"/\\|?*";
        var cleaned = new string(value.Select(c => char.IsControl(c) || invalid.Contains(c) ? '_' : c).ToArray())
            .Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0 || cleaned.All(c => c is '.' or '_' or ' ')) cleaned = "Clip";
        if (Reserved().IsMatch(cleaned)) cleaned = "_" + cleaned;
        if (cleaned.Length <= limit) return cleaned;
        int end = char.IsHighSurrogate(cleaned[limit - 1]) ? limit - 1 : limit;
        string shortened = cleaned[..end].TrimEnd('.', ' ');
        return Reserved().IsMatch(shortened) ? "_" + shortened : shortened;
    }

    public static string Candidate(string directory, string stem, string extension, int ordinal = 1) =>
        Candidate(directory, stem, extension, ordinal, edited: false, part: null);

    internal static string EditedCandidate(string directory, string stem, string extension, int ordinal, int? part) =>
        Candidate(directory, stem, extension, ordinal, edited: true, part);

    private static string Candidate(string directory, string stem, string extension, int ordinal, bool edited, int? part)
    {
        string suffix = ordinal == 1 ? "" : $" ({ordinal})";
        int length = Math.Min(200, MaxPath - Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).Length
            - 1 - suffix.Length - extension.Length);
        if (length < 8) throw new IOException("Choose a shorter output directory for this clip.");
        // Preserve the Part number when a long title consumes the filename budget.
        // In unusually deep folders shorten only the decoration.
        string label = part is int n ? $" (edited part {n:00})" : edited ? " (edited)" : "";
        if (label.Length > length - 4) label = part.HasValue ? $"({part:00})" : "";
        return Path.Combine(directory, SafeComponent(stem, length - label.Length) + label + suffix + extension);
    }

    public static string AvailablePath(string directory, string stem, string extension)
    {
        for (int i = 1; ; i++)
        {
            string path = Candidate(directory, stem, extension, i);
            if (!Path.Exists(path)) return path;
        }
    }

    public static string Publish(string staged, string directory, string stem, string extension,
        Func<bool>? mayPublish = null, object? authorizationGate = null,
        Action<string, string>? move = null, Func<string, bool>? reservedName = null)
    {
        move ??= File.Move;
        for (int i = 1; ; i++)
        {
            string destination = Candidate(directory, stem, extension, i);
            // Optional catalog I/O must stay outside the recorder's publication gate.
            if (reservedName != null && !Path.Exists(destination) && reservedName(destination)) continue;
            if (authorizationGate == null)
            {
                if (TryMove(destination)) return destination;
            }
            else
            {
                lock (authorizationGate)
                    if (TryMove(destination)) return destination;
            }
        }

        bool TryMove(string destination)
        {
            bool occupied = Path.Exists(destination);
            // A collision must not carry authorization over to the next name.
            if (mayPublish?.Invoke() == false)
                throw new IOException("The recording source changed before the replay could be saved.");
            if (occupied) return false;
            try { move(staged, destination); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 80 or 183) { return false; }
            return true;
        }
    }

    // Existing recovery journals and unfinished files keep their original names.
    internal const string StagingMarker = ".muninn-tmp";
    private const string LegacyMarker = ".quickclip-tmp";
    internal const string StagingPrefix = StagingMarker + "-";
    internal const string LegacyStagingPrefix = LegacyMarker + "-";

    internal static bool ContainsStagingMarker(string path) =>
        path.Contains(StagingMarker, StringComparison.OrdinalIgnoreCase) ||
        path.Contains(LegacyMarker, StringComparison.OrdinalIgnoreCase);

    internal static bool HasStagingPrefix(string name) =>
        name.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(LegacyStagingPrefix, StringComparison.OrdinalIgnoreCase);

    internal static bool IsStagingStem(string stem, StringComparison comparison = StringComparison.Ordinal)
    {
        string prefix = stem.StartsWith(StagingPrefix, comparison) ? StagingPrefix : LegacyStagingPrefix;
        return stem.StartsWith(prefix, comparison) && Guid.TryParseExact(stem.AsSpan(prefix.Length), "N", out _);
    }

    public static string ReserveStagingPath(string directory, string extension)
    {
        var (path, stream) = OpenStagingFile(directory, extension, asynchronous: false);
        using (stream)
        {
            if (extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                MediaStagingCompression.PrepareNewFile(stream);
        }
        return path;
    }

    internal static (string Path, FileStream Stream) OpenStagingFile(string directory, string extension,
        bool asynchronous = true)
    {
        string path = Path.GetFullPath(Path.Combine(directory, $"{StagingPrefix}{Guid.NewGuid():N}{extension}"));
        // Internal publication uses a pinned volume-GUID path, not a mutable drive alias.
        // Its extended root is longer than a DOS root but represents the same directory.
        // Keep the conservative 240-character DOS-equivalent budget for user paths.
        int budgetLength = path.Length;
        string? root = Path.GetPathRoot(path);
        const string volumePrefix = @"\\?\Volume{";
        if (root != null && root.StartsWith(volumePrefix, StringComparison.OrdinalIgnoreCase) &&
            root.EndsWith(@"}\", StringComparison.Ordinal) &&
            Guid.TryParseExact(root.AsSpan(volumePrefix.Length, root.Length - volumePrefix.Length - 2), "D", out _))
            budgetLength -= root.Length - 3;
        if (budgetLength > MaxPath) throw new IOException("Choose a shorter output directory for this clip.");
        return (path, new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            asynchronous ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.SequentialScan));
    }

    [GeneratedRegex(@"\{(?:game|custom_title|yyyy-MM-dd|HH-mm-ss)\}")]
    private static partial Regex Tokens();

    [GeneratedRegex(@"([_ .-]*)\{custom_title\}([_ .-]*)")]
    private static partial Regex EmptyTitle();

    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Reserved();
}
