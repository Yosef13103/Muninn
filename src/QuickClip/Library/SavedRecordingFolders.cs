using QuickClip.Gallery;

namespace QuickClip.Library;

internal static class SavedRecordingFolders
{
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static string[] Additional(AppSettings settings) => Additional(settings.ClipsFolder, settings.AdditionalClipSources);

    internal static bool CanRetainPrevious(AppSettings settings) => Normalize(settings.ClipsFolder) != null;

    /// <summary>
    /// A fresh profile has no clips folder yet. Create the profile's own default (and only that) so the
    /// Gallery opens empty. Any other configured folder that is missing (removed drive, deleted share) stays
    /// unavailable instead of being recreated behind the owner's back; a failure leaves it unavailable too.
    /// </summary>
    internal static void EnsureDefaultDestination(AppSettings settings)
    {
        // Hot path (called per Gallery read and per clip): one cheap existence check when nothing is missing.
        if (string.IsNullOrWhiteSpace(settings.ClipsFolder) || Directory.Exists(settings.ClipsFolder)) return;
        try
        {
            if (Normalize(settings.ClipsFolder) is { } root && Paths.Equals(root, Normalize(AppProfile.ClipsDirectory)))
                Directory.CreateDirectory(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Failure(DiagnosticCategory.Library, "Default clips folder could not be created", ex);
        }
    }

    internal static string[] Additional(string destination, IEnumerable<string>? sources)
    {
        var result = new List<string>();
        string? primary = Normalize(destination);
        foreach (string raw in sources ?? [])
        {
            if (Normalize(raw) is not { } path ||
                primary != null && Overlaps(primary, path) || result.Any(other => Overlaps(other, path))) continue;
            result.Add(path);
        }
        return result.ToArray();
    }

    /// <summary>The configured library root holding this path; the most specific one when several do.</summary>
    internal static string? RootFor(AppSettings settings, string path) =>
        Additional(settings).Prepend(Normalize(settings.ClipsFolder)).OfType<string>()
            .Where(root => LibraryFiles.Within(path, root))
            .OrderByDescending(root => root.Length).FirstOrDefault();

    internal static (string Destination, string[] Sources) PlanChange(AppSettings settings, string destination, bool keepPrevious = true)
    {
        string next = RequireAvailable(destination);
        if (Paths.Equals(next, Normalize(settings.ClipsFolder)))
            return (next, Additional(settings));
        var sources = Additional(settings).Where(path => !Paths.Equals(path, next)).ToArray();
        if (keepPrevious)
        {
            if (Normalize(settings.ClipsFolder) is not { } previous)
                throw new ArgumentException("The current destination cannot be retained as a safe Gallery source.");
            sources = [.. sources, previous];
        }
        if (sources.Any(path => Overlaps(path, next)))
            throw new ArgumentException("Choose a destination outside the existing Gallery sources. Nested folders can count the same recordings twice.");
        return (next, sources);
    }

    internal static string[] PlanAdd(AppSettings settings, string directory)
    {
        string path = RequireAvailable(directory);
        var sources = Additional(settings);
        if (sources.Contains(path, Paths) || Paths.Equals(path, Normalize(settings.ClipsFolder))) return sources;
        if (Normalize(settings.ClipsFolder) is { } primary && Overlaps(path, primary) ||
            sources.Any(root => Overlaps(path, root)))
            throw new ArgumentException("Choose a folder outside the current destination and existing Gallery sources.");
        return [.. sources, path];
    }

    private static string RequireAvailable(string directory)
    {
        string path = LibraryFiles.RootPath(directory);
        if (LibraryFiles.InspectPath(path, directory: true) != ClipAvailability.Available)
            throw new ArgumentException("Choose an available local folder. Linked and offline folders cannot be added.");
        return path;
    }

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return LibraryFiles.RootPath(path); }
        catch (ArgumentException) { return null; }
    }

    private static bool Overlaps(string a, string b) => LibraryFiles.Within(a, b) || LibraryFiles.Within(b, a);

    internal static bool ContainsMedia(AppSettings settings, string path) =>
        !ClipLibrary.IsMomentsPath(path) && Additional(settings).Prepend(settings.ClipsFolder)
            .Any(root => LibraryFiles.Within(path, root) &&
                !LibraryFiles.IsExcluded(root, path, [.. settings.LibraryExclusions ?? []]));
}
