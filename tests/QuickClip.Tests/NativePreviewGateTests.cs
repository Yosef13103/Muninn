using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class NativePreviewGateTests : IDisposable
{
    private readonly string _fixtures = Path.Combine(Path.GetTempPath(), "muninn-preview-gate-" + Guid.NewGuid().ToString("N"));
    private readonly string _name = "native-core-preview-" + Guid.NewGuid().ToString("N");
    private string Profile => Path.Combine(_fixtures, _name);
    private string Media => Path.Combine(_fixtures, "Media", _name);

    public NativePreviewGateTests()
    {
        Directory.CreateDirectory(Profile);
        Directory.CreateDirectory(Media);
        File.WriteAllText(Path.Combine(Profile, "native-preview.marker"), "muninn-native-disposable-v1");
    }

    [Fact]
    public void Accepts_contained_launcher_profile_and_same_id_media()
    {
        Assert.True(NativePreviewGate.TryValidateProfile(_fixtures, Profile, out var expected));
        Assert.Equal(Media, expected);
        Assert.True(NativePreviewGate.ValidateMedia(expected, Media, []));
    }

    [Fact]
    public void Rejects_historical_drive_root_media_and_wrong_fixture_id()
    {
        Assert.True(NativePreviewGate.TryValidateProfile(_fixtures, Profile, out var expected));
        Assert.False(NativePreviewGate.ValidateMedia(expected, Path.Combine(Path.GetPathRoot(Profile)!, _name), []));
        Assert.False(NativePreviewGate.ValidateMedia(expected,
            Path.Combine(_fixtures, "Media", "native-core-preview-" + Guid.NewGuid().ToString("N")), []));
        Assert.False(NativePreviewGate.ValidateMedia(expected, Profile, []));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("native-core-preview-not-a-guid")]
    public void Rejects_invalid_profile_path(string? profile)
    {
        Assert.False(NativePreviewGate.TryValidateProfile(_fixtures, profile, out _));
    }

    [Fact]
    public void Rejects_valid_name_in_wrong_parent()
    {
        Assert.False(NativePreviewGate.TryValidateProfile(Path.Combine(_fixtures, "other"), Profile, out _));
    }

    [Fact]
    public void Rejects_missing_or_wrong_marker()
    {
        var marker = Path.Combine(Profile, "native-preview.marker");
        File.WriteAllText(marker, "not-a-disposable-fixture");
        Assert.False(NativePreviewGate.TryValidateProfile(_fixtures, Profile, out _));
        File.Delete(marker);
        Assert.False(NativePreviewGate.TryValidateProfile(_fixtures, Profile, out _));
    }

    [Fact]
    public void Rejects_additional_sources_and_missing_media()
    {
        Assert.True(NativePreviewGate.TryValidateProfile(_fixtures, Profile, out var expected));
        Assert.False(NativePreviewGate.ValidateMedia(expected, Media, [Profile]));
        Assert.False(NativePreviewGate.ValidateMedia(expected, Media, null));
        Assert.False(NativePreviewGate.ValidateMedia(expected, null, []));
        Directory.Delete(Media);
        Assert.False(NativePreviewGate.ValidateMedia(expected, Media, []));
    }

    [Fact]
    public void Staging_scope_rejects_sibling_and_traversal_even_for_missing_target()
    {
        string own = Path.Combine(Media, "export", ".quickclip-tmp-" + Guid.NewGuid().ToString("N") + ".mkv");
        string foreign = Path.Combine(_fixtures, "Media", "sibling", Path.GetFileName(own));
        Assert.True(NativePreviewGate.IsContained(own, Media, false, true));
        Assert.False(NativePreviewGate.IsContained(foreign, Media, false, true));
        Assert.False(NativePreviewGate.IsContained(Path.Combine(Media, "..", "sibling", Path.GetFileName(own)), Media, false, true));
        Assert.False(NativePreviewGate.IsContained(Media, Media, false));
    }

    [Fact]
    public void Verified_volume_paths_remain_inside_the_same_disposable_root()
    {
        using var handle = QuickClip.Library.LibraryFiles.OpenSafeDirectory(Media);
        string stable = QuickClip.Library.LibraryFiles.StablePath(handle);
        Assert.True(NativePreviewGate.IsContained(stable, Media, true));
        Assert.False(NativePreviewGate.IsContained(stable, Media, false));
        string child = Path.Combine(Media, "export");
        Directory.CreateDirectory(child);
        string file = Path.Combine(child, ".quickclip-tmp-" + Guid.NewGuid().ToString("N") + ".mp4");
        string stableFile = Path.Combine(stable, "export", Path.GetFileName(file));
        Assert.True(NativePreviewGate.IsContained(stableFile, Media, false, true));
        File.WriteAllText(file,"generated fixture");
        Assert.True(NativePreviewGate.IsContained(stableFile, Media, false));
        Assert.False(NativePreviewGate.IsContained(stable + @"\..\other\clip.mp4", Media, false, true));
        string sibling = Path.Combine(_fixtures, "Media", "sibling");
        Directory.CreateDirectory(sibling);
        using var outside = QuickClip.Library.LibraryFiles.OpenSafeDirectory(sibling);
        Assert.False(NativePreviewGate.IsContained(QuickClip.Library.LibraryFiles.StablePath(outside), Media, true));
        Assert.False(NativePreviewGate.IsContained(stable + "-other\\clip.mp4", Media, false, true));
        Assert.False(NativePreviewGate.IsContained(stable + @"\export\file.mp4:stream", Media, false, true));
    }

    [Fact]
    public async Task Protected_discovery_admission_never_constructs_real_provider_or_sibling_scan()
    {
        var request = new QuickClip.Discovery.CatalogRequest
        {
            GameRoots = [new(Profile), new(Path.Combine(_fixtures, "outside"))]
        };
        var state = new QuickClip.Discovery.GameCatalogSettings
        {
            AutoScan = false, DiscoverSteam = true, DiscoverEpic = true, DiscoverGog = true, Request = request
        };
        var seen = new List<QuickClip.Discovery.CatalogRequest>();
        using var coordinator = new QuickClip.Discovery.GameDiscoveryCoordinator(() => state,
            (next, _) => state = next,
            req => { seen.Add(req); return QuickClip.Discovery.GameCatalogService.CreateScan(req, () => throw new InvalidOperationException("Steam probe"), () => throw new InvalidOperationException("Epic probe")); },
            admit: req => NativePreviewGate.PermitsScan(req, path => NativePreviewGate.IsContained(path, Profile, true)));
        await coordinator.RequestAsync(manual: true);
        Assert.Single(seen);
        Assert.Equal(Profile, Assert.Single(seen[0].GameRoots).Path);
        Assert.False(seen[0].DiscoverSteam || seen[0].DiscoverEpic || seen[0].DiscoverGog);
    }

    public void Dispose() => Directory.Delete(_fixtures, recursive: true);
}
