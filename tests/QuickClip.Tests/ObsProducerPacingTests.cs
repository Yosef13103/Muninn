using System.Diagnostics;
using System.Reflection;
using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

public sealed class ObsProducerPacingTests
{
    [Fact]
    public void Aggregates_distinct_outcomes_and_cpu_wall_clock_ticks()
    {
        var type = Assembly.Load("Muninn.ObsHost").GetType("QuickClip.ObsHost.ObsProducerPacing",true)!;
        object collector = Activator.CreateInstance(type,nonPublic:true)!;
        object? Call(string method, params object[] args) =>
            type.GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(collector,args);
        Call("Callback",10L); Call("Callback",20L); Call("Callback",30L);
        Call("Admission",3L); Call("Admission",9L);
        Call("Hold",8L); Call("Hold",5L);
        Call("InitialUnavailable"); Call("SlotUnavailable"); Call("Published",false);
        Call("Published",true); Call("FailedPublication");
        Call("Interrupted"); Call("Interrupted"); Call("HookPending"); Call("SurfaceRefused"); Call("Hooks",3L,2L);
        string counts=(string)Call("Counts")!;
        Assert.Equal("game-producer-pacing counts callbacks=3 admissions=2 holds=2 slot-unavailable=1 initial-unavailable=1 real=1 placeholder=1 failed-publication=1 interrupted=2 hook-pending=1 surface-refused=1 unhooks=3 rehooks=2",counts);
        // The old eight-field receipt is no longer a complete line.
        Assert.False(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+counts[..counts.IndexOf(" interrupted=",StringComparison.Ordinal)]));
        string timing=(string)Call("Timing",Stopwatch.GetTimestamp())!;
        Assert.StartsWith("game-producer-pacing timing frequency="+Stopwatch.Frequency+" elapsed=",timing);
        Assert.EndsWith(" callback-total=60 callback-max=30 admission-total=12 admission-max=9 hold-total=13 hold-max=8",timing);
        Assert.True(counts.Length<400 && timing.Length<400);
        Assert.True(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+counts));
        Assert.True(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+timing));
        Assert.False(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+counts+" private.exe"));
        Assert.False(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+counts.Replace("holds=2","holds=-2")));
        Assert.False(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+counts.Replace("holds=2","holds=9223372036854775808")));
        Assert.False(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+counts.Replace("holds=2","private=C:/game.exe")));
        Assert.False(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+timing.Replace("frequency="+Stopwatch.Frequency,"frequency=0")));
        Assert.False(ObsTrialSession.IsProducerPacingLine(ObsHostProcess.Prefix+"game-producer-pacing"));
    }
}
