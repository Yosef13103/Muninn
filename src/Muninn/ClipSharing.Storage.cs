using Muninn.Discovery;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;

namespace Muninn;

internal static partial class ClipSharing
{
    internal static string ValidateFolder(string folder, AppSettings settings)
    {
        var path = CatalogPaths.LocalPath(folder);
        if (path == null || path == Path.GetPathRoot(path) ||
            !NativePreviewGate.PermitsPath(path,true,allowMissing:true) ||
            ClipLibrary.IsRetainedReplayPath(path) || ClipLibrary.IsSourcePoolPath(path) ||
            ManagedLibraryArea.Contains(path))
            throw new ExportException("Choose a dedicated local folder for shares.");
        MediaProcessing.RequireSafeDirectory(path);
        if (!SavedRecordingFolders.Paths.Equals(path,AppProfile.SharedDirectory))
        {
            foreach (var other in (settings.AdditionalClipSources ?? []).Append(settings.ClipsFolder)
                .Append(AppProfile.LocalDirectory).Append(AppProfile.SettingsDirectory).Append(AppContext.BaseDirectory))
                if (CatalogPaths.LocalPath(other) is {} root &&
                    (LibraryFiles.Within(path,root) || LibraryFiles.Within(root,path)))
                    throw new ExportException("Choose a shares folder outside the library and app folders.");
        }
        return path;
    }

    // A millisecond suffix distinguishes simultaneous jobs without a visible GUID.
    // PublishAsync also refuses to overwrite anything placed there after submission.
    private static long lastOutputMs;
    internal static string NewOutput(string directory, string name)
    {
        lock (ShareStorage)
        {
            lastOutputMs = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), lastOutputMs + 1);
            var time = DateTimeOffset.FromUnixTimeMilliseconds(lastOutputMs).LocalDateTime;
            string suffix = FormattableString.Invariant($" - {time:yyyy-MM-dd HH-mm-ss.fff}.mp4");
            int limit = 240 - directory.Length - 1 - suffix.Length;
            if (limit < 2) throw new ExportException("Choose a shorter path for shares.");
            if (name.Length > limit) name = name[..(char.IsHighSurrogate(name[limit-1]) ? limit-1 : limit)];
            return Path.Combine(directory, name + suffix);
        }
    }

    private static string JournalPrefix(string root) => CatalogPaths.FolderId(root)[7..23] + "-";

    // The key locates a receipt. Only the recorded file identity authorizes cleanup or recopy.
    internal static string? ReceiptKey(string root, string path)
    {
        if (CatalogPaths.LocalPath(path) is not {} file || !SavedRecordingFolders.Paths.Equals(file,path) ||
            !Path.GetExtension(file).Equals(".mp4",StringComparison.OrdinalIgnoreCase)) return null;
        var directory = Path.GetDirectoryName(file)!;
        if (SavedRecordingFolders.Paths.Equals(directory,root))
            return JournalPrefix(root) + CatalogPaths.FolderId(file)[7..];
        var leaf = Path.GetFileName(directory);
        return SavedRecordingFolders.Paths.Equals(Path.GetDirectoryName(directory),root) &&
            leaf.StartsWith("share-",StringComparison.Ordinal) && Guid.TryParseExact(leaf[6..],"N",out _)
            ? leaf[6..] : null;
    }

    internal static MediaSource[] ListShares(string root, CancellationToken token)
    {
        if (!Directory.Exists(root)) return [];
        MediaProcessing.RequireSafeDirectory(root);
        var rows = new List<MediaSource>();
        void Read(string directory)
        {
            foreach (var path in Directory.EnumerateFiles(directory,"*.mp4"))
            {
                token.ThrowIfCancellationRequested();
                if (Path.GetFileName(path).StartsWith(".quickclip-tmp-",StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (LibraryFiles.InspectPath(path,false) == ClipAvailability.Available)
                        rows.Add(MediaSource.Capture(path));
                }
                catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { }
            }
        }
        Read(root);
        foreach (var old in Directory.EnumerateDirectories(root,"share-*"))
        {
            token.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileName(old)[6..],"N",out _) &&
                LibraryFiles.InspectPath(old,true) == ClipAvailability.Available) Read(old);
        }
        return rows.OrderByDescending(row=>row.Stamp.Modified).ToArray();
    }
}
