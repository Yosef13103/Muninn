using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Muninn.Recording;

/// <summary>
/// Where explicit recordings live and how an interrupted one is found again. A recording writes
/// <c>name.mkv.part</c>; only a verified, closed file is renamed to <c>name.mkv</c>. While a recording runs a small
/// journal names its files, so a crash, power loss or forced quit leaves evidence the next launch can recover from.
/// Recovery trusts nothing in a journal: it acts only on a file this storage could have created (journal version, name
/// hash, name pattern, current approved recordings folder, plain files, no links) and otherwise leaves the journal
/// and every file exactly where they are. Nothing here ever deletes recorded media.
/// </summary>
internal sealed partial class FullRecordingStorage
{
    internal const long MinimumFreeBytes = 1L << 30;
    internal const string PartSuffix = ".part";
    internal const string Extension = ".mkv";
    internal const int JournalVersion = 1;
    private const long MaximumJournalBytes = 16 * 1024;

    // Exactly the names Allocate produces. A journal naming anything else was not written by this storage.
    [GeneratedRegex(@"^Muninn Recording \d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2}( \(\d{1,3}\))?\.mkv$", RegexOptions.CultureInvariant)]
    private static partial Regex OwnedName();

    // EBML magic every Matroska file starts with. Its presence says the bytes are shaped like Matroska, never that the
    // recording is complete: a crash leaves no trailer, so a recovered file is at best an unverified partial.
    private static readonly byte[] EbmlMagic = [0x1A, 0x45, 0xDF, 0xA3];

    private readonly Func<string> recordingsFolder;
    private readonly Func<long?>? freeBytes;
    private readonly Func<string, long> fileSize;
    private readonly string journal;
    private string recordings => recordingsFolder();

    /// <summary>The folder is read at each start so a changed clips folder is honoured without restarting.</summary>
    internal FullRecordingStorage(Func<string> recordingsFolder, string journalFolder, Func<long?>? freeBytes = null,
        Func<string, long>? fileSize = null)
    {
        this.recordingsFolder = recordingsFolder;
        journal = journalFolder;
        this.freeBytes = freeBytes;
        this.fileSize = fileSize ?? PlainFileSize;
    }

    internal sealed record JournalEntry(string FinalPath, DateTimeOffset StartedAt, long Session, long Source, int Version = JournalVersion);

    /// <summary>What recovery found for one file. <see cref="Verified"/> is never true: nothing that outlived a crash was finalized by the writer.</summary>
    internal enum RecoveredKind { UnverifiedPartial, UnrecognizedBytes }

    internal sealed record RecoveredRecording(string Path, long Bytes, DateTimeOffset StartedAt, RecoveredKind Kind = RecoveredKind.UnverifiedPartial)
    {
        internal bool Verified => false;
    }

    /// <summary>Recovered partials, plus the number of journals left untouched because they could not be trusted or resolved safely.</summary>
    internal sealed record RecoveryReport(IReadOnlyList<RecoveredRecording> Recovered, int Unresolved)
    {
        internal static readonly RecoveryReport Empty = new([], 0);
    }

    internal string Folder => recordings;

    /// <summary>Free bytes on the recordings volume, or null when it cannot be read (treated as not enough, never as plenty).</summary>
    internal long? FreeBytes()
    {
        if (freeBytes != null) return freeBytes();
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(recordings));
            return root == null ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>
    /// A path that neither the final file nor its part file occupies. Creates the folder, never the file (the native
    /// writer creates the part file exclusively). A recordings folder that is itself a link is refused: the file would
    /// land wherever the link points.
    /// </summary>
    internal string Allocate(DateTimeOffset local)
    {
        var root = Path.GetFullPath(recordings);
        if (IsLink(new DirectoryInfo(root))) throw new IOException("The recordings folder is a link; a recording was not started.");
        Directory.CreateDirectory(root);
        if (IsLink(new DirectoryInfo(root))) throw new IOException("The recordings folder is a link; a recording was not started.");
        var stem = "Muninn Recording " + local.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
        for (int n = 1; n < 1000; n++)
        {
            var path = Path.Combine(root, n == 1 ? stem + Extension : $"{stem} ({n}){Extension}");
            if (!Occupied(path) && !Occupied(path + PartSuffix)) return path;
        }
        throw new IOException("No free recording file name.");
    }

    // A dangling link is not File.Exists; it still occupies the name.
    private static bool Occupied(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget != null;

    internal static string JournalName(string finalPath) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(finalPath.ToUpperInvariant())))[..24] + ".json";

    private string JournalPath(string finalPath) => Path.Combine(journal, JournalName(finalPath));

    internal void WriteJournal(JournalEntry entry)
    {
        Directory.CreateDirectory(journal);
        var target = JournalPath(entry.FinalPath);
        var temp = target + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entry));
        File.Move(temp, target, overwrite: true);
    }

    internal void DeleteJournal(string finalPath) => TryDelete(JournalPath(finalPath));

    /// <summary>
    /// Resolves the journals left by runs that never finished. For each trustworthy journal: a finished file only needs
    /// its journal removed; an empty part file is removed; a part file with data is renamed to a visible "(recovered
    /// partial)" name and reported as an unverified partial. Everything else (an unreadable, foreign or mismatched
    /// journal, a folder that is missing, linked or elsewhere, a name collision, bytes that are not Matroska) is left
    /// untouched and counted as unresolved.
    /// </summary>
    internal RecoveryReport RecoverInterrupted(string? activePath = null)
    {
        if (!Directory.Exists(journal)) return RecoveryReport.Empty;
        var recovered = new List<RecoveredRecording>();
        int unresolved = 0;
        string[] files;
        try { files = Directory.EnumerateFiles(journal, "*.json").ToArray(); }
        catch (Exception ex) when (IsFileSystemFailure(ex)) { return new(recovered, 1); }
        string? activeJournal = activePath == null ? null : JournalPath(activePath);
        foreach (var file in files)
        {
            if (string.Equals(file, activeJournal, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                switch (RecoverOne(file, out var found))
                {
                    case Recovery.Resolved: break;
                    case Recovery.Recovered: recovered.Add(found!); break;
                    default: unresolved++; break;
                }
            }
            catch (Exception ex) when (IsFileSystemFailure(ex))
            {
                unresolved++; // Leave the journal and the file where they are; the next launch tries again.
            }
        }
        return new(recovered, unresolved);
    }

    private enum Recovery { Resolved, Recovered, Unresolved }

    private Recovery RecoverOne(string journalFile, out RecoveredRecording? found)
    {
        found = null;
        var entry = ReadTrustedEntry(journalFile);
        if (entry == null) return Recovery.Unresolved;
        var final = entry.FinalPath;
        var part = final + PartSuffix;
        var finalInfo = new FileInfo(final);
        var partInfo = new FileInfo(part);
        if (!OwnedFolderIsUsable(Path.GetDirectoryName(final)!)) return Recovery.Unresolved;
        bool hasFinal = ExistsForRecovery(finalInfo);
        bool hasPart = ExistsForRecovery(partInfo);
        if (hasFinal && !IsPlainFile(finalInfo)) return Recovery.Unresolved;
        if (hasPart && !IsPlainFile(partInfo)) return Recovery.Unresolved;
        if (hasFinal && hasPart) return Recovery.Unresolved; // two candidates for one recording: keep both, decide nothing
        if (hasFinal || !hasPart)
        {
            TryDelete(journalFile); // finished or never written: the journal is the only thing left over
            return Recovery.Resolved;
        }
        long length = partInfo.Length;
        if (length == 0)
        {
            partInfo.Delete(); // an empty file this storage allocated holds no media
            TryDelete(journalFile);
            return Recovery.Resolved;
        }
        if (!StartsWithEbml(part))
        {
            // Not shaped like Matroska: keep it exactly as it is under its part name, and say so.
            TryDelete(journalFile);
            found = new(part, length, entry.StartedAt, RecoveredKind.UnrecognizedBytes);
            return Recovery.Recovered;
        }
        var folder = Path.GetDirectoryName(final)!;
        var stem = Path.GetFileNameWithoutExtension(final);
        var target = Path.Combine(folder, stem + " (recovered partial)" + Extension);
        for (int n = 2; Occupied(target); n++) target = Path.Combine(folder, stem + $" (recovered partial {n})" + Extension);
        File.Move(part, target); // no overwrite: a name taken in the meantime throws and leaves everything in place
        TryDelete(journalFile);
        found = new(target, length, entry.StartedAt);
        return Recovery.Recovered;
    }

    /// <summary>The journal's entry, or null unless every claim in it checks out against what this storage would have written.</summary>
    private JournalEntry? ReadTrustedEntry(string journalFile)
    {
        JournalEntry? entry;
        try
        {
            var info = new FileInfo(journalFile);
            if (info.LinkTarget != null || info.Length is 0 or > MaximumJournalBytes) return null;
            entry = JsonSerializer.Deserialize<JournalEntry>(File.ReadAllText(journalFile));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
        if (entry is not { FinalPath: { Length: > 0 } final } || entry.Version != JournalVersion || entry.Session <= 0 || entry.Source <= 0) return null;
        try
        {
            if (!Path.IsPathFullyQualified(final) || !string.Equals(Path.GetFullPath(final), final, StringComparison.Ordinal)) return null;
            if (!OwnedName().IsMatch(Path.GetFileName(final))) return null;
            // The journal's own name is the hash of the path it claims; a copied or edited journal does not match.
            if (!string.Equals(Path.GetFileName(journalFile), JournalName(final), StringComparison.OrdinalIgnoreCase)) return null;
            var folder = Path.GetDirectoryName(final);
            var root = Path.GetFullPath(recordings).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (folder == null || !string.Equals(folder.TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException) { return null; }
        return entry;
    }

    // The recordings folder must exist and be a real folder: a missing, inaccessible or linked root decides nothing.
    private static bool OwnedFolderIsUsable(string folder)
    {
        var info = new DirectoryInfo(folder);
        return info.Exists && !IsLink(info) && (info.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    private static bool IsLink(FileSystemInfo info) => info.LinkTarget != null;

    private static bool ExistsForRecovery(FileInfo info)
    {
        // File.Exists folds access errors into "missing". Only a definite absence can retire a journal.
        try { _ = File.GetAttributes(info.FullName); return true; }
        catch (FileNotFoundException) { return IsLink(info); }
    }

    private static bool IsPlainFile(FileInfo info) =>
        info.Exists && info.LinkTarget == null && (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;

    private static long PlainFileSize(string path)
    {
        var info = new FileInfo(path);
        // Length surfaces access failures that Exists would silently report as a missing file.
        long size = info.Length;
        return IsPlainFile(info) ? size : 0;
    }

    internal long? FinalSize(string path)
    {
        try { return fileSize(path); }
        catch (FileNotFoundException) { return 0; }
        catch (Exception ex) when (IsFileSystemFailure(ex)) { return null; }
    }

    private static bool StartsWithEbml(string path)
    {
        var head = new byte[EbmlMagic.Length];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return stream.Read(head, 0, head.Length) == head.Length && head.AsSpan().SequenceEqual(EbmlMagic);
    }

    private static bool IsFileSystemFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

    /// <summary>Renames a failed recording's part file so it is kept visibly as partial. Returns its new path, or null when nothing was kept.</summary>
    internal string? KeepPartial(string finalPath)
    {
        var part = finalPath + PartSuffix;
        try
        {
            var info = new FileInfo(part);
            if (!info.Exists) return null;
            if (!IsPlainFile(info)) return part; // never move or remove something that is not the plain file we allocated
            if (info.Length == 0) { info.Delete(); return null; }
            var folder = Path.GetDirectoryName(finalPath)!;
            var stem = Path.GetFileNameWithoutExtension(finalPath);
            var target = Path.Combine(folder, stem + " (partial)" + Extension);
            for (int n = 2; Occupied(target); n++) target = Path.Combine(folder, stem + $" (partial {n})" + Extension);
            File.Move(part, target);
            return target;
        }
        catch (Exception ex) when (IsFileSystemFailure(ex)) { return File.Exists(part) ? part : null; }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
