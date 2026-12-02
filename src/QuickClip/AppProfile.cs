using System.Security.Cryptography;
using System.Text;

namespace QuickClip;

/// <summary>
/// Separates Muninn's (the personal build's) persisted data and process identity from upstream QuickClip and from
/// the earlier QuickClip Personal install. Nothing is migrated from either.
/// </summary>
internal static class AppProfile
{
#if QUICKCLIP_PERSONAL
    public static bool IsPersonal => true;
#else
    public static bool IsPersonal => false;
#endif

    internal const string PersonalName = "Muninn";
    internal const string PersonalDataVariable = "MUNINN_DATA_DIR";
    internal const string LegacyPersonalDataVariable = "QUICKCLIP_PERSONAL_DATA_DIR";

    public static string Name => IsPersonal ? PersonalName : "QuickClip";
    private static string InstanceId => !IsPersonal ? "QuickClip.Instance"
        : PortableRoot.Value is string root ? "Muninn.Instance." + ProfileKey(root) : "Muninn.Instance";
    public static string MutexName => @"Local\" + InstanceId;
    public static string PipeName => InstanceId + "." + Environment.UserName;

    private static readonly Lazy<string?> PortableRoot = new(ReadPortableRoot);
    internal static string? TestRoot { private get; set; }
    private static string? DataRoot => TestRoot ?? PortableRoot.Value;
    internal static bool UsesDefaultDataRoot => DataRoot == null;

    public static string SettingsDirectory => DirectoryFor(Environment.SpecialFolder.ApplicationData, "settings", Name);
    public static string LocalDirectory => DirectoryFor(Environment.SpecialFolder.LocalApplicationData, "local", Name);
    public static string ClipsDirectory => DirectoryFor(Environment.SpecialFolder.MyVideos, "clips", Name);
    public static string SharedDirectory => DirectoryFor(Environment.SpecialFolder.MyVideos, "shared", Name + " Shared");
    public static string TempDirectory => DataRoot is string root ? Path.Combine(root, "temp") : Path.Combine(Path.GetTempPath(), Name);

    private static string DirectoryFor(Environment.SpecialFolder folder, string portableName, string name) =>
        DataRoot is string root ? Path.Combine(root, portableName) : Path.Combine(Environment.GetFolderPath(folder), name);

    private static string? ReadPortableRoot() => !IsPersonal ? null : ResolvePortableRoot(
        Environment.GetEnvironmentVariable(PersonalDataVariable),
        Environment.GetEnvironmentVariable(LegacyPersonalDataVariable));

    /// <summary>
    /// Muninn's own variable wins. A process that only has the earlier QuickClip Personal variable stays inside that
    /// scratch root (never the real default profile), in a subfolder so the two apps' files are never shared.
    /// </summary>
    internal static string? ResolvePortableRoot(string? own, string? legacy)
    {
        if (own is { Length: > 0 }) return FullRoot(own, PersonalDataVariable);
        if (legacy is { Length: > 0 }) return Path.Combine(FullRoot(legacy, LegacyPersonalDataVariable), PersonalName);
        return null;
    }

    private static string FullRoot(string path, string variable) => Path.IsPathFullyQualified(path)
        ? Path.GetFullPath(path)
        : throw new InvalidOperationException(variable + " must be an absolute directory path.");

    private static string ProfileKey(string root) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(root).ToUpperInvariant())))[..24];
}
