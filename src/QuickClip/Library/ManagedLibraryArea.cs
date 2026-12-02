using System.Text.Json;

namespace QuickClip.Library;

/// <summary>
/// The application-owned folder beneath one library root, on that root's own volume.
/// Ownership is the marker file, never the folder name: a user's folder called
/// "Muninn" stays ordinary library content and is never claimed, written or hidden.
/// </summary>
internal sealed record ManagedLibraryArea(string Root, string Name, Guid Id)
{
    internal const string PreferredName = "Muninn";
    internal const string MarkerName = ".muninn-managed-area.json";
    internal const string StagingPrefix = ".muninn-area-";
    internal const string DeletedFolder = "Deleted";
    internal const string ThumbnailFolder = "Thumbnails";
    private const string Kind = "library-managed-area";
    private const int Version = 1;
    private static readonly object ClaimGate = new();

    // Fallbacks apply only when a folder the application does not own already has the name.
    internal static readonly string[] Names =
        [PreferredName, PreferredName + " (app data)", .. Enumerable.Range(2, 7).Select(n => $"{PreferredName} (app data {n})")];

    private sealed record Marker(string Product, string Kind, int Version, Guid AreaId);

    internal string DirectoryPath => Path.Combine(Root, Name);

    internal static bool IsCandidateName(string? name) => name != null && Names.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True for a managed area itself and everything inside it. A marker that exists but
    /// cannot be read still excludes the folder; it does not permit writing into it.
    /// </summary>
    internal static bool Contains(string path)
    {
        for (string? current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            string name = Path.GetFileName(current);
            if (name.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            if (IsCandidateName(name) && HasMarker(current)) return true;
        }
        return false;
    }

    private static bool HasMarker(string directory)
    {
        try { return Path.IsPathFullyQualified(directory) && File.Exists(Path.Combine(directory, MarkerName)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>The area with this name, only when its marker proves application ownership.</summary>
    internal static ManagedLibraryArea? Open(string root, string name)
    {
        if (!IsCandidateName(name)) return null;
        string marker = Path.Combine(root, name, MarkerName);
        try
        {
            if (LibraryFiles.InspectPath(marker, directory: false) != ClipAvailability.Available) return null;
            using var handle = LibraryFiles.OpenMedia(marker);
            using var stream = new FileStream(handle, FileAccess.Read);
            if (stream.Length is < 2 or > 4096) return null;
            var value = JsonSerializer.Deserialize<Marker>(stream);
            return value is { Product: PreferredName, Kind: Kind, Version: Version } && value.AreaId != Guid.Empty
                ? new(root, name, value.AreaId) : null;
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The existing owned area. Never creates anything.</summary>
    internal static ManagedLibraryArea? Find(string root) =>
        Names.Select(name => Open(root, name)).FirstOrDefault(area => area != null);

    /// <summary>
    /// The owned area of an existing root, creating one under the first unused name. The
    /// marker is written before the folder receives its public name, so an interrupted
    /// claim never leaves an unmarked folder under a candidate name.
    /// </summary>
    internal static ManagedLibraryArea Ensure(string root)
    {
        root = LibraryFiles.RootPath(root);
        lock (ClaimGate)
        {
            if (Find(root) is { } existing) return existing;
            using var pinned = LibraryFiles.OpenSafeDirectory(root);
            string stable = LibraryFiles.StablePath(pinned);
            foreach (string name in Names)
            {
                string target = Path.Combine(root, name);
                if (LibraryFiles.InspectPath(target, directory: true) != ClipAvailability.Missing) continue;
                var id = Guid.NewGuid();
                string staging = Path.Combine(stable, StagingPrefix + id.ToString("N"));
                string marker = Path.Combine(staging, MarkerName);
                Directory.CreateDirectory(staging);
                bool published = false;
                try
                {
                    using (var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(stream, new Marker(PreferredName, Kind, Version, id));
                        stream.Flush(flushToDisk: true);
                    }
                    try { Directory.Move(staging, Path.Combine(stable, name)); published = true; }
                    catch (IOException) when (Path.Exists(target)) { continue; }
                }
                finally
                {
                    // Only the two objects created above; never a recursive delete.
                    if (!published)
                    {
                        try { File.Delete(marker); Directory.Delete(staging); }
                        catch (Exception ex) when (LibraryFiles.IsAccessError(ex))
                        { Log.Failure(DiagnosticCategory.Library, "Managed folder staging cleanup incomplete", ex); }
                    }
                }
                return Open(root, name) ?? throw new IOException("The managed library folder could not be verified.");
            }
        }
        throw new IOException("No unused name is available for the Muninn folder in this library root.");
    }

    /// <summary>Create and verify a direct child; links and redirected folders are refused.</summary>
    internal string PrepareDirectory(string leaf)
    {
        if (Open(Root, Name)?.Id != Id) throw new IOException("Managed library folder ownership changed.");
        using var pinned = LibraryFiles.OpenSafeDirectory(DirectoryPath);
        string stable = LibraryFiles.StablePath(pinned);
        string directory = Path.Combine(DirectoryPath, leaf);
        if (LibraryFiles.InspectPath(directory, directory: true) == ClipAvailability.Missing)
            Directory.CreateDirectory(Path.Combine(stable, leaf));
        using var child = LibraryFiles.OpenSafeDirectory(directory);
        if (!SavedRecordingFolders.Paths.Equals(LibraryFiles.StablePath(child), Path.Combine(stable, leaf)))
            throw new IOException("Managed library storage moved.");
        return directory;
    }
}
