using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace QuickClip.Updates;

/// <summary>Explicit snapshot of the earlier install registration, captured by a separately authorized caller.</summary>
internal sealed record LegacyInstallRegistration(string Executable, string InstallLocation,
    string DisplayVersion, string UninstallString);

internal sealed record LegacyMigrationBridgeEvidence(string Executable, string Package, AppVersion CurrentVersion,
    AppVersion BridgeVersion, long PackageBytes, string PackageSha256, int OwnedFileCount);

/// <summary>
/// Offline preflight for a legacy-compatible intermediate setup. Does not enable the updater, execute a package,
/// read or write registry values, authorize migration, or establish that a bridge payload is safe.
/// The release asset must come from a separately verified trusted feed; matching metadata is not authentication.
/// </summary>
internal static class LegacyMigrationBridgePreflight
{
    internal const string LegacyProduct = "QuickClip Personal";
    internal const string LegacyProtocol = "QuickClip Personal setup (in-place update v1)";
    private static readonly Regex Uninstaller = new(@"^unins[0-9]{3}\.(exe|dat|msg)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UnsafeComponent = new(@"[. ]$|^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly char[] InvalidInventory = ['/', ':', '*', '?', '"', '<', '>', '|'];

    public static LegacyMigrationBridgeEvidence Verify(LegacyInstallRegistration registration,
        AppVersion current, ReleaseInfo release, string packagePath)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(release);
        if (current.IsPrerelease || !Updater.TryPersonalVersion(release.Tag, out var version) ||
            version != release.Version || !(version > current))
            throw new InvalidOperationException("A newer exact stable legacy release tag is required.");
        string name = $"QuickClip-Personal-{version}-setup.exe";
        var asset = release.Setup;
        if (asset == null || asset.Url != $"https://github.com/{Updater.PersonalRepository}/releases/download/{release.Tag}/{name}" ||
            !Updater.HasPersonalPackagePin(asset.Size, asset.Sha256))
            throw new InvalidOperationException("The legacy setup asset does not match its release metadata.");

        string executable = OrdinaryFullPath(registration.Executable);
        string root = Path.GetDirectoryName(executable)!;
        string package = OrdinaryFullPath(packagePath);
        if (!Path.GetFileName(executable).Equals("QuickClip.exe", StringComparison.OrdinalIgnoreCase) ||
            !OrdinaryFullPath(registration.InstallLocation).Equals(root, StringComparison.OrdinalIgnoreCase) ||
            registration.DisplayVersion != current.ToString() ||
            registration.UninstallString.Length < 3 || registration.UninstallString[0] != '"' ||
            registration.UninstallString[^1] != '"')
            throw new InvalidOperationException("The legacy installation registration does not match.");
        string uninstaller = OrdinaryFullPath(registration.UninstallString[1..^1]);
        if (!Path.GetDirectoryName(uninstaller)!.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            !Uninstaller.IsMatch(Path.GetFileName(uninstaller)) ||
            !Path.GetExtension(uninstaller).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(uninstaller))
            throw new InvalidOperationException("The registered legacy uninstaller does not match.");
        if (Path.GetFileName(package) != name || package.StartsWith(root + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The bridge package must have the exact legacy asset name outside the install root.");

        using var exeLock = File.Open(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var packageLock = File.Open(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        RequireVersion(executable, current, LegacyProduct, product: true);
        RequireVersion(package, version, LegacyProtocol, product: false);
        string digest = Convert.ToHexString(SHA256.HashData(packageLock));
        if (packageLock.Length != asset.Size || !digest.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The bridge setup failed length or SHA-256 verification.");
        int owned = VerifyInventory(root);
        return new(executable, package, current, version, packageLock.Length, digest, owned);
    }

    private static void RequireVersion(string path, AppVersion version, string identity, bool product)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        if ((product ? info.ProductName : info.FileDescription)?.TrimEnd(' ') != identity ||
            (info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) !=
            (version.Major, version.Minor, version.Patch, 0))
            throw new InvalidOperationException($"Expected {identity} {version}.0.");
    }

    private static int VerifyInventory(string root)
    {
        string inventory = Path.Combine(root, PersonalInstaller.Inventory);
        PersonalInstaller.RequireOrdinaryPath(inventory);
        using var input = File.Open(inventory, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 4 * 1024 * 1024) throw new InvalidOperationException("Legacy inventory too large.");
        using var reader = new StreamReader(input);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };
        while (reader.ReadLine() is string name)
        {
            if (name.Split('\\').Any(part => part.Length == 0 || part.IndexOfAny(InvalidInventory) >= 0 ||
                part.Any(char.IsControl) || UnsafeComponent.IsMatch(part)) || !files.Add(name))
                throw new InvalidOperationException("Unsafe or duplicate legacy inventory entry.");
            for (string? parent = Path.GetDirectoryName(name); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                directories.Add(parent);
        }
        if (!files.Contains("QuickClip.exe"))
            throw new InvalidOperationException("The legacy inventory is incomplete.");
        files.Add(PersonalInstaller.Inventory);
        foreach (string path in Directory.EnumerateFiles(root, "unins*"))
            if (Uninstaller.IsMatch(Path.GetFileName(path))) files.Add(Path.GetFileName(path));

        foreach (string relative in directories)
        {
            string directory = Path.Combine(root, relative);
            PersonalInstaller.RequireOrdinaryPath(directory);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                PersonalInstaller.RequireOrdinaryPath(path);
                string rel = Path.GetRelativePath(root, path);
                if (!files.Contains(rel) && !directories.Contains(rel))
                    throw new InvalidOperationException("The legacy installation has unowned files.");
            }
        }
        foreach (string relative in files)
        {
            string path = Path.Combine(root, relative);
            PersonalInstaller.RequireOrdinaryPath(path);
            if (!File.Exists(path)) throw new InvalidOperationException("A legacy inventory file is missing.");
        }
        return files.Count;
    }

    private static string OrdinaryFullPath(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("An absolute local path is required.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length <= 3 || full.IndexOf(':', 2) >= 0)
            throw new InvalidOperationException("An ordinary local file or directory is required.");
        PersonalInstaller.RequireOrdinaryPath(full);
        return full;
    }
}
