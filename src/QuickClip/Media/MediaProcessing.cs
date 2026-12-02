using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Recording;
using System.Text.Json;

namespace QuickClip.Media;

internal static class MediaProcessing
{
    internal static MediaSource[] Sources(string path, IReadOnlyList<TrackExport>? tracks)
    {
        string[] sounds = tracks?.Where(track => track.SoundPath != null).Select(track => track.SoundPath!).ToArray() ?? [];
        MediaSource[] shared = AppProfile.IsPersonal && Recording.SharedReplayManifest.IsManifest(path)
            ? Recording.SharedReplayManifest.Read(path).ResolveSources(path, AppSettings.Current)
            : [];
        // Own every physical MKV while an export/share is in progress, not just
        // its tiny manifest. Deleting or replacing a referenced source cannot
        // race the encoder.
        return new[] { MediaSource.Capture(path) }.Concat(shared).Concat(sounds.Select(MediaSource.Capture))
            .DistinctBy(source => source.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<string> PublishAsync(string destination, string extension, ClipDetails? details,
        Func<string, Task> produce, CancellationToken ct)
    {
        SharedReplaySourceProtection.RequireMutable(destination);
        using var staging = MediaStaging.Reserve(Path.GetDirectoryName(destination)!, extension);
        await produce(staging.Path);
        ct.ThrowIfCancellationRequested();
        SharedReplaySourceProtection.RequireMutable(destination);
        File.Move(staging.Path, destination);
        if (details != null) ClipDetailsStore.TryWrite(destination, details);
        return destination;
    }

    internal static void RequireSafeDirectory(string directory)
    {
        if (ClipLibrary.IsMomentsPath(directory))
            throw new ExportException("Choose a location outside the Moments archive.");
        string? current = Path.GetFullPath(directory);
        while (current != null && LibraryFiles.InspectPath(current, directory: true) == ClipAvailability.Missing)
            current = Path.GetDirectoryName(current);
        if (current == null || LibraryFiles.InspectPath(current, directory: true) != ClipAvailability.Available)
            throw new ExportException("Choose an available directory without symbolic links or junctions.");
    }

    internal static void CheckFreeSpace(string directory, long expectedBytes)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(directory));
        if (root == null || root.StartsWith(@"\\", StringComparison.Ordinal)) return;
        long available = new DriveInfo(root).AvailableFreeSpace;
        if (available < expectedBytes + 16 * 1024 * 1024)
            throw new ExportException("The destination drive has too little free space for the staged export.");
    }
}

/// <summary>Tracks only QuickClip-created staging files. Recovery matches the same file identity, never file age.</summary>
internal sealed class MediaStaging(string path, string receipt, FileStamp initialStamp) : IDisposable
{
    private static readonly Lazy<bool> Recovery = new(RecoverEntries);
    private static string Journal => System.IO.Path.Combine(AppProfile.LocalDirectory, "media-staging");
    internal string Path => path;

    private sealed record Receipt(string Path, long Created, string Identity);

    internal static MediaStaging Reserve(string directory, string extension)
    {
        var (stage, writer) = ReserveOpen(directory, extension);
        using (writer) { }
        return stage;
    }

    // The receipt binds the very handle that created the stage, not a later
    // occupant reopened by path. Copy operations may retain the writer.
    internal static (MediaStaging Stage, FileStream Writer) ReserveOpen(string directory, string extension)
    {
        if (!NativeUi.NativePreviewGate.PermitsPath(directory, directory: true, allowMissing: true))
            throw new ExportException("Preview staging must remain inside its disposable profile or media.");
        Recover();
        SharedReplaySourceProtection.RequireMutableDirectory(directory);
        Directory.CreateDirectory(Journal);
        var (staged, writer) = ClipNaming.OpenStagingFile(directory, extension);
        string receipt = System.IO.Path.Combine(Journal, System.IO.Path.GetFileNameWithoutExtension(staged) + ".json");
        FileStamp? stamp = null;
        try
        {
            var created = LibraryFiles.ReadStamp(writer.SafeFileHandle);
            stamp = created;
            if (created.Identity == null)
                throw new ExportException("Choose an export drive that can identify staged files.");
            using var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, new Receipt(staged, created.Created, created.Identity));
            stream.Flush(flushToDisk: true);
            return (new(staged, receipt, created), writer);
        }
        catch
        {
            writer.Dispose();
            if (stamp?.Identity is string identity)
                try { RemoveOwned(staged, stamp.Value.Created, identity); }
                catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { }
            throw;
        }
    }

    internal FileStamp ReadCompletedStamp()
    {
        using var handle = LibraryFiles.OpenMedia(path);
        return VerifyOccupant(handle);
    }

    // Pin the created file against rename/deletion while FFmpeg opens it for writing.
    internal Microsoft.Win32.SafeHandles.SafeFileHandle HoldForExternalWrite()
    {
        if (LibraryFiles.InspectPath(path, directory: false) != ClipAvailability.Available)
            throw new ExportException("The staged media is unavailable or linked through a reparse point.");
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            VerifyOccupant(handle);
            if (!LibraryFiles.HasSingleLink(handle))
                throw new ExportException("The staged media has another link.");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private FileStamp VerifyOccupant(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        var stamp = LibraryFiles.ReadStamp(handle);
        if (stamp.Identity == null || stamp.Identity != initialStamp.Identity || stamp.Created != initialStamp.Created)
            throw new ExportException("The staged media changed before publication.");
        return stamp;
    }

    public void Dispose() => Clean(receipt);

    internal static void Recover() => _ = Recovery.Value;

    private static bool RecoverEntries()
    {
        try
        {
            if (Directory.Exists(Journal))
                foreach (string receipt in Directory.EnumerateFiles(Journal, ".quickclip-tmp-*.json"))
                    Clean(receipt);
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex))
        { Log.Event(DiagnosticCategory.Editor, "Media staging recovery could not open its journal", DiagnosticSeverity.Warning); }
        return true;
    }

    // Keep recovery evidence when an occupant is foreign, locked or unverifiable.
    private static bool RemoveOwned(string path, long created, string identity)
    {
        var availability = LibraryFiles.InspectPath(path, directory: false);
        if (availability == ClipAvailability.Missing) return true;
        if (availability != ClipAvailability.Available) return false;
        FileStamp stamp;
        using (var handle = LibraryFiles.OpenMedia(path))
        {
            stamp = LibraryFiles.ReadStamp(handle);
            if (stamp.Created != created || stamp.Identity != identity) return false;
        }
        SharedReplaySourceProtection.RequireMutable(path);
        return LibraryFiles.TryDeleteVerified(path, stamp);
    }

    private static void Clean(string receipt)
    {
        try
        {
            if (new FileInfo(receipt).Length > 16_384) return;
            using var json = File.OpenRead(receipt);
            var entry = JsonSerializer.Deserialize<Receipt>(json);
            json.Close();
            if (entry == null || !System.IO.Path.IsPathFullyQualified(entry.Path) || ClipLibrary.IsMomentsPath(entry.Path)) return;
            if (!NativeUi.NativePreviewGate.PermitsPath(entry.Path, directory: false, allowMissing: true)) return;
            string name = System.IO.Path.GetFileNameWithoutExtension(entry.Path);
            const string prefix = ".quickclip-tmp-";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _) ||
                name != System.IO.Path.GetFileNameWithoutExtension(receipt)) return;
            if (RemoveOwned(entry.Path, entry.Created, entry.Identity)) File.Delete(receipt);
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException or JsonException or ArgumentException)
        { Log.Event(DiagnosticCategory.Editor, "A media staging entry could not be cleaned", DiagnosticSeverity.Warning); }
    }
}
