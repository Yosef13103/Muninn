namespace QuickClip.Recording.Obs;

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
    internal const string WinCapture = "win-capture";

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
