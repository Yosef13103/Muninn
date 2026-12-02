using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class ProjectMemberRecoveryTests(MediaFixture media)
{
    private sealed class Interrupted : IOException { }
    private static byte[] Hash(string path)=>SHA256.HashData(File.ReadAllBytes(path));
    private static string Journal(Project p)=>Path.Combine(p.Folder,ProjectMemberRecovery.PendingName);
    private static string Metadata(Project p)=>Path.Combine(p.Folder,"project.json");
    private static string[] Names(Project p)=>p.Clips.Select(Path.GetFileName).OfType<string>().ToArray();
    private static string[] SavedOrder(Project p)
    {
        using var json=JsonDocument.Parse(File.ReadAllBytes(Metadata(p)));
        return json.RootElement.GetProperty("clips").EnumerateArray().Select(x=>x.GetString()!).ToArray();
    }

    [Theory]
    [InlineData(false,0)]
    [InlineData(false,1)]
    [InlineData(false,2)]
    [InlineData(false,3)]
    [InlineData(true,0)]
    [InlineData(true,1)]
    [InlineData(true,2)]
    [InlineData(true,3)]
    public async Task Reopen_reconciles_exact_order_soundtrack_and_media_at_each_member_boundary(bool restore,int boundary)
    {
        using var fixture=new SharedPlaybackFixture();
        var shared=await fixture.CreateAsync("middle");
        string first=Path.Combine(fixture.Root,"z-first.mp4"),last=Path.Combine(fixture.Root,"a-last.mkv");
        File.Copy(media.TwoTracks,first);File.Copy(media.ThreeTracks,last);
        string music=Path.Combine(fixture.Root,"song.wav");
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=440:sample_rate=44100","-t","2",music]);
        var originals=new[]{first,last,music,shared.Source,shared.Clip}.Select(MediaSource.Capture).ToArray();
        var originalHashes=originals.Select(x=>Hash(x.Path)).ToArray();
        var workspace=new ProjectWorkspace(fixture.Root,()=>true);
        var p=workspace.Create("Interrupted");
        await workspace.AddAsync(p,[originals[0],originals[4],originals[1]],default);
        await workspace.SetMusicAsync(p,originals[2],default);
        var all=Names(p);
        Assert.Equal(new[]{"z-first.mp4","middle.mkv","a-last.mkv"},all);
        var middle=MediaSource.Capture(p.Clips[1]);var middleHash=Hash(middle.Path);
        Assert.NotEqual(originals[3].Stamp.Identity,middle.Stamp.Identity);
        var soundtrack=MediaSource.Capture(p.Music!);var soundtrackHash=Hash(soundtrack.Path);
        var otherMembers=new[]{MediaSource.Capture(p.Clips[0]),MediaSource.Capture(p.Clips[2])};
        // A pre-Wave7 opaque backup must never be attributed to a receipt or removed.
        string opaque=Path.Combine(p.Folder,".project-removed-0123456789abcdef0123456789abcdef.bak");
        File.WriteAllBytes(opaque,[1,4,9]);
        var opaqueStamp=MediaSource.Capture(opaque);
        Guid receiptId=Guid.Empty;
        if(restore)
        {
            workspace.Remove(p,1);
            receiptId=Assert.Single(workspace.RemovedMembers(p)).Id;
            // The restoration intent must preserve the current surviving order,
            // rather than reusing the snapshot from the earlier removal.
            workspace.Move(p,1,0);
        }
        var before=Names(p);
        string[] after=restore?[all[2],all[1],all[0]]:[all[0],all[2]];
        var beforeBytes=File.ReadAllBytes(Metadata(p));
        var hits=new List<int>();
        var interrupted=new ProjectWorkspace(fixture.Root,()=>true,point=>{
            hits.Add((int)point);
            if((int)point==boundary)throw new Interrupted();
        });
        if(restore)Assert.Throws<Interrupted>(()=>interrupted.RestoreRemoved(p,receiptId));
        else Assert.Throws<Interrupted>(()=>interrupted.Remove(p,1));
        Assert.Equal(boundary,hits.Last());
        Assert.True(File.Exists(Journal(p)));
        Assert.Equal(boundary==3?after:before,SavedOrder(p));
        if(boundary!=3)Assert.Equal(beforeBytes,File.ReadAllBytes(Metadata(p)));
        bool renamed=boundary!=0;
        Assert.Equal(restore==renamed,File.Exists(middle.Path));
        // Discard the interrupted in-memory Project and Workspace completely.
        var reopenedWorkspace=new ProjectWorkspace(fixture.Root,()=>true);
        var reopened=reopenedWorkspace.Open(p.Folder);
        Assert.True(reopened.RecoveredMemberOperation);
        Assert.False(File.Exists(Journal(p)));
        Assert.Equal(renamed?after:before,Names(reopened));
        Assert.Equal(renamed?after:before,SavedOrder(reopened));
        Assert.Equal(soundtrack.Path,reopened.Music);
        Assert.Equal(soundtrack,MediaSource.Capture(reopened.Music!));
        Assert.Equal(soundtrackHash,Hash(reopened.Music!));
        var inventory=reopenedWorkspace.RemovedMembers(reopened);
        if(restore==renamed)
        {
            Assert.Empty(inventory);
            Assert.True(middle.Stamp.MatchesPublishedRename(MediaSource.Capture(middle.Path).Stamp));
            Assert.Equal(middleHash,Hash(middle.Path));
        }
        else
        {
            var receipt=Assert.Single(inventory);Assert.Equal(1,receipt.Position);Assert.Equal(all[1],receipt.Name);
            if(restore)Assert.Equal(receiptId,receipt.Id);
            string retained=Path.Combine(p.Folder,".project-removed-"+receipt.Id.ToString("N")+".bak");
            Assert.True(middle.Stamp.MatchesPublishedRename(MediaSource.Capture(retained).Stamp));
            Assert.Equal(middleHash,Hash(retained));
            reopenedWorkspace.RestoreRemoved(reopened,receipt.Id);
            Assert.Equal(restore?after:all,Names(reopened));
            Assert.True(middle.Stamp.MatchesPublishedRename(MediaSource.Capture(middle.Path).Stamp));
            Assert.Equal(middleHash,Hash(middle.Path));
        }
        var again=new ProjectWorkspace(fixture.Root,()=>true).Open(p.Folder);
        Assert.False(again.RecoveredMemberOperation);
        Assert.Equal(Names(reopened),Names(again));Assert.Equal(Names(again),SavedOrder(again));
        Assert.Equal(soundtrack,MediaSource.Capture(again.Music!));
        Assert.Equal(opaqueStamp,MediaSource.Capture(opaque));Assert.Equal(new byte[]{1,4,9},File.ReadAllBytes(opaque));
        foreach(var member in otherMembers)Assert.Equal(member,MediaSource.Capture(member.Path));
        for(int i=0;i<originals.Length;i++)
        {
            Assert.Equal(originals[i],MediaSource.Capture(originals[i].Path));
            Assert.Equal(originalHashes[i],Hash(originals[i].Path));
        }
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("occupant")]
    [InlineData("collision")]
    [InlineData("soundtrack")]
    [InlineData("membership")]
    public async Task Independent_changes_block_recovery_without_overwriting_or_guessing(string conflict)
    {
        var scratch=Directory.CreateTempSubdirectory("mr-");
        try
        {
            string first=Path.Combine(scratch.FullName,"first.mp4"),second=Path.Combine(scratch.FullName,"second.mkv");
            File.Copy(media.TwoTracks,first);File.Copy(media.ThreeTracks,second);
            string song=Path.Combine(scratch.FullName,"song.wav");
            await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=440:sample_rate=44100","-t","1",song]);
            var original=MediaSource.Capture(first);var originalHash=Hash(first);
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var p=workspace.Create("Conflict");
            await workspace.AddAsync(p,[original,MediaSource.Capture(second)],default);
            await workspace.SetMusicAsync(p,MediaSource.Capture(song),default);
            var member=p.Clips[0];var soundtrack=p.Music!;
            var interrupted=new ProjectWorkspace(scratch.FullName,()=>true,point=>{
                if(point==ProjectMemberRecovery.Boundary.Renamed)throw new Interrupted();
            });
            Assert.Throws<Interrupted>(()=>interrupted.Remove(p,0));
            string retained=Assert.Single(Directory.EnumerateFiles(p.Folder,".project-removed-*.bak"));
            string? extra=null;
            switch(conflict)
            {
                case "metadata": File.WriteAllText(Metadata(p),"""{"clips":["second.mkv"],"music":"song.wav"}""");break;
                case "occupant": File.Delete(retained);File.WriteAllBytes(retained,[1,2,3]);break;
                case "collision": File.WriteAllBytes(member,[7,8,9]);break;
                case "soundtrack": File.Delete(soundtrack);File.WriteAllBytes(soundtrack,[1,3,5]);break;
                case "membership": extra=Path.Combine(p.Folder,"foreign.mp4");File.WriteAllBytes(extra,[2,4,6]);break;
            }
            var before=Directory.EnumerateFiles(p.Folder,"*",SearchOption.AllDirectories).ToDictionary(x=>x,Hash);
            Assert.Throws<IOException>(()=>new ProjectWorkspace(scratch.FullName,()=>true).Open(p.Folder));
            Assert.True(File.Exists(Journal(p)));
            Assert.Equal(before.Keys.Order(),Directory.EnumerateFiles(p.Folder,"*",SearchOption.AllDirectories).Order());
            foreach(var entry in before)Assert.Equal(entry.Value,Hash(entry.Key));
            Assert.Equal(original,MediaSource.Capture(first));Assert.Equal(originalHash,Hash(first));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Missing_saved_soundtrack_blocks_member_rename_without_losing_reference()
    {
        var scratch=Directory.CreateTempSubdirectory("mr-");
        try
        {
            string first=Path.Combine(scratch.FullName,"first.mp4");
            File.Copy(media.TwoTracks,first);
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var p=workspace.Create("Missing music");
            await workspace.AddAsync(p,[MediaSource.Capture(first)],default);
            File.WriteAllText(Metadata(p),"""{"clips":["first.mp4"],"music":"missing.wav"}""");
            var before=File.ReadAllBytes(Metadata(p));
            // Native open now fails closed as well as an edit of a previously
            // opened project. The original retention assertions remain.
            Assert.Throws<IOException>(()=>workspace.Open(p.Folder));
            Assert.Throws<IOException>(()=>workspace.Remove(p,0));
            Assert.Equal(before,File.ReadAllBytes(Metadata(p)));
            Assert.True(File.Exists(Assert.Single(p.Clips)));
            Assert.False(File.Exists(Journal(p)));
            Assert.Empty(Directory.EnumerateFiles(p.Folder,".project-removed-*.bak"));
        }
        finally{scratch.Delete(true);}
    }
}
