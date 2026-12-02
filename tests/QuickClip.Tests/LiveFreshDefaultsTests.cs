using QuickClip.Discovery;
using QuickClip.Recording;
using QuickClip.Shell;

namespace QuickClip.Tests;

public sealed class LiveFreshDefaultsTests
{
    [Fact]
    public void Fresh_personal_defaults_roundtrip_without_enabling_capture()
    {
        if (!AppProfile.IsPersonal) return;
        var fresh = new AppSettings();
        foreach (var settings in new[] { fresh, AppSettings.Parse(fresh.ToJson()) })
        {
            Assert.Equal(new Hotkey(Hotkey.Alt, 0x79), RecordingHotkeys.Read(settings, RecordingCommand.SaveClip));
            Assert.True(settings.CloseToTray);
            Assert.False(settings.RecordingEnabled);
            Assert.False(settings.AllowRecordingDisplaysByDefault);
            Assert.Empty(settings.AllowedRecordingDisplays);
            Assert.Equal(StoreDiscoveryPreferences.Providers.Where(StoreDiscoveryPreferences.IsSupported).Order(),
                CatalogScope.Enabled(settings.Games).Where(scope => scope.Root == null).Select(scope => scope.Kind).Order());
        }
    }

    [Fact]
    public void Existing_custom_and_disabled_choices_survive_roundtrip()
    {
        if (!AppProfile.IsPersonal) return;
        var existing = AppSettings.Parse("""
            {"HotkeyKey":120,"HotkeyModifiers":4,"CloseToTray":false,
             "RecordingEnabled":false,"Games":{"AutoScan":false,"DiscoverSteam":false,
             "DiscoverEpic":false,"DiscoverGog":false,"EnabledLaunchers":[]}}
            """);
        foreach (var settings in new[] { existing, AppSettings.Parse(existing.ToJson()) })
        {
            Assert.Equal(new Hotkey(Hotkey.Shift, 120), RecordingHotkeys.Read(settings, RecordingCommand.SaveClip));
            Assert.False(settings.CloseToTray);
            Assert.False(settings.RecordingEnabled);
            Assert.DoesNotContain(CatalogScope.Enabled(settings.Games), scope => scope.Root == null);
        }
        Assert.True(RecordingHotkeys.Read(AppSettings.Parse("{}"), RecordingCommand.SaveClip).IsEmpty);
    }
}