using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace QuickClip.Library;

// A pending entry is separate from the final name. The journal owns an identity, never a
// caller-supplied link path. .partial.mkv is excluded by LibraryFiles.EligibleFile.
internal sealed record ReplayPendingLink(FileStamp Stamp, string? ShortcutHash)
{
    internal string PathFor(ReplayArchiveJob job) => Path.Combine(job.Directory,
        $"{job.Stem} (pending on SSD {job.Id.ToString("N")[..16]})" + (ShortcutHash == null ? ".partial.mkv" : ".lnk"));

    internal static string Temporary(ReplayArchiveJob job) => Path.Combine(job.Directory, $".muninn-{job.Id:N}.pending");

    internal static ReplayPendingLink? Prepare(ReplayArchiveJob job, bool shortcutOnly)
    {
        string temp = Temporary(job);
        string target = job.Original.Path;
        string? hash = null;
        try
        {
            if (LibraryFiles.InspectPath(temp, false) != ClipAvailability.Missing) return null;
            if (shortcutOnly || !CreateSymbolicLinkW(temp, target, 2)) // ALLOW_UNPRIVILEGED_CREATE, file only
            {
                byte[] bytes = Shortcut(target);
                if (!string.Equals(ReadShortcut(bytes), target, StringComparison.OrdinalIgnoreCase)) return null;
                hash = Convert.ToHexString(SHA256.HashData(bytes));
                using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            using var handle = LibraryFiles.OpenPendingEntry(temp);
            if (handle.IsInvalid) return null;
            var entry = new ReplayPendingLink(LibraryFiles.ReadStamp(handle), hash);
            entry.Verify(handle, job, temp);
            return entry;
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is COMException or InvalidCastException)
        {
            // No shell support or no permission to create a placeholder must not prevent a real archive.
            Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "pending-link-unavailable", code = ex.HResult });
            return null;
        }
    }

    internal void Verify(SafeFileHandle handle, ReplayArchiveJob job, string path)
    {
        if (!Stamp.MatchesPublishedRename(LibraryFiles.ReadStamp(handle)) || !LibraryFiles.HasSingleLink(handle) ||
            !string.Equals(LibraryFiles.StablePath(handle), Path.Combine(job.PhysicalDirectory, Path.GetFileName(path)),
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("Pending entry ownership changed.");

        var attributes = File.GetAttributes(handle);
        if (ShortcutHash != null)
        {
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 ||
                Stamp.Bytes is <= 0 or > 65536 || !MatchesShortcut(handle, ShortcutHash))
                throw new IOException("Pending shortcut changed.");
            return;
        }

        // Inspect the link itself under the delete handle. Never open or resolve a substituted target.
        byte[] data = new byte[16384];
        if (!attributes.HasFlag(FileAttributes.ReparsePoint) ||
            !DeviceIoControl(handle, 0x000900A8, IntPtr.Zero, 0, data, data.Length, out int size, IntPtr.Zero) ||
            size < 20 || BitConverter.ToUInt32(data, 0) != 0xA000000C || BitConverter.ToUInt32(data, 16) != 0)
            throw new IOException("Pending entry is not an absolute file symlink.");
        int start = 20 + BitConverter.ToUInt16(data, 8);
        int length = BitConverter.ToUInt16(data, 10);
        if (start + length > size || Encoding.Unicode.GetString(data, start, length) != @"\??\" + job.Original.Path)
            throw new IOException("Pending symlink target changed.");
    }

    private bool MatchesShortcut(SafeFileHandle handle, string expected)
    {
        byte[] bytes = new byte[checked((int)Stamp.Bytes)];
        return RandomAccess.Read(handle, bytes, 0) == bytes.Length &&
            Convert.ToHexString(SHA256.HashData(bytes)) == expected;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CreateSymbolicLinkW(string link, string target, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, int inputSize,
        [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);

    // Serialize through memory. IPersistFile.Save would overwrite a path before we could verify its owner.
    private static byte[] Shortcut(string target)
    {
        var link = NewLink();
        var stream = SHCreateMemStream(null, 0);
        try
        {
            link.SetPath(target);
            ((IPersistStream)link).Save(stream, true);
            stream.Stat(out var stat, 1);
            if (stat.cbSize is <= 0 or > 65536) throw new IOException("Invalid shortcut size.");
            byte[] bytes = new byte[(int)stat.cbSize];
            stream.Seek(0, 0, IntPtr.Zero);
            stream.Read(bytes, bytes.Length, IntPtr.Zero);
            return bytes;
        }
        finally { Marshal.FinalReleaseComObject(stream); Marshal.FinalReleaseComObject(link); }
    }

    internal static string ReadShortcut(byte[] bytes)
    {
        var link = NewLink();
        var stream = SHCreateMemStream(bytes, (uint)bytes.Length);
        try
        {
            ((IPersistStream)link).Load(stream);
            var path = new StringBuilder(32768);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH, no shell search or execution
            return path.ToString();
        }
        finally { Marshal.FinalReleaseComObject(stream); Marshal.FinalReleaseComObject(link); }
    }

    private static IShellLink NewLink() => (IShellLink)Activator.CreateInstance(Type.GetTypeFromCLSID(
        new("00021401-0000-0000-C000-000000000046"), throwOnError: true)!)!;

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern IStream SHCreateMemStream(byte[]? bytes, uint length);

    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistStream
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load(IStream stream);
        void Save(IStream stream, [MarshalAs(UnmanagedType.Bool)] bool clear);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, IntPtr data, uint flags);
        void GetIDList(); void SetIDList(); void GetDescription(); void SetDescription();
        void GetWorkingDirectory(); void SetWorkingDirectory(); void GetArguments(); void SetArguments();
        void GetHotkey(); void SetHotkey(); void GetShowCmd(); void SetShowCmd();
        void GetIconLocation(); void SetIconLocation(); void SetRelativePath(); void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}

internal static partial class LibraryFiles
{
    internal static SafeFileHandle OpenPendingEntry(string path) =>
        CreateFileW(path, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);

    // The caller pins the authorized directory. A missing entry is fine on restart or after user deletion.
    internal static bool TryUpdatePendingEntry(ReplayArchiveJob job, bool retire)
    {
        try
        {
            UpdatePendingEntry(job, retire);
            return true;
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "pending-link-conflict", job.Id, retire, code = ex.HResult });
            return false;
        }
    }

    private static void UpdatePendingEntry(ReplayArchiveJob job, bool retire)
    {
        if (job.Pending is not { } entry) return;
        string visible = entry.PathFor(job);
        string temp = ReplayPendingLink.Temporary(job);
        using var staged = OpenPendingEntry(temp);
        if (!staged.IsInvalid)
        {
            entry.Verify(staged, job, temp);
            if (!retire && Rename(staged, Path.Combine(job.PhysicalDirectory, Path.GetFileName(visible)))) return;
            DeleteEntry(staged);
            return;
        }
        if (Marshal.GetLastWin32Error() != 2) throw new IOException("Cannot verify pending entry.");
        using var published = OpenPendingEntry(visible);
        if (published.IsInvalid)
        {
            if (Marshal.GetLastWin32Error() == 2) return;
            throw new IOException("Cannot open pending entry.");
        }
        entry.Verify(published, job, visible);
        if (retire) DeleteEntry(published);

        static void DeleteEntry(SafeFileHandle file)
        {
            byte delete = 1;
            if (!SetFileInformationByHandle(file, 4, ref delete, 1))
                throw new IOException("Cannot retire the pending entry.");
        }
    }
}
