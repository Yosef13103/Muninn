using QuickClip.Discovery;

namespace QuickClip.Library;

/// <summary>
/// Folders hidden from the Gallery. As in QuickClip, each entry is relative and applies
/// beneath every Gallery source; files are never moved or deleted.
/// </summary>
internal static class ExcludedFolders
{
    // The library index accepts at most this many exclusions per root.
    internal const int Maximum = 128;

    internal static string Normalize(string? value)
    {
        string text = (value ?? "").Trim().Replace('/', '\\').TrimEnd('\\');
        if (text.Length == 0 || Path.IsPathRooted(text))
            throw new ArgumentException("Use a folder path relative to a Gallery source, without a drive.");
        return LibraryFiles.RelativePath(text);
    }

    /// <summary>The stored entry for a folder picked inside a configured source.</summary>
    internal static string FromFolder(AppSettings settings, string folder)
    {
        string path = CatalogPaths.LocalPath(folder) ?? throw new ArgumentException("Choose a local folder.");
        if (ManagedLibraryArea.Contains(path))
            throw new ArgumentException("The Muninn app folder is already hidden.");
        string root = SavedRecordingFolders.RootFor(settings, path)
            ?? throw new ArgumentException("Choose a folder inside the clips folder or another Gallery source.");
        if (SavedRecordingFolders.Paths.Equals(root, path))
            throw new ArgumentException("Choose a folder inside a Gallery source, not the whole source.");
        return Normalize(Path.GetRelativePath(root, path));
    }

    internal static string[] Add(string[]? current, string entry)
    {
        var values = current ?? [];
        string next = Normalize(entry);
        if (values.Any(value => Same(value, next))) return values;
        if (values.Length >= Maximum) throw new ArgumentException($"No more than {Maximum} folders can be excluded.");
        return [.. values, next];
    }

    internal static string[] Remove(string[]? current, string entry) =>
        (current ?? []).Where(value => !string.Equals(value, entry, StringComparison.Ordinal)).ToArray();

    /// <summary>The existing folders an entry currently hides, one per matching source.</summary>
    internal static string[] Hidden(AppSettings settings, string entry)
    {
        string relative;
        try { relative = Normalize(entry); }
        catch (ArgumentException) { return []; }
        return SavedRecordingFolders.Additional(settings).Prepend(settings.ClipsFolder)
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => Path.Combine(root, relative))
            .Where(path => LibraryFiles.InspectPath(path, directory: true) == ClipAvailability.Available)
            .Distinct(SavedRecordingFolders.Paths).ToArray();
    }

    private static bool Same(string stored, string normalized) =>
        stored.Trim().Replace('/', '\\').TrimEnd('\\').Equals(normalized, StringComparison.OrdinalIgnoreCase);
}
