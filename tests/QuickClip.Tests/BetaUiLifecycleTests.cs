using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.NativeUi;
using QuickClip.Shell;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class BetaUiLifecycleTests
{
    [Fact]
    public async Task Sound_waveform_cancels_previous_selection_and_rechecks_identity_after_decode()
    {
        var folder=Directory.CreateTempSubdirectory("beta-sound-selection-");
        try
        {
            var first=Path.Combine(folder.FullName,"first.wav");
            var second=Path.Combine(folder.FullName,"second.wav");
            var a=ClipSoundCustom.CanonicalWav([1,2,3,4]);
            var b=ClipSoundCustom.CanonicalWav([5,6,7,8]);
            File.WriteAllBytes(first,a);File.WriteAllBytes(second,b);
            var reads=new List<(string Path,CancellationToken Token,TaskCompletionSource<byte[]?> Result)>();
            int changes=0;
            var sample=new NativeSoundWaveform((path,ct)=>
            {
                var done=new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
                reads.Add((path,ct,done));return done.Task;
            },()=>changes++);
            var old=sample.RefreshAsync(first,true,()=>true);
            Assert.Equal(NativeSoundWaveform.State.Reading,sample.Status);
            await sample.RefreshAsync(first,true,()=>true); // same in-flight identity, no duplicate work
            Assert.Single(reads);
            var next=sample.RefreshAsync(second,true,()=>true);
            Assert.True(reads[0].Token.IsCancellationRequested);
            reads[0].Result.SetResult(a);await old;
            Assert.Null(sample.Wave);
            reads[1].Result.SetResult(b);await next;
            Assert.Same(b,sample.Wave);
            await sample.RefreshAsync(second,true,()=>true);
            Assert.Equal(2,reads.Count);
            File.AppendAllText(second,"changed");
            var changed=sample.RefreshAsync(second,true,()=>true);
            Assert.Equal(3,reads.Count);Assert.Null(sample.Wave);
            File.AppendAllText(second,"again");
            reads[2].Result.SetResult(b);await changed;
            Assert.Equal(NativeSoundWaveform.State.Failed,sample.Status);Assert.Null(sample.Wave);
            var hidden=sample.RefreshAsync(first,true,()=>true);
            sample.Stop();
            Assert.True(reads[3].Token.IsCancellationRequested);
            reads[3].Result.SetResult(a);await hidden;
            Assert.Null(sample.Wave);
            await sample.RefreshAsync(first,false,()=>true);
            Assert.Equal(NativeSoundWaveform.State.NotOpened,sample.Status);
            Assert.Equal(4,reads.Count);Assert.True(changes>0);
        }
        finally{folder.Delete(true);}
    }

    [Fact]
    public Task Guide_ripple_uses_detached_vector_outline_and_removes_animation_clocks()=>NativeOverlayTests.Sta(()=>
    {
        Assert.True(NativeSetupRipple.Animate(true,true,true,false,false));
        Assert.False(NativeSetupRipple.Animate(false,true,true,false,false));
        Assert.False(NativeSetupRipple.Animate(true,false,true,false,false));
        Assert.False(NativeSetupRipple.Animate(true,true,false,false,false));
        Assert.False(NativeSetupRipple.Animate(true,true,true,true,false));
        Assert.False(NativeSetupRipple.Animate(true,true,true,false,true));
        var target=new Border{Width=300,Height=100,Background=Brushes.Black};
        target.Measure(new Size(300,100));target.Arrange(new Rect(0,0,300,100));
        var ring=new NativeSetupRipple.Ring(target);
        ring.Resources["AccentFg"]=Brushes.Teal;
        ring.Measure(new Size(300,100));ring.Arrange(new Rect(0,0,300,100));
        Assert.False(ring.IsHitTestVisible||ring.Focusable);
        Assert.False(ring.Animating);
        ring.SetMotion(true);Assert.True(ring.Animating);
        var pulse=Assert.IsType<Border>(VisualTreeHelper.GetChild(ring,1));
        var transform=Assert.IsType<ScaleTransform>(pulse.RenderTransform);
        Assert.True(pulse.HasAnimatedProperties);Assert.True(transform.HasAnimatedProperties);
        ring.SetMotion(false);
        Assert.False(ring.Animating);Assert.False(pulse.HasAnimatedProperties);Assert.False(transform.HasAnimatedProperties);
        Assert.Equal(0,pulse.Opacity);Assert.Equal(1,transform.ScaleX);
        var bitmap=new RenderTargetBitmap(300,100,96,96,PixelFormats.Pbgra32);
        bitmap.Render(ring);
        var pixels=new byte[300*100*4];bitmap.CopyPixels(pixels,300*4,0);
        Assert.Contains(pixels,b=>b!=0);
        string? evidence=Environment.GetEnvironmentVariable("MUNINN_S3_UI_EVIDENCE");
        if(evidence!=null)
        {
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using var f=File.Create(Path.Combine(evidence,"beta-guide-static-ring.png"));png.Save(f);
        }
        var manager=new NativeSetupRipple();
        manager.SetTargets([target]);Assert.Equal(1,manager.TargetCount);
        manager.SetTargets([target]);Assert.Equal(1,manager.TargetCount);
        manager.Clear();Assert.Equal(0,manager.TargetCount);
        return Task.CompletedTask;
    });
}