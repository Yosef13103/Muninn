using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class ProjectWorkspaceTests(MediaFixture media)
{
    [Fact]
    public async Task Shared_member_is_materialized_and_recoverable_without_changing_its_pool()
    {
        using var fixture=new SharedPlaybackFixture();
        var shared=await fixture.CreateAsync("project-source");
        var original=MediaSource.Capture(shared.Source);
        var manifest=MediaSource.Capture(shared.Clip);
        var hash=SHA256.HashData(File.ReadAllBytes(shared.Source));
        var manifestHash=SHA256.HashData(File.ReadAllBytes(shared.Clip));
        var workspace=new ProjectWorkspace(fixture.Root,()=>true);
        var p=workspace.Create("Shared montage");
        Assert.Equal(1,await workspace.AddAsync(p,[manifest],default));
        var member=Assert.Single(p.Clips);
        Assert.Equal(".mkv",Path.GetExtension(member));
        Assert.NotEqual(original.Stamp.Identity,MediaSource.Capture(member).Stamp.Identity);
        var info=await MediaInfo.ProbeAsync(member,localOnly:true);
        Assert.Equal((160,90),(info.Video!.Width,info.Video.Height));
        Assert.InRange(info.Duration,1.4,1.6);
        var memberHash=SHA256.HashData(File.ReadAllBytes(member));
        workspace.Remove(p,0);
        p=workspace.Open(p.Folder);
        Assert.Empty(p.Clips);
        workspace.RestoreRemoved(p,Assert.Single(workspace.RemovedMembers(p)).Id);
        p=workspace.Open(p.Folder);
        Assert.Equal(member,Assert.Single(p.Clips));
        Assert.Equal(memberHash,SHA256.HashData(File.ReadAllBytes(member)));
        Assert.Equal(original,MediaSource.Capture(shared.Source));
        Assert.Equal(manifest,MediaSource.Capture(shared.Clip));
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(shared.Source)));
        Assert.Equal(manifestHash,SHA256.HashData(File.ReadAllBytes(shared.Clip)));
        Assert.Empty(workspace.RemovedMembers(p));
    }

    [Fact]
    public async Task Native_project_reopens_legacy_order_music_and_publishes_a_verified_indexed_montage()
    {
        var scratch=Directory.CreateTempSubdirectory("mp-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var a=Path.Combine(root,"a.mp4");var b=Path.Combine(root,"b.mkv");
            File.Copy(media.TwoTracks,a);File.Copy(media.ThreeTracks,b);
            string song=Path.Combine(root,"song.wav");
            await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=1000:sample_rate=44100","-t","15",song]);
            var originalA=MediaSource.Capture(a);var originalB=MediaSource.Capture(b);
            byte[] hashA=SHA256.HashData(File.ReadAllBytes(a)),hashB=SHA256.HashData(File.ReadAllBytes(b));
            var workspace=new ProjectWorkspace(root,()=>true);
            var project=workspace.Create("Fixture montage");
            Assert.Equal(2,await workspace.AddAsync(project,[originalA,originalB],default));
            Assert.Equal(0,await workspace.AddAsync(project,[originalA],default));
            Assert.Equal(originalA.Stamp,MediaSource.Capture(project.Clips[0]).Stamp);
            var stale=workspace.Open(project.Folder);
            workspace.Move(project,1,0);
            Assert.Throws<ExportException>(()=>workspace.Move(stale,0,1));
            await workspace.SetMusicAsync(project,MediaSource.Capture(song),default);
            var reopened=new ProjectWorkspace(root,()=>true).Open(project.Folder);
            Assert.Equal(new[]{"b.mkv","a.mp4"},reopened.Clips.Select(Path.GetFileName));
            Assert.Equal("song.wav",Path.GetFileName(reopened.Music));
            Assert.Equal(reopened.Clips,ProjectLibrary.Load(project.Folder).Clips);
            Assert.Equal(2,Assert.Single(workspace.List()).ClipCount);
            var index=new LibraryIndex(Path.Combine(scratch.FullName,"i.db"),null,_=>new ClipHeader(10,null));
            var rootId=await index.RegisterRootAsync(root);
            await index.ReconcileAsync(rootId);
            Assert.Equal(2,(await index.ReadGalleryAsync(rootId,null)).Count);
            bool indexed=false;
            var jobs=new MediaJobs(new MediaOwnership(),()=>1);
            var submission=workspace.Export(reopened,true,jobs,async(path,ct)=>{
                await index.ReconcileAsync(rootId,cancellationToken:ct);
                indexed=(await index.ReadGalleryAsync(rootId,path,ct)).Count==1;
            },null,default);
            var result=await submission.Completion.WaitAsync(TimeSpan.FromMinutes(2));
            Assert.True(result.State==MediaJobState.Completed,result.Message);
            Assert.NotNull(result.Output);Assert.True(indexed);
            var info=await MediaInfo.ProbeAsync(result.Output!);
            Assert.Equal((320,240),(info.Video!.Width,info.Video.Height));
            Assert.InRange(info.Duration,9.8,10.5);
            Assert.Equal(new[]{"Mic","Game","Discord","Desktop Audio","Soundtrack"},info.EditableAudio.Select(x=>x.DisplayName));
            Assert.NotNull(info.PlaybackMix);
            Assert.Equal(3,(await index.ReadGalleryAsync(rootId,null)).Count);
            Assert.Equal(hashA,SHA256.HashData(File.ReadAllBytes(a)));Assert.Equal(hashB,SHA256.HashData(File.ReadAllBytes(b)));
            Assert.Equal(originalA,MediaSource.Capture(a));Assert.Equal(originalB,MediaSource.Capture(b));
            // Clearing/removing only modifies the project, never the original.
            await workspace.SetMusicAsync(reopened,null,default);
            workspace.Remove(reopened,1);
            var after=workspace.Open(reopened.Folder);
            Assert.Null(after.Music);Assert.Single(after.Clips);
            Assert.Equal(hashA,SHA256.HashData(File.ReadAllBytes(a)));
            Assert.Single(Directory.EnumerateFiles(after.Folder,".project-removed-*.bak"));
            // A cancelled request does not publish or mutate the persisted project.
            Assert.Throws<OperationCanceledException>(()=>workspace.Export(after,true,jobs,(_,_)=>Task.CompletedTask,null,new(true)));
            Assert.Single(Directory.EnumerateFiles(Path.Combine(root,"Montages"),"*.mp4"));
            using var connection=new LibraryDatabase(Path.Combine(scratch.FullName,"i.db")).Open(); Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA quick_check;"));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Removed_members_restore_after_reopen_without_overwriting_or_touching_originals()
    {
        var scratch=Directory.CreateTempSubdirectory("mp-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var a=Path.Combine(root,"first.mp4");var b=Path.Combine(root,"second.mkv");
            File.Copy(media.TwoTracks,a);File.Copy(media.ThreeTracks,b);
            var original=MediaSource.Capture(a);
            var hash=SHA256.HashData(File.ReadAllBytes(a));
            var workspace=new ProjectWorkspace(root,()=>true);var p=workspace.Create("Recovery");
            await workspace.AddAsync(p,[original,MediaSource.Capture(b)],default);
            workspace.Remove(p,0);
            workspace=new ProjectWorkspace(root,()=>true);p=workspace.Open(p.Folder);
            var receipt=Assert.Single(workspace.RemovedMembers(p));
            Assert.Equal("first.mp4",receipt.Name);Assert.Equal(0,receipt.Position);
            Assert.Single(p.Clips);
            string retained=Assert.Single(Directory.EnumerateFiles(p.Folder,".project-removed-*.bak"));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(retained)));
            // A conflicting new file must never be overwritten; reopen sees it as a member.
            string collision=Path.Combine(p.Folder,receipt.Name);
            File.WriteAllBytes(collision,[9,8,7]);p=workspace.Open(p.Folder);
            Assert.Throws<ExportException>(()=>workspace.RestoreRemoved(p,receipt.Id));
            Assert.Equal(new byte[]{9,8,7},File.ReadAllBytes(collision));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(retained)));
            File.Delete(collision);p=workspace.Open(p.Folder);
            workspace.RestoreRemoved(p,receipt.Id);
            p=workspace.Open(p.Folder);
            Assert.Equal(new[]{"first.mp4","second.mkv"},p.Clips.Select(Path.GetFileName));
            Assert.Empty(workspace.RemovedMembers(p));
            Assert.False(File.Exists(retained));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(p.Clips[0])));
            Assert.Equal(original.Stamp.Identity,MediaSource.Capture(p.Clips[0]).Stamp.Identity);
            Assert.Equal(original,MediaSource.Capture(a));
            Assert.Throws<ExportException>(()=>workspace.RestoreRemoved(p,receipt.Id));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Changed_retained_member_is_not_admitted_to_recovery()
    {
        var scratch=Directory.CreateTempSubdirectory("mp-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var a=Path.Combine(root,"first.mp4");File.Copy(media.TwoTracks,a);
            var original=MediaSource.Capture(a);
            var workspace=new ProjectWorkspace(root,()=>true);var p=workspace.Create("Recovery");
            await workspace.AddAsync(p,[original],default);
            workspace.Remove(p,0);
            var receipt=Assert.Single(workspace.RemovedMembers(p));
            var retained=Assert.Single(Directory.EnumerateFiles(p.Folder,".project-removed-*.bak"));
            // Replace only the project-side link, not the shared gallery occupant.
            File.Delete(retained);File.WriteAllBytes(retained,[5,6,7,8]);
            p=workspace.Open(p.Folder);
            Assert.Empty(workspace.RemovedMembers(p));
            Assert.Throws<ExportException>(()=>workspace.RestoreRemoved(p,receipt.Id));
            Assert.Equal(new byte[]{5,6,7,8},File.ReadAllBytes(retained));
            Assert.Equal(original,MediaSource.Capture(a));
            Assert.Empty(p.Clips);
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Queued_project_cancel_and_unreadable_member_do_not_publish_or_damage_project()
    {
        var scratch=Directory.CreateTempSubdirectory("mp-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var a=Path.Combine(root,"a.mp4");File.Copy(media.TwoTracks,a);
            var workspace=new ProjectWorkspace(root,()=>true);var project=workspace.Create("Cancellation");
            await workspace.AddAsync(project,[MediaSource.Capture(a)],default);
            var jobs=new MediaJobs(new MediaOwnership(),()=>1);
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first=jobs.Submit(new("fixture blocker",false,[],Path.Combine(root,"blocker.tmp"),async(_,ct)=>{
                entered.TrySetResult();await gate.Task.WaitAsync(ct);return "";
            }));
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var queued=workspace.Export(project,true,jobs,(_,_)=>throw new InvalidOperationException("Cancelled output must not index."),null,default);
                Assert.Equal(MediaJobState.Queued,jobs.Snapshot().Single(x=>x.Id==queued.Id).State);
                jobs.Cancel(queued.Id);
                Assert.Equal(MediaJobState.Cancelled,(await queued.Completion.WaitAsync(TimeSpan.FromSeconds(10))).State);
                Assert.Empty(Directory.EnumerateFiles(Path.Combine(root,"Montages")));
            }
            finally{gate.TrySetResult();await first.Completion.WaitAsync(TimeSpan.FromSeconds(10));}
            var bad=Path.Combine(root,"broken.mp4");File.WriteAllText(bad,"not video");
            await workspace.AddAsync(project,[MediaSource.Capture(bad)],default);
            var failed=workspace.Export(project,true,jobs,(_,_)=>throw new InvalidOperationException("Failed output must not index."),null,default);
            Assert.Equal(MediaJobState.Failed,(await failed.Completion.WaitAsync(TimeSpan.FromSeconds(30))).State);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root,"Montages")));
            Assert.Equal(2,workspace.Open(project.Folder).Clips.Count);
            Assert.Equal("not video",File.ReadAllText(bad));
            Assert.Equal(SHA256.HashData(File.ReadAllBytes(media.TwoTracks)),SHA256.HashData(File.ReadAllBytes(a)));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Equal_length_same_named_distinct_clips_are_not_collapsed_and_foreign_projects_are_rejected()
    {
        var scratch=Directory.CreateTempSubdirectory("mp-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var first=scratch.CreateSubdirectory("a").FullName;
            var second=scratch.CreateSubdirectory("b").FullName;
            var a=Path.Combine(first,"same.mp4");var b=Path.Combine(second,"same.mp4");
            File.WriteAllBytes(a,[1,2,3]);File.WriteAllBytes(b,[4,5,6]);
            var workspace=new ProjectWorkspace(root,()=>true);var p=workspace.Create("Project");
            Assert.Equal(2,await workspace.AddAsync(p,[MediaSource.Capture(a),MediaSource.Capture(b)],default));
            Assert.Equal(2,workspace.Open(p.Folder).Clips.Count);
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(p.Clips[0]));
            Assert.Equal(new byte[]{4,5,6},File.ReadAllBytes(p.Clips[1]));
            Assert.Throws<ExportException>(()=>workspace.Open(first));
            var stale=MediaSource.Capture(a);File.WriteAllBytes(a,[7,8,9,0]);
            await Assert.ThrowsAsync<ExportException>(()=>workspace.AddAsync(p,[stale],default));
            Assert.Equal(2,workspace.Open(p.Folder).Clips.Count);
        }
        finally{scratch.Delete(true);}
    }
}
