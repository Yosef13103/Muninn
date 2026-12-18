using System.IO;

namespace Muninn.NativeUi;

internal static class NativePreviewGate
{
    private const string FixturesRoot = @"F:\Projects\Codes\Muninn\5. Data\Fixtures";
    private const string Prefix = "native-core-preview-";
    private const string Marker = "muninn-native-disposable-v1";

    private static string[]? admittedRoots;
    internal static string? AdmittedMediaRoot => Volatile.Read(ref admittedRoots)?[1];
    internal static bool Protected => Volatile.Read(ref admittedRoots) != null;

    internal static bool Admit()
    {
        if (!Allowed() || !TryValidateProfile(FixturesRoot,
            Environment.GetEnvironmentVariable(AppProfile.PersonalDataVariable), out var media)) return false;
        var profile = Path.GetFullPath(Environment.GetEnvironmentVariable(AppProfile.PersonalDataVariable)!);
        Interlocked.CompareExchange(ref admittedRoots, [profile, media], null);
        return true;
    }

    internal static bool PermitsPath(string path, bool directory, bool allowMissing = false)
    {
        var roots = Volatile.Read(ref admittedRoots);
        return roots == null || roots.Any(root => IsContained(path, root, directory, allowMissing));
    }

    internal static bool IsContained(string path, string root, bool directory, bool allowMissing = false)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(root)) return false;
            // Import/copy stages use a pinned volume-GUID path, not a mutable
            // drive alias. Resolve only against the already admitted logical
            // root; never accept an arbitrary device path or relax containment.
            if (path.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
                return IsStableContained(path, root, directory, allowMissing);
            path = Path.GetFullPath(path);
            root = Path.GetFullPath(root);
            string relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;
            if (!directory && relative == ".") return false;
            for (string? current = path; current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
                }
                catch (FileNotFoundException) when (allowMissing) { }
                catch (DirectoryNotFoundException) when (allowMissing) { }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private static bool IsStableContained(string path, string root, bool directory, bool allowMissing)
    {
        using var rootHandle = Library.LibraryFiles.OpenSafeDirectory(root);
        string physicalRoot = Path.TrimEndingDirectorySeparator(Library.LibraryFiles.StablePath(rootHandle));
        if (string.Equals(path, physicalRoot, StringComparison.OrdinalIgnoreCase)) return directory;
        string prefix = physicalRoot + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        string suffix = path[prefix.Length..];
        if (suffix.Split(Path.DirectorySeparatorChar).Any(part => !Discovery.CatalogPaths.SafeLeaf(part))) return false;
        string logical = Path.Combine(root, suffix);
        if (!IsContained(logical, root, directory, allowMissing)) return false;

        // Check the actual existing parent by handle as well as its logical
        // ancestors. This binds both spellings to the same physical directory.
        string? parent = directory && Directory.Exists(logical) ? logical : Path.GetDirectoryName(logical);
        if (parent == null) return false;
        using var parentHandle = Library.LibraryFiles.OpenSafeDirectory(parent);
        string expected = Path.GetRelativePath(root, parent) is "." ? physicalRoot :
            Path.Combine(physicalRoot, Path.GetRelativePath(root, parent));
        return string.Equals(Library.LibraryFiles.StablePath(parentHandle), expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool PermitsScan(Discovery.CatalogRequest request, Func<string, bool> allowedRoot) =>
        !request.DiscoverSteam && !request.DiscoverEpic && !request.DiscoverGog &&
        request.Launchers.IsDefaultOrEmpty && request.SteamLibraryRoots.IsDefaultOrEmpty &&
        request.GameRoots.All(root => allowedRoot(root.Path));

    internal static bool Allowed()
    {
        try
        {
            if (!AppProfile.IsPersonal || AppProfile.UsesDefaultDataRoot) return false;
            var profile = Environment.GetEnvironmentVariable(AppProfile.PersonalDataVariable);
            // Validate the disposable profile before loading its settings.
            if (!TryValidateProfile(FixturesRoot, profile, out var expectedMedia)) return false;
            var settings = AppSettings.Current;
            return ValidateMedia(expectedMedia, settings.ClipsFolder, settings.AdditionalClipSources);
        }
        catch { return false; }
    }

    internal static bool TryValidateProfile(string fixturesRoot, string? profile, out string expectedMedia)
    {
        expectedMedia = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(profile) || !Path.IsPathFullyQualified(profile)) return false;
            string root = Path.GetFullPath(profile);
            string name = Path.GetFileName(root);
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name[Prefix.Length..], "N", out _)) return false;
            string fixtures = Path.GetFullPath(fixturesRoot);
            if (!string.Equals(Path.GetDirectoryName(root), fixtures,
                    StringComparison.OrdinalIgnoreCase)) return false;
            if (!SafeTree(root)) return false;
            string marker = Path.Combine(root, "native-preview.marker");
            if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != Marker) return false;
            // Match the contained launcher: separate media directory, same unique fixture ID.
            expectedMedia = Path.Combine(fixtures, "Media", name);
            return true;
        }
        catch { return false; }
    }

    internal static bool ValidateMedia(string expectedMedia, string? clipsFolder, string[]? additionalSources)
    {
        try
        {
            if (additionalSources is not { Length: 0 } ||
                string.IsNullOrWhiteSpace(clipsFolder) || !Path.IsPathFullyQualified(clipsFolder))
                return false;
            if (!string.Equals(Path.GetFullPath(clipsFolder), expectedMedia,
                    StringComparison.OrdinalIgnoreCase)) return false;
            return SafeTree(expectedMedia);
        }
        catch { return false; }
    }

    private static bool SafeTree(string root)
    {
        if (!Directory.Exists(root)) return false;
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        var stack = new Stack<string>();
        stack.Push(root);
        int count = 0;
        while (stack.TryPop(out var current))
            foreach (var item in Directory.EnumerateFileSystemEntries(current))
            {
                if (++count > 10000) return false;
                var attrs = File.GetAttributes(item);
                if ((attrs & FileAttributes.ReparsePoint) != 0) return false;
                if ((attrs & FileAttributes.Directory) != 0) stack.Push(item);
            }
        return true;
    }
}
