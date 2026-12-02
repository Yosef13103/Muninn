using QuickClip.Recording;

namespace QuickClip.Tests;

[CollectionDefinition("Exclusive routing settings file", DisableParallelization = true)]
public sealed class AudioRoutingPersistenceCollection { }

[Collection("Exclusive routing settings file")]
public sealed class AudioRoutingPersistenceTests
{
    [Fact]
    public void Routing_snapshot_is_persisted_in_disposable_profile()
    {
        string path = Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool saveDisabled = AppSettings.SaveDisabled;
        var settings = new AppSettings { MicDeviceIds = ["", "fixture-mic"], RecordMic = false };
        var draft = AudioRoutingPreferences.Read(settings).Copy() with { Exact = true };
        draft.Tracks.Add(new(EndpointFlow.Playback, "fixture-render", "Fixture Game", DefaultMixPercent: 75));
        try
        {
            AppSettings.SaveDisabled = false;
            Assert.True(settings.TrySave(audioRouting: draft));
            Assert.True(AudioRoutingPreferences.Read(settings).Equivalent(draft));
            var reloaded = AppSettings.Parse(File.ReadAllText(path));
            Assert.True(AudioRoutingPreferences.Read(reloaded).Equivalent(draft));
            Assert.Equal(75, EndpointAudio.Plan(reloaded)!.Single().DefaultMixPercent);
            Assert.False(reloaded.RecordMic);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            if (previous == null) File.Delete(path);
            else File.WriteAllBytes(path, previous);
        }
    }
}
