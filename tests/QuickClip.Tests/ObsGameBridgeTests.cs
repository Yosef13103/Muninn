using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using QuickClip.Recording;
using QuickClip.Recording.Obs;
using QuickClip.Media;
using Xunit.Abstractions;

namespace QuickClip.Tests;

// Real opt-in GPU/replay smoke. Only a generated OpenGL test video; no desktop,
// user game or audio source is authorized by this test.
public sealed class ObsGameBridgeTests(ITestOutputHelper output)
{
    [Fact]
    public void Legacy_bridge_request_refuses_before_fixture_or_native_launch()
    {
        var error = Assert.Throws<InvalidOperationException>(Private_game_texture_enters_existing_native_encoder_and_replay);
        Assert.Equal(ObsStockModuleGate.PrivateTrialRefusal, error.Message);
    }

    [OptInFact("QUICKCLIP_TEST_OBS_GAME_BRIDGE")]
    public void Private_game_texture_enters_existing_native_encoder_and_replay()
    {
        // The legacy opt-in is a request, never an isolation capability.
        // Refuse before opening fixture files or launching ffplay.
        ObsStockModuleGate.RequirePrivateTrialAdmission();
        Assert.False(AppProfile.UsesDefaultDataRoot);
        string root=Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_FIXTURE_ROOT")!;
        string runtime=Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_PRIVATE_RUNTIME")!;
        string result=Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_RESULT_DIR")!;
        Assert.All(new[]{root,runtime,result},path=>Assert.True(Path.IsPathFullyQualified(path)));
        string exe=Path.Combine(root,"ffplay-portable","ffplay.exe");
        string input=Path.Combine(root,"moving-fixture.mp4");
        string clip=Path.Combine(result,"quickclip-obs-replay.mkv");
        using(var file=File.OpenRead(exe))
            Assert.Equal("C5072709D93EEE7B40891109E282486B5089E84EA7CE02010A48FF1B79E5B11A",Convert.ToHexString(SHA256.HashData(file)));
        using(var file=File.OpenRead(input))
            Assert.Equal(Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_FIXTURE_SHA256"),Convert.ToHexString(SHA256.HashData(file)));
        Assert.False(File.Exists(clip));
        string tag="QCFixture-"+Guid.NewGuid().ToString("N");
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)!};
        foreach(var arg in new[]{"-hide_banner","-loglevel","error","-an","-sync","video","-autoexit","-noborder","-left","48","-top","48","-window_title",tag,input})
            info.ArgumentList.Add(arg);
        info.Environment["SDL_RENDER_DRIVER"]="opengl";
        info.Environment["SDL_AUDIO_DRIVER"]="dummy";
        info.Environment["SDL_WINDOW_ACTIVATE_WHEN_SHOWN"]="0";
        using var scope=new ExportProcessScope();
        using var fixture=Process.Start(info)!;
        scope.Attach(fixture);
        ObsTrialSession? trial=null;
        bool native=false;
        try
        {
            IntPtr hwnd=IntPtr.Zero;
            Assert.True(SpinWait.SpinUntil(()=>
            {
                hwnd=FindWindowW("SDL_app",tag);
                return hwnd!=IntPtr.Zero||fixture.HasExited;
            },TimeSpan.FromSeconds(8)) && hwnd!=IntPtr.Zero && !fixture.HasExited);
            var target=ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance);
            Assert.True(target.HasValue);
            var t=target.Value;
            Assert.Equal((uint)fixture.Id,t.Pid);
            Assert.Equal(fixture.StartTime.ToFileTimeUtc(),t.ProcessCreated);
            var owner=new WindowOwner(hwnd,t.Window.ThreadId,t.Pid,t.ProcessCreated);
            var monitorName=Monitors.ForWindow(owner);
            var monitor=Monitors.List().Single(m=>m.DeviceName==monitorName);
            Assert.NotNull(monitor.CaptureIdentity);
            string? transition = Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_MONITOR_TRANSITION");
            var other = Monitors.List().FirstOrDefault(m => m.CaptureIdentity != null && m.DeviceName != monitorName);
            if (transition is "allow" or "deny") Assert.NotNull(other);
            CaptureDisplay[] grants = transition == "allow"
                ? [new(monitor.DeviceName, monitor.CaptureIdentity!), new(other!.DeviceName, other.CaptureIdentity!)]
                : [new(monitor.DeviceName, monitor.CaptureIdentity!)];
            trial=ObsTrialSession.StartForTarget(owner,640,360,30,
                Path.Combine(AppContext.BaseDirectory,"QuickClip.ObsHost.exe"),runtime);
            output.WriteLine("Private OBS host acknowledged target and exported texture");
            CaptureEngine.Initialize();
            var start=CaptureEngine.StartWithStatus(monitor.DeviceName,"",30,640,360,"h264_nvenc",4000,
                192,30,false,false,false,[],false,[],
                new(){Backend=CaptureEngine.MonitorBackend.ObsGame,Preset=CaptureEngine.NvencSpeed.FastestP2},
                monitor.CaptureIdentity,owner,null,obsTrial:trial,obsDisplays:grants);
            Assert.True(start.Error is null,start.Error);
            native=true;
            Assert.True(CaptureEngine.HasVideoOutput());
            Thread.Sleep(6000);
            var stats=CaptureEngine.GetStats();
            output.WriteLine($"native stats: {stats.Width}x{stats.Height} fps={stats.Fps:F1} buffer={stats.BufferSeconds:F2}s bytes={stats.BufferBytes}");
            Assert.Equal(640,stats.Width);
            Assert.Equal(360,stats.Height);
            Assert.True(stats.BufferSeconds>=4,$"Native replay only {stats.BufferSeconds:F2}s");
            Assert.Null(CaptureEngine.Save(clip,5,"Generated OBS bridge"));
            Assert.True(new FileInfo(clip).Length>0);
            var before=CaptureEngine.GetReplayEpochPosition(out long initialStart);
            Assert.True(before.HasValue);
            Assert.True(ShowWindowAsync(hwnd,6));
            Assert.True(SpinWait.SpinUntil(()=>GameDetector.IsMinimizedOwner(owner),TimeSpan.FromSeconds(3)));
            Assert.False(GameDetector.IsObservableOwner(owner));
            Assert.Equal(monitorName,Monitors.ForWindow(owner,out _,includeHidden:true));
            Thread.Sleep(4000);
            Assert.False(CaptureEngine.VideoSourceLost());
            var during=CaptureEngine.GetReplayEpochPosition(out long minimizedStart);
            Assert.True(during.HasValue);
            Assert.Equal(before.Value.Session,during.Value.Session);
            Assert.Equal(before.Value.Source,during.Value.Source);
            Assert.Equal(initialStart,minimizedStart);
            Assert.True(during.Value.FrameUs-before.Value.FrameUs>=3_000_000,"Minimized frames must advance");
            Assert.Null(CaptureEngine.Save(Path.Combine(result,"minimized.mkv"),3,"Minimized placeholder"));
            Assert.True(ShowWindowAsync(hwnd,9));
            Assert.True(SpinWait.SpinUntil(()=>!GameDetector.IsMinimizedOwner(owner)&&GameDetector.IsObservableOwner(owner),TimeSpan.FromSeconds(3)));
            Thread.Sleep(6000);
            Assert.False(CaptureEngine.VideoSourceLost());
            var restored=CaptureEngine.GetReplayEpochPosition(out long restoredStart);
            Assert.True(restored.HasValue);
            Assert.Equal(before.Value.Session,restored.Value.Session);
            Assert.Equal(before.Value.Source,restored.Value.Source);
            Assert.Equal(initialStart,restoredStart);
            Assert.True(restored.Value.FrameUs-during.Value.FrameUs>=4_000_000);
            Assert.Null(CaptureEngine.Save(Path.Combine(result,"minimize-restore.mkv"),15,"Minimize and restore"));
            output.WriteLine($"Same replay session/source through minimize and restore: {before.Value.Session}/{before.Value.Source}; frame time {before.Value.FrameUs} -> {during.Value.FrameUs} -> {restored.Value.FrameUs}");
            if (transition is "allow" or "deny")
            {
                MoveFixture(hwnd, other!);
                Assert.True(SpinWait.SpinUntil(() => Monitors.ForWindow(owner) == other!.DeviceName, TimeSpan.FromSeconds(3)));
                if (transition == "allow")
                {
                    Thread.Sleep(3000);
                    Assert.False(CaptureEngine.VideoSourceLost());
                    var moved = CaptureEngine.GetReplayEpochPosition(out long movedStart);
                    Assert.True(moved.HasValue);
                    Assert.Equal(before.Value.Session, moved.Value.Session);
                    Assert.Equal(before.Value.Source, moved.Value.Source);
                    Assert.Equal(initialStart, movedStart);
                    Assert.True(moved.Value.FrameUs - restored.Value.FrameUs >= 2_000_000);
                    MoveFixture(hwnd, monitor);
                    Assert.True(SpinWait.SpinUntil(() => Monitors.ForWindow(owner) == monitorName, TimeSpan.FromSeconds(3)));
                    Thread.Sleep(3000);
                    Assert.False(CaptureEngine.VideoSourceLost());
                    var returned = CaptureEngine.GetReplayEpochPosition(out long returnedStart);
                    Assert.True(returned.HasValue);
                    Assert.Equal(before.Value.Session, returned.Value.Session);
                    Assert.Equal(before.Value.Source, returned.Value.Source);
                    Assert.Equal(initialStart, returnedStart);
                    Assert.True(returned.Value.FrameUs - moved.Value.FrameUs >= 2_000_000);
                    Assert.Null(CaptureEngine.Save(Path.Combine(result, "monitor-transition.mkv"), 10, "Both authorized monitors"));
                    output.WriteLine("Same native session/source across both authorized monitors, frames advanced, replay saved.");
                }
                else
                {
                    Assert.True(SpinWait.SpinUntil(CaptureEngine.VideoSourceLost, TimeSpan.FromSeconds(3)));
                    Assert.NotNull(CaptureEngine.Save(Path.Combine(result, "blocked-display.mkv"), 5, "Denied"));
                    Assert.False(File.Exists(Path.Combine(result, "blocked-display.mkv")));
                    output.WriteLine("Unauthorized monitor stopped the native source and refused replay save.");
                }
            }
            trial.Revoke();
            Assert.True(SpinWait.SpinUntil(CaptureEngine.VideoSourceLost,TimeSpan.FromSeconds(3)));
            Assert.NotNull(CaptureEngine.Save(Path.Combine(result,"must-not-save.mkv"),5,"Revoked"));
            Assert.False(File.Exists(Path.Combine(result,"must-not-save.mkv")));
            output.WriteLine("Saved using native PacketRing/muxer; revocation refused next save");
        }
        finally
        {
            trial?.Revoke();
            try { if(native)CaptureEngine.Stop(); }
            finally
            {
                trial?.Dispose();
                if(!fixture.HasExited && hwndStillOwned(fixture.Id,tag,out var handle))
                {
                    PostMessageW(handle,0x10,IntPtr.Zero,IntPtr.Zero);
                    if(!fixture.WaitForExit(3000))fixture.Kill(entireProcessTree:true);
                }
            }
        }
    }

    private static void MoveFixture(IntPtr hwnd, MonitorInfo monitor)
    {
        IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try { Assert.True(SetWindowPos(hwnd, IntPtr.Zero, monitor.Left + 48, monitor.Top + 48, 0, 0, 0x0015)); }
        finally { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
    }
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private static bool hwndStillOwned(int pid,string tag,out IntPtr hwnd)
    {
        hwnd=FindWindowW("SDL_app",tag);
        return hwnd!=IntPtr.Zero && GetWindowThreadProcessId(hwnd,out uint owner)!=0 && owner==(uint)pid;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr FindWindowW(string cls,string title);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool ShowWindowAsync(IntPtr hwnd,int command);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool PostMessageW(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
}
