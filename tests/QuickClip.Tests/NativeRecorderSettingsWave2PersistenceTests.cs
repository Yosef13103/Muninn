using QuickClip.NativeUi;
using QuickClip.Recording;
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
            Assert.Null(SharingProfiles.SelectedDefaultId(reopened));
            Assert.NotEqual(added.Id,SharingProfiles.Default(reopened).Id);
            Assert.Equal(17,reopened.ShareSizeMB);
        }
        finally
        {
            AppSettings.SaveDisabled=saveDisabled;
            if(previous==null)File.Delete(path);else File.WriteAllBytes(path,previous);
        }
    }

    [Fact]
    public void VIII_reorder_preserves_fixed_default_and_persists_other_profiles_on_disposable_disk()
    {
        string path=Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),path,StringComparison.OrdinalIgnoreCase);
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        bool disabled=AppSettings.SaveDisabled;
        try
        {
            AppSettings.SaveDisabled=false;
            var a=new SharingProfile(Guid.NewGuid(),"One",10);
            var b=new SharingProfile(Guid.NewGuid(),"Two",42.5);
            var c=new SharingProfile(Guid.NewGuid(),"Three",80);
            var settings=new AppSettings{ShareProfiles=[a,b,c],DefaultShareProfile=b.Id.ToString(),ShareSizeMB=b.LimitMB};
            int writes=0;
            Assert.False(SharingProfiles.TryReorder(settings,[c,b,a],_=>{writes++;return settings.TrySave();}));
            Assert.Equal(0,writes);
            Assert.True(SharingProfiles.TryReorder(settings,[b,c,a],_=>{writes++;return settings.TrySave();}));
            Assert.Equal(1,writes);
            var reopened=AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal(new[]{b,c,a},SharingProfiles.GetPriorityOrder(reopened));
            Assert.Equal(b,SharingProfiles.Default(reopened));
            Assert.Equal(b.LimitMB,reopened.ShareSizeMB);
        }
        finally
        {
            AppSettings.SaveDisabled=disabled;
            if(previous==null)File.Delete(path);else File.WriteAllBytes(path,previous);
        }
    }

    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{"AutomaticObsFallback":"None"}""", 0)]
    [InlineData("""{"AutomaticObsFallback":"GameWindow"}""", 1)]
    [InlineData("""{"AutomaticObsFallback":"WholeDisplay"}""", 2)]
    [InlineData("""{"AutomaticObsFallback":2}""", 2)]
    [InlineData("""{"AutomaticObsFallback":"future","ClipSoundVolume":37}""", 3)]
    [InlineData("""{"AutomaticObsFallback":99}""", 3)]
    [InlineData("""{"AutomaticObsFallback":null}""", 3)]
    [InlineData("""{"AutomaticObsFallback":{"unexpected":true}}""", 3)]
    public void Automatic_fallback_round_trips_missing_explicit_and_unknown_values(string json, int? expected)
    {
        var settings = AppSettings.Parse(json);
        Assert.Equal((AutomaticObsFallback?)expected, settings.AutomaticObsFallback);
        if (json.Contains("ClipSoundVolume", StringComparison.Ordinal)) Assert.Equal(37, settings.ClipSoundVolume);
        string saved = settings.ToJson();
        if (expected == null) Assert.DoesNotContain("AutomaticObsFallback", saved);
        var reopened = AppSettings.Parse(saved);
        Assert.Equal(settings.AutomaticObsFallback, reopened.AutomaticObsFallback);
        Assert.Equal(settings.ClipSoundVolume, reopened.ClipSoundVolume);
    }

    [Fact]
    public void Failed_automatic_fallback_write_keeps_previous_choice_and_settings_file()
    {
        string path = Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool saveDisabled = AppSettings.SaveDisabled;
        var settings = new AppSettings { AutomaticObsFallback = AutomaticObsFallback.GameWindow };
        try
        {
            AppSettings.SaveDisabled = false;
            Assert.True(settings.TrySave());
            byte[] baseline = File.ReadAllBytes(path);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.False(settings.TrySave(automaticObsFallback: AutomaticObsFallback.WholeDisplay));
            Assert.Equal(AutomaticObsFallback.GameWindow, settings.AutomaticObsFallback);
            Assert.Equal(baseline, File.ReadAllBytes(path));
            Assert.True(settings.TrySave(automaticObsFallback: AutomaticObsFallback.None));
            Assert.Equal(AutomaticObsFallback.None, settings.AutomaticObsFallback);
            Assert.Equal(AutomaticObsFallback.None, AppSettings.Parse(File.ReadAllText(path)).AutomaticObsFallback);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            if (previous == null) File.Delete(path);
            else File.WriteAllBytes(path, previous);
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
