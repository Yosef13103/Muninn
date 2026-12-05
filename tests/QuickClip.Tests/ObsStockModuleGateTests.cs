using QuickClip.Recording.Obs;
using Xunit;

namespace QuickClip.Tests;

public sealed class ObsStockModuleGateTests
{
    private static readonly StockModuleEnvironment Clean = new(false, false, false);

    private const string Hook64 = "C37F441229C321DAFC98DC7F2176ACC778AAE3B967941FD21A3B6A23865021C2";
    private const string OtherHash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private static string Installed33Hash(string file) => file switch
    {
        "bin/64bit/obs.dll" => "8A3ADD506F0B77B3BDEB96700E616191239F9C3718182571BBE59B9EE2ACE7DD",
        "bin/64bit/libobs-d3d11.dll" => "4FD19906C7AF1E9DA6517060CFC0F754FCC2E27CDA3CB4E031EF0D36A818F664",
        "core/win-capture/win-capture.dll" => "1C30ED824212102A7457F22C1301D84FB2475AA0F2A90F9952FC360FAFAB0DA0",
        "core/win-capture/data/graphics-hook64.dll" => Hook64,
        "core/win-capture/data/graphics-hook32.dll" or
        "core/win-capture/data/obs-vulkan64.json" or
        "core/win-capture/data/obs-vulkan32.json" => OtherHash,
        _ => throw new ArgumentException(file),
    };

    private static string Shared33Hash(string file) => file switch
    {
        "graphics-hook64.dll" => Hook64.ToLowerInvariant(),
        "graphics-hook32.dll" or "obs-vulkan64.json" or "obs-vulkan32.json" => OtherHash,
        _ => throw new ArgumentException(file),
    };

    [Fact]
    public void Product_runtime_resolves_relative_to_muninn_only()
    {
        string app = Path.Combine(Path.GetTempPath(), "muninn-package");
        Assert.Equal(Path.Combine(app, "obs-trial", "runtime"), ObsStockModuleGate.BundledRuntime(app));
        Assert.Equal("33.0.3", ObsStockModuleGate.BundledVersion);
        Assert.NotEqual(ObsStockModuleGate.InstalledCoreHash, ObsStockModuleGate.BundledCoreHash);
    }

    [Fact]
    public void Installed_layout_matches_without_authorizing_stock_module_load()
    {
        Assert.Empty(ObsStockModuleGate.InstalledLayoutRefusals(Installed33Hash, Shared33Hash));
        Assert.Throws<InvalidOperationException>(ObsStockModuleGate.RequirePrivateTrialAdmission);
    }

    [Theory]
    [InlineData("bin/64bit/obs.dll", "9B9A76F64A1D27262209F1CFBEAF6D57A175CC4E823C71882BB7D5B5AB99BDCF")]
    [InlineData("bin/64bit/libobs-d3d11.dll", OtherHash)]
    [InlineData("core/win-capture/win-capture.dll", null)]
    [InlineData("core/win-capture/data/graphics-hook64.dll", OtherHash)]
    [InlineData("core/win-capture/data/graphics-hook32.dll", null)]
    [InlineData("core/win-capture/data/obs-vulkan64.json", null)]
    public void Missing_or_mixed_installed_components_refuse(string file, string? digest)
    {
        Assert.Equal(["installed:" + file], ObsStockModuleGate.InstalledLayoutRefusals(
            path => path == file ? digest : Installed33Hash(path), Shared33Hash));
    }

    [Theory]
    [InlineData("graphics-hook64.dll", "49C0DDEAC72B130D4F8AE90510219949022C1F992ADB48D81A4972F2CD6C2585")]
    [InlineData("graphics-hook32.dll", null)]
    [InlineData("obs-vulkan64.json", Hook64)]
    [InlineData("obs-vulkan32.json", null)]
    public void Missing_or_mixed_shared_components_refuse(string file, string? digest)
    {
        Assert.Equal(["shared:" + file], ObsStockModuleGate.InstalledLayoutRefusals(
            Installed33Hash, path => path == file ? digest : Shared33Hash(path)));
    }

    [Fact]
    public void Win_capture_is_refused_for_every_unapproved_initialization_effect()
    {
        Assert.Equal(
            ["effect:compatibility-updater", "effect:programdata-hook-copy-acl", "effect:vulkan-implicit-layer", "effect:graphics-offsets-helpers"],
            ObsStockModuleGate.Refusals(ObsStockModuleGate.WinCapture, Clean, []));
        Assert.Equal(["effect:vulkan-implicit-layer"],
            ObsStockModuleGate.Refusals(ObsStockModuleGate.WinCapture, Clean, ["compatibility-updater", "programdata-hook-copy-acl", "graphics-offsets-helpers"]));
    }

    [Fact]
    public void Only_the_known_module_name_is_considered()
    {
        string[] all = ObsStockModuleGate.WinCaptureInitEffects;
        Assert.Equal(["unknown-module"], ObsStockModuleGate.Refusals("obs-browser", Clean, all));
        Assert.Equal(["unknown-module"], ObsStockModuleGate.Refusals("Win-Capture", Clean, all));
        Assert.Equal(["unknown-module"], ObsStockModuleGate.Refusals("", Clean, all));
    }

    [Theory]
    [InlineData(true, false, false, "coexist:hook-directory")]
    [InlineData(false, true, false, "coexist:vulkan-layer")]
    [InlineData(false, false, true, "coexist:installed-obs")]
    public void Anything_an_installed_obs_owns_refuses_even_fully_approved_initialization(bool hook, bool layer, bool installed, string reason)
    {
        Assert.Equal([reason], ObsStockModuleGate.Refusals(ObsStockModuleGate.WinCapture, new(hook, layer, installed), ObsStockModuleGate.WinCaptureInitEffects));
    }

    [Fact]
    public void Permitted_only_when_every_effect_is_approved_on_a_clean_machine()
    {
        Assert.Empty(ObsStockModuleGate.Refusals(ObsStockModuleGate.WinCapture, Clean, ObsStockModuleGate.WinCaptureInitEffects));
        Assert.Equal(["coexist:hook-directory", "coexist:vulkan-layer", "coexist:installed-obs"],
            ObsStockModuleGate.Refusals(ObsStockModuleGate.WinCapture, new(true, true, true), ObsStockModuleGate.WinCaptureInitEffects));
    }
}
