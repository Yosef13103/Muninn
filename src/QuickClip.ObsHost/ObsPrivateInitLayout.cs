using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace QuickClip.ObsHost;

// Stock 33.0.3 resolves installer inputs relative to CWD and creates
// plugin_config/win-capture/.temp before it starts the compatibility updater.
// Seal those paths in a *disposable* trial tree. This is a local filesystem
// guard, not authorization to load the module or proof of network/target
// isolation. Keep it held until the host has finished all native teardown.
internal sealed class ObsPrivateInitLayout : IDisposable
{
    private readonly List<SafeFileHandle> directories = [];
    private readonly List<FileStream> sentinels = [];
    private DirectoryInfo? cache;
    private byte[]? originalAcl;
    private string? moduleLocalCwd;
    private bool disposed;
    internal string CachePath => cache!.FullName;
    internal string TempPath => Path.Combine(CachePath, ".temp");

    internal static ObsPrivateInitLayout PrepareModuleLocal(string scratch, string runtime)
    {
        if (!Path.IsPathFullyQualified(scratch) || !Path.IsPathFullyQualified(runtime))
            throw new IOException("Module-local OBS paths must be absolute.");
        scratch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scratch));
        if (!string.Equals(scratch, Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Module-local OBS working directory changed.");
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } sid || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new IOException("Module-local OBS requires an unelevated user.");

        var cwd = new DirectoryInfo(scratch);
        var root = cwd.Parent?.Parent;
        if (root == null || cwd.Name != "cwd" || cwd.Parent?.Name != "host" ||
            !root.Name.StartsWith("obs-init-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(root.Name[9..], "N", out _) ||
            Path.GetPathRoot(scratch) is not { Length: 3 } ||
            Path.Combine(root.FullName, "core", "win-capture", "data", "graphics-hook64.dll").Length >= 260)
            throw new IOException("Module-local OBS scratch path is invalid.");

        var result = new ObsPrivateInitLayout { moduleLocalCwd = cwd.FullName };
        try
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in new[] { cwd.FullName, AppContext.BaseDirectory,
                Path.Combine(runtime, "bin", "64bit"), Path.Combine(runtime, "core", "win-capture"),
                Path.Combine(runtime, "data", "libobs"), Path.Combine(runtime, "core", "win-capture", "data") })
            {
                for (DirectoryInfo? ancestor = new(directory); ancestor != null; ancestor = ancestor.Parent)
                    if (paths.Add(ancestor.FullName)) result.directories.Add(PinDirectory(ancestor.FullName));
            }

            if (Directory.EnumerateFileSystemEntries(scratch).Any())
                throw new IOException("Module-local OBS scratch is not fresh.");
            foreach (string path in new[] { Path.Combine(root.FullName, "data"), Path.Combine(root.FullName, "core"), Path.Combine(scratch, "data") })
                result.sentinels.Add(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read));

            result.SealUpdaterCache(scratch, sid);
            result.RequireModuleLocal();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal void RequireModuleLocal()
    {
        if (disposed || !string.Equals(moduleLocalCwd, Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory),
                StringComparison.OrdinalIgnoreCase) || directories.Any(h => h.IsClosed || h.IsInvalid) ||
            sentinels.Count != 3 || sentinels.Any(s => s.SafeFileHandle.IsClosed || s.SafeFileHandle.IsInvalid ||
                (File.GetAttributes(s.Name) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
            throw new IOException("Module-local OBS layout changed.");
        RequireSealed();
    }

    internal static ObsPrivateInitLayout Prepare(string scratch)
    {
        if (!Path.IsPathFullyQualified(scratch))
            throw new IOException("Private OBS scratch must be absolute.");
        scratch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scratch));
        var host = Directory.GetParent(scratch);
        var root = host?.Parent;
        if (host == null || root == null || host.Name != "host" || Path.GetFileName(scratch) != "cwd" ||
            !root.Name.StartsWith("obs-trial-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(root.Name[10..], "N", out _) ||
            Path.GetPathRoot(scratch) is not { Length: 3 } ||
            Path.Combine(root.FullName, "core", "win-capture", "data", "graphics-hook64.dll").Length >= 260)
            throw new IOException("Private OBS scratch layout is invalid.");
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } sid ||
            new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new IOException("Private OBS layout requires an unelevated user.");

        var result = new ObsPrivateInitLayout();
        try
        {
            // Pin every directory on the resolved local path without delete
            // sharing; a rename or reparse cannot change the two-level CWD root
            // while these handles are retained.
            var ancestors = new Stack<string>();
            for (DirectoryInfo? dir = new(scratch); dir != null; dir = dir.Parent)
                ancestors.Push(dir.FullName);
            while (ancestors.Count > 0) result.directories.Add(PinDirectory(ancestors.Pop()));

            if (Directory.EnumerateFileSystemEntries(scratch).Any() ||
                Directory.EnumerateFileSystemEntries(root.FullName).Any(path =>
                    (string.Equals(Path.GetFileName(path), "data", StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileName(path), "core", StringComparison.OrdinalIgnoreCase))))
                throw new IOException("Private OBS scratch is not fresh.");

            // A locked ordinary file occupies the directory name, so neither
            // relative libobs lookup nor win-capture installer input can appear.
            foreach (string path in new[] { Path.Combine(root.FullName, "data"), Path.Combine(root.FullName, "core"), Path.Combine(scratch, "data") })
                result.sentinels.Add(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read));

            result.SealUpdaterCache(scratch, sid);
            result.RequireSealed();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    // Only a newly created, pinned cache in the disposable CWD may receive
    // an ACL. Never adopt a preexisting directory (including a reparse point).
    private void SealUpdaterCache(string scratch, SecurityIdentifier sid)
    {
        string config = Path.Combine(scratch, "plugin_config");
        CreateFreshDirectory(config);
        directories.Add(PinDirectory(config));
        string path = Path.Combine(config, "win-capture");
        CreateFreshDirectory(path);
        directories.Add(PinDirectory(path));
        cache = new DirectoryInfo(path);

        // An existing .temp is NOT adequate: libobs treats ERROR_ALREADY_EXISTS
        // as nonfatal. OBS 33.0.3 returns before updater thread creation on error.
        var restricted = cache.GetAccessControl(AccessControlSections.Access);
        originalAcl = restricted.GetSecurityDescriptorBinaryForm();
        restricted.AddAccessRule(new FileSystemAccessRule(sid,
            FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
        cache.SetAccessControl(restricted);
    }

    private static void CreateFreshDirectory(string path)
    {
        if (!CreateDirectoryW(path, IntPtr.Zero))
            throw new IOException("Private OBS updater directory is not fresh.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal void RequireSealed()
    {
        if (disposed || cache == null || originalAcl == null ||
            directories.Any(h => h.IsClosed || h.IsInvalid) ||
            sentinels.Count != 3 || sentinels.Any(s => s.SafeFileHandle.IsClosed || s.SafeFileHandle.IsInvalid ||
                (File.GetAttributes(s.Name) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) ||
            Directory.EnumerateFileSystemEntries(CachePath).Any())
            throw new IOException("Private OBS layout changed.");
        // This is the same CreateDirectoryW failure the pinned libobs
        // os_mkdir implementation must translate to MKDIR_ERROR. Never accept
        // an already-existing directory or a successful create.
        bool created = CreateDirectoryW(TempPath, IntPtr.Zero);
        int error = Marshal.GetLastPInvokeError();
        if (created || error != 5 || Path.Exists(TempPath))
            throw new IOException("Private OBS updater cache creation was not denied.");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            // Restore only the disposable cache ACL while its directory handle
            // still pins the path. The supervisor owns removal of the tree.
            if (cache != null && originalAcl != null)
            {
                var restore = new DirectorySecurity();
                restore.SetSecurityDescriptorBinaryForm(originalAcl, AccessControlSections.Access);
                cache.SetAccessControl(restore);
            }
        }
        finally
        {
            foreach (var stream in sentinels) stream.Dispose();
            for (int i = directories.Count - 1; i >= 0; --i) directories[i].Dispose();
        }
    }

    private static SafeFileHandle PinDirectory(string path)
    {
        // FILE_READ_ATTRIBUTES alone does not participate in file sharing
        // enforcement. Request FILE_LIST_DIRECTORY as well, so no-delete
        // sharing really pins this directory (including an empty cache).
        var handle = CreateFileW(path, 0x81, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out var info, 8) ||
            (info.Attributes & (uint)FileAttributes.Directory) == 0 ||
            (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException("Private OBS directory could not be pinned.", new Win32Exception(error));
        }
        return handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTagInfo { internal uint Attributes, ReparseTag; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass,
        out AttributeTagInfo info, uint bytes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr security);
}
