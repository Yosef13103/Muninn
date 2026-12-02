using QuickClip.NativeUi;
using QuickClip.Recording.Companion;
using QuickClip.Shell;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeRecorderSettingsWave2PersistenceTests
{
    [Fact]
    public void ED05_Sharing_profile_crud_and_default_export_round_trip_on_disposable_disk()
    {
        string path=Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),path,StringComparison.OrdinalIgnoreCase);
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        bool saveDisabled=AppSettings.SaveDisabled;
        try
        {
            AppSettings.SaveDisabled=false;
            var settings=new AppSettings{ShareSizeMB=17,NativeDefaultExportAction=AppSettings.ReplaceOriginalExport};
            var original=SharingProfiles.Default(settings);
            Assert.True(SharingProfiles.TryUpsert(settings,null,"Fixture cap",25));
            var added=SharingProfiles.Get(settings)[1];
            Assert.True(SharingProfiles.TryMove(settings,added.Id,-1));
            Assert.True(SharingProfiles.TryUpsert(settings,added.Id,"Renamed cap",30));
            Assert.True(SharingProfiles.TryDelete(settings,original.Id));
            var reopened=AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal(AppSettings.ReplaceOriginalExport,reopened.NativeDefaultExportAction);
            Assert.Equal(new SharingProfile(added.Id,"Renamed cap",30),Assert.Single(SharingProfiles.Get(reopened)));
            Assert.Equal(added.Id,SharingProfiles.Default(reopened).Id);Assert.Equal(30,reopened.ShareSizeMB);
        }
        finally
        {
            AppSettings.SaveDisabled=saveDisabled;
            if(previous==null)File.Delete(path);else File.WriteAllBytes(path,previous);
        }
    }

    [Fact]
    public void Editor_feedback_and_companion_preferences_round_trip_in_disposable_profile()
    {
        string path = Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool saveDisabled = AppSettings.SaveDisabled;
        var settings = new AppSettings
        {
            NativeDefaultEditorMode = "Advanced", NativeDefaultExportAction = "Replace original", GalleryEditorAutoplay=false,
            DiscordEdition = "DiscordCanary", DiscordCaptureEnabled = true,
            DiscordCaptureMode = DiscordCaptureMode.DuringCalls,
            ClipSoundVolume = 37, ClipEvents = new(ReplayEnabled: false, GameStarted: false),
            ClipOverlay = NativeSettingsView.NormalizeFeedbackOverlay(new ClipOverlayOptions
            {
                Enabled = true, ImageOnly = true, Seconds = 4, ImageAppearance = new() { Seconds = 2.5 }
            })
        };
        try
        {
            AppSettings.SaveDisabled = false;
            Assert.True(settings.TrySave());
            var restored = AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal("Advanced", restored.NativeDefaultEditorMode);
            Assert.Equal("Replace original", restored.NativeDefaultExportAction);
            Assert.False(restored.GalleryEditorAutoplay);
            Assert.Equal("DiscordCanary", restored.DiscordEdition);
            Assert.Equal(37, restored.ClipSoundVolume);
            Assert.Equal(settings.ClipEvents, restored.ClipEvents);
            Assert.Equal(settings.ClipOverlay, restored.ClipOverlay);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            if (previous == null) File.Delete(path);
            else File.WriteAllBytes(path, previous);
        }
    }
}
