using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Controls;
using Muninn.Media;
using Muninn.NativeUi;

namespace Muninn.Tests;

// Hidden WPF component and generated audio only; no player, capture or physical input.
[Collection("Exclusive routing settings file")]
public sealed class NativeSoundWaveLifetimeTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static T Field<T>(NativeEditView edit,string name)=>(T)typeof(NativeEditView).GetField(name,Private)!.GetValue(edit)!;
    private static Dictionary<EditorSound,float[]> Cache(NativeEditView edit)=>Field<Dictionary<EditorSound,float[]>>(edit,"soundWaves");
    private static NativeExternalSoundLane Lane(NativeEditView edit)=>
        Field<List<(RowDefinition Row,Grid Head,Button Header,NativeExternalSoundLane Lane)>>(edit,"soundRows")[0].Lane;
    private static Task Drain(NativeEditView edit)=>Field<Task?>(edit,"soundWaveTask")??Task.CompletedTask;
    private static void AssertReleased(string path){using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);}
    private static NativeEditView Edit(EditorSound sound)=>new(new EditSourceInfo(6,640,360,[]),
        new EditSelection([new(0,6)],null,[],"mp4","high",null).WithSounds([sound]),null!,"fixture",default);
    private static async Task<EditorSound> Sound(string path)
    {
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=440:sample_rate=16000","-t","1","-c:a","pcm_s16le",path]);
        return await EditorSound.ImportAsync(path,0,6,default);
    }

    [Fact]
    public Task Completed_envelopes_survive_mode_switches_without_redecode_and_release_on_removal()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var dir=Directory.CreateTempSubdirectory("sw-");var path=Path.Combine(dir.FullName,"tone.wav");
        try
        {
            var sound=await Sound(path);var hash=SHA256.HashData(File.ReadAllBytes(path));var key=ExternalSoundWaveform.Key(sound);
            using var edit=Edit(sound);var watch=new WatchView();
            try
            {
                void Mode(string mode){edit.SetAdvanced(mode=="Advanced");watch.SetMode(mode,mode=="Watch"?null:edit,false);}
                Mode("Advanced");await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));
                var cache=Cache(edit);var peaks=Assert.Single(cache).Value;
                Assert.Equal(50,peaks.Length);Assert.All(peaks,p=>Assert.True(p>.04));
                var lane=Lane(edit);Assert.Equal(peaks.Length,lane.PeakCount);AssertReleased(path);
                foreach(var mode in new[]{"Quick Edit","Watch","Quick Edit","Watch"})
                {
                    Mode(mode);await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));
                    Assert.Same(peaks,cache[key]);Assert.Equal(0,lane.PeakCount);AssertReleased(path);
                    Mode("Advanced");await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));
                    Assert.Same(peaks,cache[key]);Assert.Equal(peaks.Length,lane.PeakCount);AssertReleased(path);
                }
                Mode("Quick Edit");Assert.True(edit.SetSound(null));Assert.Empty(cache);Assert.Equal(0,lane.PeakCount);
                Assert.True(edit.SetSound(sound));Mode("Advanced");await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));
                Assert.NotSame(peaks,Assert.Single(cache).Value);Assert.Equal(50,lane.PeakCount);
                watch.ReleaseMediaSession();edit.Dispose();await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));
                Assert.Empty(cache);Assert.Equal(0,lane.PeakCount);AssertReleased(path);
                Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
            }
            finally{watch.ReleaseMediaSession();edit.Dispose();await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));}
        }
        finally{dir.Delete(true);}
    });

    [Fact]
    public Task Reentry_rejects_changed_source_and_never_republishes_old_envelope()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var dir=Directory.CreateTempSubdirectory("sw-");var path=Path.Combine(dir.FullName,"tone.wav");
        try
        {
            var sound=await Sound(path);using var edit=Edit(sound);
            try
            {
                edit.SetAdvanced(true);await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));
                var cache=Cache(edit);Assert.Single(cache);var lane=Lane(edit);Assert.Equal(50,lane.PeakCount);
                edit.SetAdvanced(false);Assert.Single(cache);Assert.Equal(0,lane.PeakCount);AssertReleased(path);
                File.AppendAllText(path,"fixture changed");
                var reports=new List<string>();edit.Report+=reports.Add;
                edit.SetAdvanced(true);
                Assert.Equal(0,lane.PeakCount); // retained data must not flash before verification
                await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));
                Assert.Empty(cache);Assert.Equal(0,lane.PeakCount);
                Assert.Contains("Added sound waveform unavailable.",reports);AssertReleased(path);
            }
            finally{edit.Dispose();await Drain(edit).WaitAsync(TimeSpan.FromSeconds(8));}
        }
        finally{dir.Delete(true);}
    });
}
