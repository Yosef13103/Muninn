using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;
using QuickClip.Library;
using QuickClip.Recording;
using QuickClip.Media;
using QuickClip.Shell;

namespace QuickClip.Gallery;

/// <summary>A montage project: a folder of clips in the order they play, plus an optional music track.</summary>
public sealed class Project
{
    internal Project(string folder)
    {
        Folder = folder;
        // Bind this in-memory project to the directory actually selected at load/create.
        // Later mapped-drive changes must not silently redirect project.json writes.
        using var handle = LibraryFiles.OpenSafeDirectory(folder);
        StableDirectory = LibraryFiles.StablePath(handle);
        DirectoryIdentity = LibraryFiles.ReadStamp(handle).Identity
            ?? throw new IOException("The project's directory identity is unavailable.");
    }

    internal bool RecoveredMemberOperation { get; set; }
    internal string StableDirectory { get; }
    internal string DirectoryIdentity { get; }
    public string Folder { get; }
    public string Name => Path.GetFileName(Folder);
    /// <summary>Clip files, in play order.</summary>
    public List<string> Clips { get; } = [];
    /// <summary>The music file (kept in the project's Music folder), or null.</summary>
    public string? Music { get; set; }

    public string MusicFolder => Path.Combine(Folder, "Music");
    public string ExportsFolder => Path.Combine(Folder, "Exports");
}

internal sealed record ProjectSummary(string Name, string Folder, int ClipCount);

/// <summary>
/// Projects live in "Projects" inside the clips folder, one folder each, with the order and music in project.json.
/// Clips are hard links to the gallery's files when they're on the same drive (no extra space, and deleting one
/// name leaves the other), otherwise copies.
/// </summary>
internal static class ProjectLibrary
{
    public const string FolderName = "Projects";
    private const string FileName = "project.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // File names, relative to the project folder (and its Music folder).
    private sealed record Saved(List<string>? Clips, string? Music);

    public static string Root(string clipsFolder) => Path.Combine(clipsFolder, FolderName);

    public static List<ProjectSummary> List(string clipsFolder)
    {
        string root = Root(clipsFolder);
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateDirectories(root)
            .Select(d => new ProjectSummary(Path.GetFileName(d), d, ClipFiles(d).Count()))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static Project Load(string folder)
    {
        var project = new Project(folder);
        Saved? saved = null;
        try
        {
            string file = Path.Combine(folder, FileName);
            if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file), Json);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library, "Reading a project failed", ex);
        }

        // The saved order first; clips put in the folder some other way go after it, oldest first.
        var files = ClipFiles(folder).ToList();
        foreach (var name in saved?.Clips ?? [])
        {
            var match = files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
            if (match == null) continue;
            project.Clips.Add(match);
            files.Remove(match);
        }
        project.Clips.AddRange(files.OrderBy(File.GetCreationTime));

        if (saved?.Music is { } music && music == Path.GetFileName(music) &&
            File.Exists(Path.Combine(project.MusicFolder, music)))
            project.Music = Path.Combine(project.MusicFolder, music);
        return project;
    }

    // Native workspace must not turn an unreadable saved order or soundtrack
    // into an apparently valid project. Keep the tolerant legacy loader for
    // its existing consumers, and allow directory-order import only when
    // project.json is genuinely absent.
    internal static Project LoadVerified(Project project)
    {
        using var directory = LibraryFiles.OpenSafeDirectory(project.Folder);
        if (LibraryFiles.ReadStamp(directory).Identity != project.DirectoryIdentity ||
            LibraryFiles.StablePath(directory) != project.StableDirectory)
            throw new IOException("The project folder changed. Reopen it.");
        string metadata = Path.Combine(project.Folder, FileName);
        Saved? saved = null;
        var state = LibraryFiles.InspectPath(metadata, false);
        if (state != ClipAvailability.Missing)
        {
            if (state != ClipAvailability.Available)
                throw new IOException("Project metadata is unavailable or linked; saved metadata was retained.");
            try
            {
                using var handle = LibraryFiles.OpenMedia(metadata);
                if (!string.Equals(Path.GetDirectoryName(LibraryFiles.StablePath(handle))?.TrimEnd(Path.DirectorySeparatorChar),
                    project.StableDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Project metadata belongs to another folder.");
                long length = RandomAccess.GetLength(handle);
                if (length is < 1 or > 1048576)
                    throw new IOException("Project metadata has an invalid size.");
                using var stream = new FileStream(handle, FileAccess.Read);
                byte[] bytes = new byte[(int)length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1) throw new IOException("Project metadata changed while reading.");
                using var doc = JsonDocument.Parse(DecodeMetadata(bytes));
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException("Expected a project object.");
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in doc.RootElement.EnumerateObject())
                    if ((property.Name.Equals("clips", StringComparison.OrdinalIgnoreCase) ||
                         property.Name.Equals("music", StringComparison.OrdinalIgnoreCase)) &&
                        (!names.Add(property.Name) || property.Name is not ("clips" or "music")))
                        throw new JsonException("Ambiguous project fields.");
                saved = doc.RootElement.Deserialize<Saved>(Json) ?? throw new JsonException("Empty project.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
            { throw new IOException("Project metadata could not be read safely; saved metadata was retained.", ex); }
        }

        var files = ClipFiles(project.Folder).ToList();
        var order = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in saved?.Clips ?? [])
        {
            if (!QuickClip.Discovery.CatalogPaths.SafeLeaf(name) || !ClipLibrary.IsClipFile(name!) || !order.Add(name!))
                throw new IOException("Saved project order is invalid or ambiguous; saved metadata was retained.");
            var matches = files.Where(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || LibraryFiles.InspectPath(matches[0], false) != ClipAvailability.Available)
                throw new IOException("A saved project clip is missing, linked or unavailable; saved metadata was retained.");
            project.Clips.Add(matches[0]);
            files.Remove(matches[0]);
        }
        // Preserve original external additions and oldest-first fallback.
        // Reject unsafe entries before consulting their timestamps.
        foreach (var file in files)
            if (LibraryFiles.InspectPath(file, false) != ClipAvailability.Available)
                throw new IOException("A project clip is unavailable or linked; saved metadata was retained.");
        foreach (var file in files.OrderBy(File.GetCreationTime))
        {
            if (LibraryFiles.InspectPath(file, false) != ClipAvailability.Available)
                throw new IOException("A project clip is unavailable or linked; saved metadata was retained.");
            project.Clips.Add(file);
        }
        if (saved?.Music is { } music)
        {
            if (!QuickClip.Discovery.CatalogPaths.SafeLeaf(music) ||
                LibraryFiles.InspectPath(Path.Combine(project.MusicFolder, music), false) != ClipAvailability.Available)
                throw new IOException("The saved soundtrack is unavailable or linked; saved metadata was retained.");
            project.Music = Path.Combine(project.MusicFolder, music);
        }
        return project;
    }

    // File.ReadAllText historically detected Unicode BOMs. Preserve those
    // encodings, but reject malformed bytes rather than replacing characters.
    private static string DecodeMetadata(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xff, 0xfe, 0, 0 }))
            return new UTF32Encoding(false, true, true).GetString(bytes[4..]);
        if (bytes.StartsWith(new byte[] { 0, 0, 0xfe, 0xff }))
            return new UTF32Encoding(true, true, true).GetString(bytes[4..]);
        if (bytes.StartsWith(new byte[] { 0xff, 0xfe }))
            return new UnicodeEncoding(false, true, true).GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xfe, 0xff }))
            return new UnicodeEncoding(true, true, true).GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    public static void Save(Project project) => Save(project, null);

    private static Saved Snapshot(Project project) =>
        new([.. project.Clips.Select(Path.GetFileName).OfType<string>()], project.Music is { } m ? Path.GetFileName(m) : null);

    internal static string ExpectedMetadataHash(Project project) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Snapshot(project), Json)));

    // Unlike the legacy tolerant loader, a pending transaction must never
    // repair over unreadable, malformed or independently changed metadata.
    internal static string? MetadataHash(Project project)
    {
        string path = Path.Combine(project.Folder, FileName);
        var availability = LibraryFiles.InspectPath(path, false);
        if (availability == ClipAvailability.Missing) return null;
        if (availability != ClipAvailability.Available) throw new IOException("Project metadata is unavailable.");
        using var handle = LibraryFiles.OpenMedia(path);
        long length = RandomAccess.GetLength(handle);
        if (length is < 1 or > 1048576) throw new IOException("Project metadata has an invalid size.");
        using var stream = new FileStream(handle, FileAccess.Read);
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        try
        {
            // Legacy JSON may include a UTF-8 BOM; fingerprint the exact bytes.
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            var saved = JsonSerializer.Deserialize<Saved>(json, Json)
                ?? throw new IOException("Project metadata is empty.");
            if (saved.Music is { } music &&
                (!QuickClip.Discovery.CatalogPaths.SafeLeaf(music) ||
                 LibraryFiles.InspectPath(Path.Combine(project.MusicFolder, music), false) != ClipAvailability.Available))
                throw new IOException("The saved soundtrack is unavailable; project metadata was retained.");
        }
        catch (JsonException ex) { throw new IOException("Project metadata is invalid.", ex); }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    internal static void Save(Project project, Action? beforePublish)
    {
        var saved = Snapshot(project);
        string path = Path.Combine(project.Folder, FileName);
        SharedReplaySourceProtection.RequireMutable(path);
        ProjectMetadataWrite.Commit(path, stream => JsonSerializer.Serialize(stream, saved, Json), beforePublish,
            project.StableDirectory, project.DirectoryIdentity);
    }

    public static Project Create(string clipsFolder, string name)
    {
        string folder = UniquePath(Path.Combine(Root(clipsFolder), SafeName(name)), "");
        SharedReplaySourceProtection.RequireMutableDirectory(folder);
        Directory.CreateDirectory(folder);
        var project = new Project(folder);
        Save(project);
        return project;
    }

    /// <summary>Renames the project's folder; returns the project at its new place.</summary>
    public static Project Rename(Project project, string name)
    {
        string folder = RenameFolder(project, name);
        return folder == project.Folder ? project : Load(folder);
    }

    internal static string RenameFolder(Project project, string name)
    {
        string safe = SafeName(name);
        if (string.Equals(safe, project.Name, StringComparison.Ordinal)) return project.Folder;
        string target = string.Equals(safe, project.Name, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetDirectoryName(project.Folder)!, safe) // only the case changes
            : UniquePath(Path.Combine(Path.GetDirectoryName(project.Folder)!, safe), "");
        SharedReplaySourceProtection.RequireMovableTree(project.Folder);
        SharedReplaySourceProtection.RequireMutableDirectory(target);
        Directory.Move(project.Folder, target);
        return target;
    }

    /// <summary>Moves the whole project folder to the Recycle Bin.</summary>
    public static bool Delete(Project project) => RecycleBin.TrySend(project.Folder);

    /// <summary>Adds clips to the end of the project, skipping any already in it. Returns how many were added.</summary>
    public static async Task<int> AddClipsAsync(Project project, IReadOnlyList<string> files, IProgress<int>? progress = null)
    {
        int added = 0;
        for (int i = 0; i < files.Count; i++)
        {
            string source = files[i];
            if (!SharedReplaySourceProtection.CanMutate(source))
            {
                progress?.Report(i + 1);
                continue;
            }
            string target = Path.Combine(project.Folder, Path.GetFileName(source));
            bool already = File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length;
            if (!already)
            {
                target = UniquePath(Path.Combine(project.Folder, Path.GetFileNameWithoutExtension(source)), Path.GetExtension(source));
                await Task.Run(() => LinkOrCopy(source, target));
                project.Clips.Add(target);
                added++;
            }
            progress?.Report(i + 1);
        }
        Save(project);
        return added;
    }

    /// <summary>Takes the clip out of the project (to the Recycle Bin; the gallery's clip stays).</summary>
    public static bool RemoveClip(Project project, string clip)
    {
        if (!SharedReplaySourceProtection.CanMutate(clip)) return false;
        if (File.Exists(clip) && !RecycleBin.TrySend(clip)) return false;
        project.Clips.Remove(clip);
        Save(project);
        return true;
    }

    /// <summary>Copies a music file into the project (replacing the previous one), or clears it with null.</summary>
    public static async Task SetMusicAsync(Project project, string? file)
    {
        string? old = project.Music;
        if (file != null)
        {
            SharedReplaySourceProtection.RequireMutableDirectory(project.MusicFolder);
            Directory.CreateDirectory(project.MusicFolder);
            string target = Path.Combine(project.MusicFolder, Path.GetFileName(file));
            if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(target)) target = UniquePath(Path.Combine(project.MusicFolder, Path.GetFileNameWithoutExtension(file)), Path.GetExtension(file));
                SharedReplaySourceProtection.RequireMutable(target);
                await Task.Run(() => File.Copy(file, target));
            }
            project.Music = target;
        }
        else project.Music = null;
        Save(project);
        if (old != null && !string.Equals(old, project.Music, StringComparison.OrdinalIgnoreCase) && File.Exists(old))
            RecycleBin.TrySend(old);
    }

    /// <summary>Plain copies (to a folder outside QuickClip). Existing files of the same name are kept; the copy gets a new name.</summary>
    public static async Task CopyToFolderAsync(IReadOnlyList<string> files, string folder, IProgress<int>? progress = null)
    {
        for (int i = 0; i < files.Count; i++)
        {
            string source = files[i];
            bool shared = Recording.SharedReplayManifest.IsManifest(source);
            string target = UniquePath(Path.Combine(folder, Path.GetFileNameWithoutExtension(source)),
                shared ? ".mp4" : Path.GetExtension(source));
            SharedReplaySourceProtection.RequireMutable(target);
            if (shared)
            {
                // Never hand an external folder a tiny JSON manifest with
                // missing private MKV source dependencies. Keep every pooled
                // MKV read-locked through the entire conversion so explicit
                // reclaim cannot race an external folder copy.
                using var lease = MediaOwnership.Current.TryAcquire(
                    MediaProcessing.Sources(source, null), [target]) ??
                    throw new ExportException("A shared source is reserved by another operation.");
                await Recording.SharedReplayExporter.ExportAsync(source, target, null);
            }
            else await Task.Run(() => File.Copy(source, target));
            progress?.Report(i + 1);
        }
    }

    /// <summary>A hard link when the target is on the same drive, otherwise a copy.</summary>
    internal static bool TryLink(string source,string target)
    {
        SharedReplaySourceProtection.RequireMutable(source);
        SharedReplaySourceProtection.RequireMutable(target);
        return CreateHardLink(target,source,IntPtr.Zero);
    }
    internal static void LinkOrCopy(string source, string target)
    {
        SharedReplaySourceProtection.RequireMutable(source);
        SharedReplaySourceProtection.RequireMutable(target);
        if (!CreateHardLink(target, source, IntPtr.Zero)) File.Copy(source, target);
    }

    private static IEnumerable<string> ClipFiles(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(ClipLibrary.IsClipFile) : [];

    private static string SafeName(string name)
    {
        string safe = GameDetector.SanitizeFolderName(name);
        return safe.Length > 0 ? safe : "Project";
    }

    private static string UniquePath(string stem, string extension)
    {
        string path = stem + extension;
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++) path = $"{stem} ({i}){extension}";
        return path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);
}
