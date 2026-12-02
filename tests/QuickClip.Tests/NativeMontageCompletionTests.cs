using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeMontageCompletionTests
{
    private static async Task Generate(string path,int duration,int width=160,int height=90)
    {
        await MediaFixture.Run(["-f","lavfi","-i",$"testsrc2=size={width}x{height}:rate=30","-t",duration.ToString(),
            "-an","-c:v","libx264","-preset","ultrafast","-threads","2",path]);
    }
    private static byte[] Hash(string path)=>SHA256.HashData(File.ReadAllBytes(path));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_montage_index_failure_and_late_cancel_keep_revealable_output_and_reconcile(bool project)
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("mc-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        var reached=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"a.mp4"),b=Path.Combine(root,"b.mp4");
            await Generate(a,1);await Generate(b,1);
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Fixture","A"));
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow,"Fixture","B"));
            var sourceA=MediaSource.Capture(a);var sourceB=MediaSource.Capture(b);
            byte[] hashA=Hash(a),hashB=Hash(b);
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            using var session=new NativeLibrarySession();
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(2,page.Total);
            var index=new LibraryIndex(Path.Combine(scratch.FullName,"i.db"),null,_=>new ClipHeader(2,null));
            var rootId=await index.RegisterRootAsync(root);
            await index.ReconcileAsync(rootId);
            Assert.Equal(2,(await index.ReadGalleryAsync(rootId,null)).Count);
            int notifications=0;
            async Task FailedIndex(string path,CancellationToken ct)
            {
                Assert.True(File.Exists(path));
                reached.TrySetResult(path);
                await release.Task.WaitAsync(ct);
                ct.ThrowIfCancellationRequested(); // encode cancellation must not cancel reconciliation
                throw new IOException("Fixture index failure after publication.");
            }
            var editor=new WebEditorService(session.Library,jobs,()=>Interlocked.Increment(ref notifications),FailedIndex);
            Guid id;
            if(project)
            {
                var workspace=new ProjectWorkspace(root,()=>true);
                var p=workspace.Create("Project fixture");await workspace.AddAsync(p,[sourceA,sourceB],default);
                id=workspace.Export(p,true,jobs,FailedIndex,()=>Interlocked.Increment(ref notifications),default).Id;
            }
            else
            {
                var montage=await editor.SubmitMontageAsync(page.Items.Select(c=>c.Id).ToArray(),"Gallery fixture",true,default);
                id=Guid.ParseExact(montage.Id,"N");
            }
            var path=await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var saved=MediaSource.Capture(path);byte[] outputHash=Hash(path);
            jobs.Cancel(id);release.TrySetResult();
            var result=await jobs.CompletionFor(id)!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(MediaJobState.Completed,result.State);
            Assert.Equal(MontagePublication.IndexIncomplete,result.Message);
            Assert.Equal(path,result.Output);Assert.True(result.CanReveal);Assert.False(result.CanRetry);
            Assert.Equal(1,notifications);
            Assert.Equal(0,jobs.ClearCompleted());Assert.Null(jobs.Retry(id));
            Assert.True(jobs.TryRevealOutput(id,revealed=>Assert.Equal(path,revealed)));
            var presentation=NativeWindow.PresentJobRow(result,"",null,null);
            Assert.Equal("Needs attention",presentation.Phase);Assert.Equal("Warn",presentation.Ink);
            Assert.Equal(result.Message,presentation.Message);
            Assert.Equal(result.Message,Assert.Single(editor.Snapshot()).Message);
            Assert.Equal(saved,MediaSource.Capture(path));Assert.Equal(outputHash,Hash(path));
            var info=await MediaInfo.ProbeAsync(path,localOnly:true);Assert.InRange(info.Duration,1.8,2.3);
            Assert.NotNull(info.Video);
            Assert.Equal(2,(await index.ReadGalleryAsync(rootId,null)).Count);
            // Recovery is ordinary reconciliation of the published file, not a duplicate encode.
            await index.ReconcileAsync(rootId);
            Assert.Single(await index.ReadGalleryAsync(rootId,path));
            Assert.Equal(3,(await index.ReadGalleryAsync(rootId,null)).Count);
            Assert.Equal(saved,MediaSource.Capture(path));Assert.Equal(outputHash,Hash(path));
            Assert.Equal(sourceA,MediaSource.Capture(a));Assert.Equal(sourceB,MediaSource.Capture(b));
            Assert.Equal(hashA,Hash(a));Assert.Equal(hashB,Hash(b));
            Assert.Empty(Directory.EnumerateFiles(root,".quickclip-tmp-*",SearchOption.AllDirectories));
        }
        finally
        {
            release.TrySetResult();await jobs.StopAsync();
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Active_montage_encoder_cancellation_leaves_no_output_and_releases_source_leases(bool project)
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("mc-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"a.mp4"),b=Path.Combine(root,"b.mp4");
            // Enough genuine moving frames for FFmpeg to report intermediate progress
            // before completion even on a fast CPU; no artificial encoder gate.
            await Generate(a,20,1280,720);File.Copy(a,b);
            var sourceA=MediaSource.Capture(a);var sourceB=MediaSource.Capture(b);
            var hashA=Hash(a);var hashB=Hash(b);
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            using var session=new NativeLibrarySession();
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(2,page.Total);
            int indexing=0;
            Task Index(string path,CancellationToken ct){Interlocked.Increment(ref indexing);return Task.CompletedTask;}
            Guid id;
            if(project)
            {
                var workspace=new ProjectWorkspace(root,()=>true);
                var p=workspace.Create("Cancel project");await workspace.AddAsync(p,[sourceA,sourceB],default);
                id=workspace.Export(p,true,jobs,Index,null,default).Id;
            }
            else
            {
                var editor=new WebEditorService(session.Library,jobs,indexPublished:Index);
                var montage=await editor.SubmitMontageAsync(page.Items.Select(c=>c.Id).ToArray(),"Cancel gallery",true,default);
                id=Guid.ParseExact(montage.Id,"N");
            }
            var deadline=DateTime.UtcNow.AddSeconds(45);
            MediaJobView view;
            do
            {
                view=jobs.Snapshot().Single(j=>j.Id==id);
                if(view.State==MediaJobState.Running&&view.Progress is >0 and <1)break;
                if(!view.Active)break;
                await Task.Delay(10);
            }while(DateTime.UtcNow<deadline);
            Assert.True(view.State==MediaJobState.Running&&view.Progress is >0 and <1,
                $"Expected real intermediate encoder progress, got {view.State} {view.Progress}: {view.Message}");
            string destination=project?Path.Combine(root,"Montages"):root;
            Assert.Single(Directory.EnumerateFiles(destination,".quickclip-tmp-*.mp4"));
            jobs.Cancel(id);
            var result=await jobs.CompletionFor(id)!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(MediaJobState.Cancelled,result.State);Assert.Null(result.Output);Assert.False(result.CanReveal);
            Assert.Equal(0,indexing);
            Assert.Empty(Directory.EnumerateFiles(root,".quickclip-tmp-*",SearchOption.AllDirectories));
            Assert.Equal(2,Directory.EnumerateFiles(root,"*.mp4").Count());
            if(project)Assert.Empty(Directory.EnumerateFiles(destination));
            Assert.Equal(2,(await session.PageAsync(0,"",true,false,"all","",default)).Total);
            Assert.Equal(sourceA,MediaSource.Capture(a));Assert.Equal(sourceB,MediaSource.Capture(b));
            Assert.Equal(hashA,Hash(a));Assert.Equal(hashB,Hash(b));
            using var released=MediaOwnership.Current.TryMutate(a);Assert.NotNull(released);
        }
        finally
        {
            await jobs.StopAsync();
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }
}
