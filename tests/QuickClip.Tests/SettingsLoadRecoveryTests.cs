namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class SettingsLoadRecoveryTests : IDisposable
{
    private const string ValidSettings = """{"RecordingEnabled":true,"ShareSizeMB":37}""";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("qc-settings-load-");
    private readonly bool _saveDisabled = AppSettings.SaveDisabled;
    private string SettingsFile => Path.Combine(_scratch.FullName, "profile", "settings.json");

    public SettingsLoadRecoveryTests() => AppSettings.SaveDisabled = false;

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"RecordingEnabled":"broken"}""")]
    public void Invalid_existing_settings_are_preserved_on_save_and_quit(string json)
    {
        WriteSettings(json);
        var original = File.ReadAllBytes(SettingsFile);

        var settings = AppSettings.Load(SettingsFile);
        AssertLoadFailure(settings);
        Assert.Equal(original, File.ReadAllBytes(SettingsFile));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(SettingsFile)!, "*.tmp"));
    }

    [Fact]
    public void Temporary_lock_blocks_writes_for_this_session_and_relaunch_restores_the_profile()
    {
        WriteSettings(ValidSettings);
        var original = File.ReadAllBytes(SettingsFile);
        AppSettings settings;
        using (File.Open(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            settings = AppSettings.Load(SettingsFile);

        AssertLoadFailure(settings);
        Assert.Equal(original, File.ReadAllBytes(SettingsFile));

        var reopened = AppSettings.Load(SettingsFile);
        Assert.True(reopened.LoadedFromFile);
        Assert.False(reopened.LoadFailed);
        Assert.True(reopened.RecordingEnabled);
        Assert.Equal(37d, reopened.ShareSizeMB);
        Assert.True(reopened.TrySave(recordingEnabled: false));
        Assert.False(AppSettings.Load(SettingsFile).RecordingEnabled);
    }

    [Fact]
    public void Missing_profile_can_be_created_and_saved_again()
    {
        var settings = AppSettings.Load(SettingsFile);
        Assert.False(settings.LoadedFromFile);
        Assert.False(settings.LoadFailed);
        Assert.True(settings.TrySave());
        Assert.True(settings.TrySave(recordingEnabled: false));
        Assert.False(AppSettings.Load(SettingsFile).RecordingEnabled);
    }

    [Fact]
    public void First_run_defaults_cannot_replace_a_profile_that_appeared_after_loading()
    {
        var settings = AppSettings.Load(SettingsFile);
        WriteSettings(ValidSettings);
        var original = File.ReadAllBytes(SettingsFile);

        Assert.False(settings.TrySave(recordingEnabled: false));
        Assert.Equal(original, File.ReadAllBytes(SettingsFile));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(SettingsFile)!, "*.tmp"));
    }

    private static void AssertLoadFailure(AppSettings settings)
    {
        Assert.True(settings.LoadFailed);
        Assert.False(settings.LoadedFromFile);
        Assert.False(settings.RecordingEnabled);
        settings.RecordingEnabled = true;
        Assert.False(settings.RecordingEnabled);
        Assert.False(settings.TrySave(recordingEnabled: true));
        settings.Save();
        Assert.False(settings.RecordingEnabled);
    }

    private void WriteSettings(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        File.WriteAllText(SettingsFile, json);
    }

    public void Dispose()
    {
        AppSettings.SaveDisabled = _saveDisabled;
        _scratch.Delete(recursive: true);
    }
}
