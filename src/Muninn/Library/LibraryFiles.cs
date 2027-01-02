using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Muninn.Discovery;
using Muninn.Gallery;

namespace Muninn.Library;

internal static partial class LibraryFiles
{
    private static readonly HashSet<string> ExcludedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ProjectLibrary.FolderName, Recording.SharedReplayManifest.PoolFolder,
        Recording.SharedReplayManifest.LegacyPoolFolder, ReplayStorageJournal.Folder,
        "Cache", "thumbs", "$Recycle.Bin", "System Volume Information"
    };
    private const FileAttributes UnavailableAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline;
    private const FileAttributes SkipAttributes = FileAttributes.Hidden | FileAttributes.System;
    private const uint SequentialScanFlag = 0x08000000;
    public static string PathKey(string path) => path.ToUpperInvariant();
    public static string TextKey(string value) => value.Normalize().ToUpperInvariant();
    public static bool Within(string path, string directory) => CatalogPaths.IsWithin(path, directory);

    public static string RootPath(string path)
    {
        var full = CatalogPaths.LocalPath(path);
        if (full == null || full == Path.GetPathRoot(full) || ClipLibrary.IsMomentsPath(full) ||
            ClipLibrary.IsSharedCopyPath(full) || ClipLibrary.IsRetainedReplayPath(full) ||
            HasExcludedRootComponent(full,
                AppProfile.UsesDefaultDataRoot ? null : NativeUi.NativePreviewGate.AdmittedMediaRoot ??
                    CatalogPaths.LocalPath(AppProfile.ClipsDirectory),
                AppProfile.UsesDefaultDataRoot ? null : WorkspaceFixtures.Value) || ManagedLibraryArea.Contains(full) ||
            Path.GetFileName(full).Equals("QuickClip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a specific media directory outside archive, project and cache folders.", nameof(path));
        return full;
    }

    // The montage namespace is relative to a media root. In a contained
    // development profile the workspace itself can have an ancestor named
    // Projects. Allow only that ancestor, never a reserved folder inside
    // the fixture tree, and never an exception for a default profile.
    private static readonly Lazy<string?> WorkspaceFixtures = new(() =>
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            string fixtures = Path.Combine(directory.FullName, "5. Data", "Fixtures");
            if (File.Exists(Path.Combine(directory.FullName, "WORKSPACE.md")) &&
                Directory.Exists(Path.Combine(directory.FullName, "3. Branches")) &&
                Directory.Exists(fixtures))
                return fixtures;
        }
        return null;
    });

    internal static bool HasExcludedRootComponent(string full, string? portableClips, string? fixtures)
    {
        var parts = full.Split(Path.DirectorySeparatorChar);
        if (!parts.Any(ExcludedNames.Contains)) return false;
        if (parts.Any(part => ExcludedNames.Contains(part) &&
            !part.Equals(ProjectLibrary.FolderName, StringComparison.OrdinalIgnoreCase))) return true;
        // A contained preview can also run in a recovered workspace without WORKSPACE.md.
        // Its admitted, prevalidated media directory replaces the portable clips root.
        // A portable installation can live under an ordinary ancestor named Projects.
        // Admit only its exact default clips root; never relax reserved children or
        // arbitrary paths selected by the user. Other root/identity checks still apply.
        if (portableClips != null && string.Equals(full, portableClips, StringComparison.OrdinalIgnoreCase))
            return false;
        if (fixtures == null || !Within(full, fixtures) || string.Equals(full, fixtures, StringComparison.OrdinalIgnoreCase))
            return true;
        return Path.GetRelativePath(fixtures, full).Split(Path.DirectorySeparatorChar)
            .Any(ExcludedNames.Contains);
    }

    public static string RelativePath(string path)
    {
        string normalized = path.Replace('/', '\\').TrimEnd('\\');
        if (normalized.Length == 0 || normalized.Split('\\').Any(part => !CatalogPaths.SafeLeaf(part)))
            throw new ArgumentException("Use a relative directory beneath the approved root.", nameof(path));
        return normalized;
    }

    public static bool IsExcluded(string root, string path, ImmutableArray<string> exclusions)
    {
        var relative = Path.GetRelativePath(root, path);
        return ClipLibrary.IsMomentsPath(path) || ClipLibrary.IsSharedCopyPath(path) || ClipLibrary.IsRetainedReplayPath(path) ||
            ManagedLibraryArea.Contains(path) ||
            relative.Split(Path.DirectorySeparatorChar).Any(part => ExcludedNames.Contains(part)
            || part.Equals("QuickClip", StringComparison.OrdinalIgnoreCase)) ||
            // Settings written by Muninn may use forward or trailing separators.
            exclusions.Any(directory => Within(relative, directory.Replace('/', '\\').TrimEnd('\\')));
    }

    // Check ancestors from the drive down, before asking the OS to resolve a descendant.
    public static ClipAvailability InspectPath(string path, bool directory)
    {
        var ancestors = new Stack<string>();
        for (string? current = path; current != null; current = Path.GetDirectoryName(current)) ancestors.Push(current);
        try
        {
            while (ancestors.TryPop(out string? current))
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & UnavailableAttributes) != 0 ||
                    ((attributes & FileAttributes.Directory) != 0) != (directory || ancestors.Count > 0))
                    return ClipAvailability.Unavailable;
            }
            return ClipAvailability.Available;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return ClipAvailability.Missing; }
        catch (Exception ex) when (IsAccessError(ex)) { return ClipAvailability.Unavailable; }
    }

    public static bool IsAccessError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    public static bool EligibleFile(string path)
    {
        if (!ClipLibrary.IsClipFile(path)) return false;
        string stem = Path.GetFileNameWithoutExtension(path);
        return !stem.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) &&
            !stem.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
            !stem.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
            !stem.EndsWith(".temp", StringComparison.OrdinalIgnoreCase);
    }

    public static string? RootVolume(string path)
    {
        using var handle = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        return handle.IsInvalid ? null : NativeIdentity(handle)?.Volume;
    }

    public static SafeFileHandle OpenMedia(string path, bool sequential = false) => OpenRead(path, 1, sequential);

    // Keeps every writer out like OpenMedia, but lets a rename move the file while it stays held.
    internal static SafeFileHandle OpenPinned(string path) => OpenRead(path, 1 | 4, sequential: true);

    private static SafeFileHandle OpenRead(string path, uint share, bool sequential)
    {
        // Open the final path component itself, even if it changed to a link after enumeration.
        var handle = CreateFileW(path, 0x80000000, share, IntPtr.Zero, 3,
            0x00200000 | (sequential ? SequentialScanFlag : 0), IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error is 32 or 33)
            {
                handle.Dispose();
                throw new IOException("The media file is in use.", unchecked((int)0x80070000) | error);
            }
        }
        else
        {
            try
            {
                if (!IsUnavailable(File.GetAttributes(handle))) return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        handle.Dispose();
        throw new IOException("The media file is unreadable or is a reparse point.");
    }

    // Delete only the verified occupant, under an exclusive handle. A path-based
    // check followed by File.Delete could delete a replacement after the check.
    internal static bool TryDeleteVerified(string path, FileStamp expected, bool requireSingleLink = false)
    {
        if (expected.Identity == null || ClipLibrary.IsMomentsPath(path) ||
            InspectPath(path, directory: false) != ClipAvailability.Available) return false;
        using var handle = CreateFileW(path, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid || IsUnavailable(File.GetAttributes(handle)) || ReadStamp(handle) != expected)
            return false;
        // Check link count under the same exclusive handle used for deletion.
        if (requireSingleLink && !HasSingleLink(handle)) return false;
        byte delete = 1;
        return SetFileInformationByHandle(handle, 4, ref delete, 1);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        ref byte information, uint size);

    internal static long? DeleteRetainedReplayVerified(string root, string path, FileStamp expected)
    {
        if (expected.Identity == null || !ReplayStorageJournal.IsRecordedRetentionPath(root, path) ||
            ClipLibrary.IsMomentsPath(path) || InspectPath(path, false) != ClipAvailability.Available) return null;
        ReplayStorageJournal.RequireManagedDestination(root, path);
        using var parent = OpenSafeDirectory(Path.GetDirectoryName(path)!);
        string physical = StablePath(parent);
        if (!physical.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)) return null;
        string target = Path.Combine(physical, Path.GetFileName(path));
        long allocated;
        using (var handle = CreateFileW(target, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero))
        {
            if (handle.IsInvalid || IsUnavailable(File.GetAttributes(handle)) || ReadStamp(handle) != expected ||
                !string.Equals(StablePath(handle), target, StringComparison.OrdinalIgnoreCase) ||
                !GetFileInformationByHandleEx(handle, 1, out FileStandardInfo info, 24) ||
                info.Links != 1 || info.DeletePending != 0 || info.Directory != 0) return null;
            ReplayStorageJournal.RequireManagedDestination(root, path);
            byte delete = 1;
            if (!SetFileInformationByHandle(handle, 4, ref delete, 1)) return null;
            allocated = info.AllocationSize;
        }
        return InspectPath(path, false) == ClipAvailability.Missing ? allocated : null;
    }

    internal static bool HasSingleLink(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, 1, out FileStandardInfo info, 24) &&
        info.Links == 1 && info.DeletePending == 0 && info.Directory == 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        internal long AllocationSize, EndOfFile;
        internal uint Links;
        internal byte DeletePending, Directory;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out FileStandardInfo info, uint size);

    // Rename the exact verified file, never a subsequent occupant of its path.
    // Restrict to siblings and derive the destination from the open source's
    // physical volume path, not a mutable drive mapping. No replacement.
    internal static bool TryRenameVerifiedSibling(string source, FileStamp expected, string destination)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (expected.Identity == null || ClipLibrary.IsMomentsPath(source) ||
            ClipLibrary.IsMomentsPath(destination) ||
            !string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase) ||
            InspectPath(source, directory: false) != ClipAvailability.Available)
            return false;
        using var handle = CreateFileW(source, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid || IsUnavailable(File.GetAttributes(handle)) || ReadStamp(handle) != expected)
            return false;

        string physical = StablePath(handle);
        if (!physical.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)) return false;
        string? parent = Path.GetDirectoryName(physical);
        if (parent == null) return false;
        return Rename(handle, Path.Combine(parent, Path.GetFileName(destination)));
    }

    // Move the exact verified file into a pinned directory on the same volume. A
    // rename only: no copy, no replacement and no cross-volume fallback.
    internal static bool TryMoveVerifiedWithinVolume(string source, FileStamp expected, string destination)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (expected.Identity == null || ClipLibrary.IsMomentsPath(source) || ClipLibrary.IsMomentsPath(destination) ||
            InspectPath(source, directory: false) != ClipAvailability.Available)
            return false;
        using var target = OpenSafeDirectory(Path.GetDirectoryName(destination)!);
        using var handle = CreateFileW(source, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid || IsUnavailable(File.GetAttributes(handle)) || ReadStamp(handle) != expected ||
            NativeIdentity(target)?.Volume is not { } volume || NativeIdentity(handle)?.Volume != volume)
            return false;
        string physical = StablePath(target);
        if (!physical.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)) return false;
        return Rename(handle, Path.Combine(physical, Path.GetFileName(destination)));
    }

    // The dirs and the exact single-link file are pinned through the rename.
    // Volume-GUID destinations and no replacement make cross-volume or locked moves fail closed.
    internal static bool TryPlaceReplayMedia(string from, string to, FileStamp expected, bool recovering = false, string? sha256 = null, CancellationToken token = default,
        string? folderMoveRoot = null, bool hashPinned = false)
    {
        // hashPinned: the caller hashed this file and still holds the OpenPinned handle, so the rename
        // shares reading with it and does not read the file again.
        using var source = OpenSafeDirectory(Path.GetDirectoryName(from)!);
        using var target = OpenSafeDirectory(Path.GetDirectoryName(to)!);
        if (NativeIdentity(source)?.Volume is not { } volume || NativeIdentity(target)?.Volume != volume)
            return false;
        string physicalFrom = Path.Combine(StablePath(source), Path.GetFileName(from));
        string physicalTo = Path.Combine(StablePath(target), Path.GetFileName(to));
        using var file = CreateFileW(physicalFrom, 0x80010100, hashPinned ? 1u : 0u, IntPtr.Zero, 3,
            0x00200000 | (sha256 != null ? SequentialScanFlag : 0), IntPtr.Zero);
        if (file.IsInvalid || IsUnavailable(File.GetAttributes(file)) ||
            !(folderMoveRoot == null ? HasSingleLink(file) :
                Recording.SharedReplaySourceProtection.CanRelocateProjectLinks(file,folderMoveRoot)) ||
            !string.Equals(StablePath(file), physicalFrom, StringComparison.OrdinalIgnoreCase))
            return false;
        var actual = ReadStamp(file);
        if (recovering ? !expected.MatchesPublishedRename(actual) : expected != actual) return false;
        if (sha256 != null && !hashPinned && !string.Equals(sha256, HashMedia(file, token), StringComparison.Ordinal)) return false;
        token.ThrowIfCancellationRequested();
        if (!string.Equals(physicalFrom, physicalTo, StringComparison.OrdinalIgnoreCase) && !Rename(file, physicalTo))
            return false;
        // NTFS name tunnelling can change creation time during rename. Keep the exact
        // stamp used by the replay proof, legacy metadata, drafts and catalog IDs.
        if (File.GetCreationTimeUtc(file).Ticks != expected.Created)
            File.SetCreationTimeUtc(file, new DateTime(expected.Created, DateTimeKind.Utc));
        return ReadStamp(file) == expected;
    }

    internal static string HashMedia(SafeFileHandle handle, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        long offset = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = RandomAccess.Read(handle, buffer, offset);
            if (count == 0) break;
            hash.AppendData(buffer, 0, count);
            offset += count;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool Rename(SafeFileHandle handle, string destination)
    {
        byte[] name = Encoding.Unicode.GetBytes(destination);
        int lengthOffset = Marshal.OffsetOf<RenameInfoLayout>(nameof(RenameInfoLayout.FileNameLength)).ToInt32();
        int nameOffset = Marshal.OffsetOf<RenameInfoLayout>(nameof(RenameInfoLayout.FileName)).ToInt32();
        byte[] information = new byte[Math.Max(Marshal.SizeOf<RenameInfoLayout>(), nameOffset + name.Length + sizeof(char))];
        // Zeroed ReplaceIfExists and RootDirectory, byte-counted UTF-16 name.
        BitConverter.GetBytes(name.Length).CopyTo(information, lengthOffset);
        name.CopyTo(information, nameOffset);
        return SetFileInformationByHandle(handle, 3, information, (uint)information.Length);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RenameInfoLayout
    {
        public uint Flags;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public ushort FileName;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        [In] byte[] information, uint size);

    /// <summary>Volume-GUID path bound to an already opened file identity, independent of SUBST drive mappings.</summary>
    internal static string StablePath(SafeFileHandle handle)
    {
        if (handle.IsInvalid || handle.IsClosed) throw new IOException("The verified file handle is unavailable.");
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 1); // VOLUME_NAME_GUID
        if (length >= buffer.Capacity)
        {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 1);
        }
        if (length == 0 || length >= buffer.Capacity)
            throw new IOException("Unable to resolve an identity-stable volume path.");
        return buffer.ToString();
    }

    /// <summary>Pin a checked physical directory against rename or redirection during publication/playback.</summary>
    internal static SafeFileHandle OpenSafeDirectory(string directory)
    {
        if (InspectPath(directory, directory: true) != ClipAvailability.Available)
            throw new IOException("The media directory is unavailable or linked through a reparse point.");
        const uint FileReadAttributes = 0x80;
        const uint OpenReparsePointAndBackup = 0x02200000;
        var handle = CreateFileW(directory, FileReadAttributes, 1, IntPtr.Zero, 3,
            OpenReparsePointAndBackup, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new IOException("Unable to pin the media directory.");
        }
        try
        {
            var attributes = File.GetAttributes(handle);
            if ((attributes & FileAttributes.Directory) == 0 || IsUnavailable(attributes))
                throw new IOException("Media directory changed during validation.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static FileStamp ReadStamp(SafeFileHandle handle)
    {
        var id = NativeIdentity(handle);
        return new(File.GetCreationTimeUtc(handle).Ticks, File.GetLastWriteTimeUtc(handle).Ticks,
            RandomAccess.GetLength(handle), id is { } key ? $"{key.Volume}:{key.Low:X16}{key.High:X16}" : null);
    }

    /// <summary>Full FILE_ID_INFO identity (64-bit volume, 128-bit file ID) of an open handle.
    /// All outputs are zero when the filesystem cannot report one.</summary>
    internal static bool TryReadFileId(SafeFileHandle handle, out ulong volume, out ulong low, out ulong high)
    {
        volume = low = high = 0;
        if (!GetFileInformationByHandleEx(handle, 18, out NativeFileId info, 24) || info.Low == 0 && info.High == 0)
            return false;
        (volume, low, high) = (info.Volume, info.Low, info.High);
        return true;
    }

    private static (string Volume, ulong Low, ulong High)? NativeIdentity(SafeFileHandle handle) =>
        TryReadFileId(handle, out var volume, out var low, out var high) ? ($"{volume:X16}", low, high) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileId { public ulong Volume, Low, High; }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer,
        uint capacity, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        out NativeFileId info, uint size);

    public static bool IsUnavailable(FileAttributes attributes) => (attributes & UnavailableAttributes) != 0;
    public static bool ShouldSkip(FileAttributes attributes) => (attributes & SkipAttributes) != 0;
}

internal readonly record struct FileStamp(long Created, long Modified, long Bytes, string? Identity)
{
    // NTFS filename tunneling can preserve the deleted destination's creation time
    // on rename. Only at publication, bind the new stamp to the same file identity.
    public bool MatchesPublishedRename(FileStamp other) => Identity != null &&
        Identity == other.Identity && Modified == other.Modified && Bytes == other.Bytes;

    public bool SameOccupant(FileStamp other) => Created == other.Created &&
        (Identity != null && Identity == other.Identity ||
         Identity == null && other.Identity == null && Modified == other.Modified && Bytes == other.Bytes);
}

internal sealed record LegacyRead(LegacyMetadataStatus Status, ClipDetails? Details = null);

internal static class LegacyLibraryMetadata
{
    private sealed record Entry(long CreatedTicks, long ModifiedTicks, long Length, ClipDetails? Details);

    internal static string FilePath(string directory, string path) => Path.Combine(directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))) + ".json");

    public static LegacyRead Read(string? directory, string path, FileStamp stamp)
    {
        if (directory == null) return new(LegacyMetadataStatus.None);
        string file = FilePath(directory, path);
        try
        {
            if (LibraryFiles.InspectPath(file, directory: false) is { } state && state != ClipAvailability.Available)
                return new(state == ClipAvailability.Missing ? LegacyMetadataStatus.None : LegacyMetadataStatus.Unreadable);
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 1024 * 1024) return new(LegacyMetadataStatus.Unreadable);
            var entry = JsonSerializer.Deserialize<Entry>(stream);
            if (entry?.Details is not { Game.Length: > 0 } details || details.CapturedAt == default)
                return new(LegacyMetadataStatus.Unreadable);
            if (entry.CreatedTicks != stamp.Created || entry.ModifiedTicks != stamp.Modified || entry.Length != stamp.Bytes)
                return new(LegacyMetadataStatus.StatMismatch);
            return new(LegacyMetadataStatus.Imported, details);
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is JsonException or NotSupportedException)
        {
            return new(LegacyMetadataStatus.Unreadable);
        }
    }
}
