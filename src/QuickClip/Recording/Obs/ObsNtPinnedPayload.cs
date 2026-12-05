using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace QuickClip.Recording.Obs;

// Pins must come from the reviewed deployment, never from the child, user
// settings, or a manifest adjacent to the binaries. The staging directory
// and loader closure must be owned by that deployment.
internal sealed class ObsNtPinnedPayload : IDisposable
{
    private readonly List<FileStream> _files = [];
    internal string Executable { get; }

    internal ObsNtPinnedPayload(string executable, IReadOnlyDictionary<string, string> pins)
    {
        if (!Path.IsPathFullyQualified(executable))
            throw new ArgumentException("OBS producer path must be absolute.", nameof(executable));
        Executable = Path.GetFullPath(executable);
        string root = Path.GetDirectoryName(Executable)!;
        var expected = new Dictionary<string, string>(pins, StringComparer.OrdinalIgnoreCase);
        if (!expected.ContainsKey(Path.GetFileName(Executable)))
            throw new InvalidOperationException("OBS producer executable is not pinned.");

        for (DirectoryInfo? directory = new(root); directory != null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("OBS producer staging uses a reparse point.");
        if (!expected.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(Directory.EnumerateFileSystemEntries(root).Select(path => Path.GetFileName(path)!)))
            throw new IOException("OBS producer staging does not match its pinned closure.");
        try
        {
            foreach (var (name, sha) in expected)
            {
                if (name != Path.GetFileName(name) || name.Contains(':') || sha.Length != 64 || !sha.All(Uri.IsHexDigit))
                    throw new ArgumentException("Invalid OBS producer file pin.", nameof(pins));
                string path = Path.Combine(root, name);
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new IOException("OBS producer pin is not a regular file.");
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                _files.Add(stream);
                if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(sha, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("OBS producer payload hash mismatch.");
            }
        }
        catch { Dispose(); throw; }
    }

    internal bool MatchesImage(SafeProcessHandle process)
    {
        var path = new StringBuilder(32768);
        uint length = (uint)path.Capacity;
        return QueryFullProcessImageNameW(process, 0, path, ref length) &&
            StringComparer.OrdinalIgnoreCase.Equals(Executable, path.ToString());
    }

    public void Dispose()
    {
        foreach (var stream in _files) stream.Dispose();
        _files.Clear();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);
}
