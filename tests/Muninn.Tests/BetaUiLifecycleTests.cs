using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.NativeUi;
using Muninn.Shell;

namespace Muninn.Tests;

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
}