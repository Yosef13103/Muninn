using System.Text.Json;
using QuickClip.Web;

namespace QuickClip.Tests;

public sealed class WebSettingsServiceTests
{
    [Fact]
    public async Task Saves_only_supported_settings_and_rolls_back_failure()
    {
        var settings=new AppSettings { RecordingEnabled=false, RecordFps=60 };
        bool allow=true;
        int saves=0, applies=0, themes=0, toggles=0;
        var service=new WebSettingsService(settings,()=>{saves++;return allow;},
            enabled=>{toggles++;settings.RecordingEnabled=enabled;return Task.FromResult(true);},
            ()=>{applies++;return Task.CompletedTask;},()=>themes++);
        async Task<SettingsDto> Change(string name,object value) =>
            await service.ApplyAsync(JsonSerializer.SerializeToElement(new {name,value}),default);
        Assert.Equal(120,(await Change("recordFps",120)).RecordFps);
        Assert.Equal(0,applies);
        Assert.Equal("Amoled",(await Change("theme","Amoled")).Theme);
        Assert.Equal(1,themes);
        Assert.True((await Change("recordingEnabled",true)).RecordingEnabled);
        Assert.Equal(1,toggles);
        Assert.Equal(60,(await Change("recordFps",60)).RecordFps);
        Assert.Equal(1,applies);
        Assert.Equal("CombineAfterRecording",(await Change("overlapMode","CombineAfterRecording")).OverlapMode);
        allow=false;
        await Assert.ThrowsAsync<BridgeException>(()=>Change("recordFps",144));
        Assert.Equal(60,settings.RecordFps);
        Assert.Equal(1,applies);
        var previous=saves;
        await Assert.ThrowsAsync<BridgeException>(()=>Change("recordFps",999));
        await Assert.ThrowsAsync<BridgeException>(()=>Change("theme","Custom"));
        await Assert.ThrowsAsync<BridgeException>(()=>Change("unknown",true));
        Assert.Equal(previous,saves);
    }
}