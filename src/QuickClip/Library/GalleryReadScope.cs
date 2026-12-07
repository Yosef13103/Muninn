using QuickClip.Discovery;
using QuickClip.Gallery;
using System.Text.Json;

namespace QuickClip.Library;

/// <summary>Snapshot of configured read authority, not historically registered roots.
/// Check membership before filesystem inspection; preserve old catalog identities.</summary>
internal sealed class GalleryReadScope
{
    private readonly string[] roots;
    private readonly string[] exclusions;
    private readonly Func<bool>? stillCurrent;
    internal string[] RootKeys { get; }

    internal GalleryReadScope(IEnumerable<string> roots, IEnumerable<string>? exclusions = null, Func<bool>? stillCurrent = null)
    {
        this.roots = roots.Select(CatalogPaths.LocalPath).OfType<string>()
            .Distinct(SavedRecordingFolders.Paths).ToArray();
        this.exclusions = (exclusions ?? []).ToArray();
        this.stillCurrent = stillCurrent;
        RootKeys = this.roots.Select(LibraryFiles.PathKey).ToArray();
    }

    // No filesystem probes in this key.
    internal static string PolicyKey(AppSettings settings) =>
        JsonSerializer.Serialize(new { settings.EnableLibraryIndex, settings.ClipsFolder,
            settings.AdditionalClipSources, settings.LibraryExclusions });

    internal static GalleryReadScope ForSettings(AppSettings settings, Func<AppSettings>? current = null)
    {
        var policy = PolicyKey(settings);
        return new(settings.EnableLibraryIndex
            ? SavedRecordingFolders.Additional(settings).Prepend(settings.ClipsFolder) : [],
            settings.LibraryExclusions, current == null ? null : () => PolicyKey(current()) == policy);
    }

    internal void RequireCurrent()
    {
        if (stillCurrent?.Invoke() == false)
            throw new LibraryConflictException("Library sources changed. Refresh and try again.");
    }

    internal bool AllowsRoot(string root) => roots.Contains(root, SavedRecordingFolders.Paths);

    private bool AllowsWithin(string root, string path)
    {
        if (!AllowsRoot(root) || CatalogPaths.LocalPath(path) is not { } normalized ||
            !SavedRecordingFolders.Paths.Equals(normalized, path) ||
            !LibraryFiles.Within(path, root) || ClipLibrary.IsMomentsPath(path)) return false;
        string relative = Path.GetRelativePath(root, path);
        return !exclusions.Any(excluded =>
            LibraryFiles.Within(relative, excluded.Trim().Replace('/', '\\').TrimEnd('\\')));
    }

    internal bool AllowsPublic(string root, string path) =>
        AllowsWithin(root, path) && LibraryFiles.EligibleFile(path) &&
        !LibraryFiles.IsExcluded(root, path, [.. exclusions]);

    internal bool AllowsPublic(string path) => roots.Any(root => AllowsPublic(root, path));

    // Catalog-bound playback/retained sources may live in private app folders.
    // Existing exact receipt validation still governs their identity.
    internal bool AllowsDependency(string path) => roots.Any(root => AllowsWithin(root, path));

    internal bool AllowsRecovery(ReplayStorageJournal.Intent intent) =>
        intent.Moves is { Length: > 0 } && ReplayStorageJournal.PlacementMoves(intent).All(move =>
            move?.Source != null && AllowsWithin(move.Root, move.Source.Path) &&
            AllowsWithin(move.Root, move.Destination)) &&
        (intent.FolderMoves == null || intent.FolderMoves.Select((entry, i) => (entry, i)).All(x =>
            x.entry.Remux is not { } remux ||
            AllowsWithin(intent.Moves[x.i].Root, remux.Original.Path) &&
            AllowsWithin(intent.Moves[x.i].Root, remux.Destination) &&
            AllowsWithin(intent.Moves[x.i].Root, remux.Retained.Path)));
}
