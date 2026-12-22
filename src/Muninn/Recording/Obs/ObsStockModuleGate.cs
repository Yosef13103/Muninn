namespace Muninn.Recording.Obs;

/// <summary>Read-only facts about what a stock OBS capture module's initialization would collide with.</summary>
internal readonly record struct StockModuleEnvironment(bool HookDirectoryPresent, bool VulkanLayerRegistered, bool InstalledObsPresent);

/// <summary>
/// Decides whether the libobs host may open and initialize a stock OBS module. Opening is in-process, but the
/// stock win-capture 32.2.2 obs_module_load acts on the whole machine (P4 and P17-03A-STOP evidence): it starts the
/// compatibility updater (network), copies graphics-hook files to ProgramData\obs-studio-hook and changes their ACL,
/// registers the obs-vulkan implicit layer in HKLM/HKCU, and runs the get-graphics-offsets helpers. Each effect must be
/// approved explicitly and nothing already owned by an installed OBS may be present; otherwise the module is refused.
/// </summary>
internal static class ObsStockModuleGate
{
    internal const string RevokePrefix = @"Local\MuninnObsRevoke-";
    internal static bool ValidRevokeEvent(string? name) =>
        name != null && name.Length == RevokePrefix.Length + 32 &&
        name.StartsWith(RevokePrefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(name.AsSpan(RevokePrefix.Length), "N", out _);

    internal const string WinCapture = "win-capture";

    internal const string BundledVersion = "33.0.3";
    internal const string BundledCoreHash = "4AA1EFD403D8C61A54C2E72D04C9B94DAD9D53F0D96CD5D6E61B2FC218B67F0F";
    internal static string BundledRuntime(string appDirectory) =>
        Path.GetFullPath(Path.Combine(appDirectory, "obs-trial", "runtime"));

    // Historical installed OBS diagnostic.
    internal const string InstalledVersion = "33.0.0";
    internal const string InstalledSetupApproval = "obs-33.0.0-normal-initialization-v1";
    internal const string InstalledCoreHash = "8A3ADD506F0B77B3BDEB96700E616191239F9C3718182571BBE59B9EE2ACE7DD";
    internal static string InstalledRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio");
    internal static bool HasInstalledApproval(string? approval) => approval == InstalledSetupApproval;
    internal const string InstalledSetupDescription =
        "Use the installed OBS 33.0.0 game-capture module. Normal OBS initialization may update compatibility data, run its graphics helpers and maintain its shared hook files, permissions and Vulkan registration. This does not enable recording by itself.";

    private const string InstalledData = "core/win-capture/data/";
    private const string Hook64Sha256 = "C37F441229C321DAFC98DC7F2176ACC778AAE3B967941FD21A3B6A23865021C2";
    private static readonly (string Path, string Sha256)[] InstalledPins =
    [
        ("bin/64bit/obs.dll", "8A3ADD506F0B77B3BDEB96700E616191239F9C3718182571BBE59B9EE2ACE7DD"),
        ("bin/64bit/libobs-d3d11.dll", "4FD19906C7AF1E9DA6517060CFC0F754FCC2E27CDA3CB4E031EF0D36A818F664"),
        ("core/win-capture/win-capture.dll", "1C30ED824212102A7457F22C1301D84FB2475AA0F2A90F9952FC360FAFAB0DA0"),
        (InstalledData + "graphics-hook64.dll", Hook64Sha256),
    ];
    private static readonly string[] SharedFiles =
        ["graphics-hook64.dll", "graphics-hook32.dll", "obs-vulkan64.json", "obs-vulkan32.json"];

    // Read-only preflight for the supported installed layout. Core and x64 hook pins identify
    // the reviewed candidate. Shared-file parity alone cannot qualify the runtime or authorize init.
    internal static IReadOnlyList<string> InstalledLayoutRefusals(
        Func<string, string?> installedHash, Func<string, string?> sharedHash)
    {
        var refusals = new List<string>();
        foreach (var (path, expected) in InstalledPins)
            if (!StringComparer.OrdinalIgnoreCase.Equals(installedHash(path), expected))
                refusals.Add("installed:" + path);

        foreach (string file in SharedFiles)
        {
            string? expected = file == "graphics-hook64.dll" ? Hook64Sha256 : installedHash(InstalledData + file);
            if (expected is not { Length: 64 } || !expected.All(Uri.IsHexDigit))
            {
                refusals.Add("installed:" + InstalledData + file);
                continue;
            }
            if (!StringComparer.OrdinalIgnoreCase.Equals(sharedHash(file), expected))
                refusals.Add("shared:" + file);
        }
        return refusals;
    }

    // P17 demonstrated private OpenGL capture on one historical host. The
    // current host has no trusted containment broker for module initialization
    // or exact owned-source isolation. Pins, a scratch cwd and a refusing proxy
    // do not establish either. Keep the original backend intact, but do not
    // allow flags, a named event or a portable profile to waive this gate.
    internal static string? PrivateTrialRefusal =>
        "Private OBS game hook unavailable: verified isolation and stock-module initialization containment are required.";

    internal static void RequirePrivateTrialAdmission()
    {
        if (PrivateTrialRefusal is { } refusal) throw new InvalidOperationException(refusal);
    }

    internal static readonly string[] WinCaptureInitEffects =
        ["compatibility-updater", "programdata-hook-copy-acl", "vulkan-implicit-layer", "graphics-offsets-helpers"];

    /// <summary>Why <paramref name="module"/> must not be initialized; empty only when every precondition holds.</summary>
    internal static IReadOnlyList<string> Refusals(string module, StockModuleEnvironment environment, IReadOnlyCollection<string> approvedEffects)
    {
        if (module != WinCapture) return ["unknown-module"];
        var refusals = new List<string>();
        foreach (string effect in WinCaptureInitEffects)
            if (!approvedEffects.Contains(effect)) refusals.Add("effect:" + effect);
        // An installed OBS shares the hook directory and the implicit layer: a 32.2.2 copy would replace or shadow it.
        if (environment.HookDirectoryPresent) refusals.Add("coexist:hook-directory");
        if (environment.VulkanLayerRegistered) refusals.Add("coexist:vulkan-layer");
        if (environment.InstalledObsPresent) refusals.Add("coexist:installed-obs");
        return refusals;
    }
}
