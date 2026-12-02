using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using Xunit;

namespace QuickClip.Tests;

public sealed class ReplacementRecoveryTests
{
    [Theory]
    [InlineData("originalMoved")]
    [InlineData("published")]
    [InlineData("undoParked")]
    [InlineData("foreign")]
    public async Task Interrupted_phases_preserve_exact_media_and_reconcile_index(string phase)
    {
        string dir=Path.Combine(Path.GetTempPath(),"muninn-recovery-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string root=Path.Combine(dir,"clips"), journal=Path.Combine(dir,"journal");
            Directory.CreateDirectory(root); Directory.CreateDirectory(journal);
            string original=Path.Combine(root,"clip.mp4");
            string stage=Path.Combine(root,".quickclip-tmp-"+Guid.NewGuid().ToString("N")+".mp4");
            File.WriteAllText(original,"original media");
            File.WriteAllText(stage,"edited media");
            var before=MediaSource.Capture(original).Stamp;
            var after=MediaSource.Capture(stage).Stamp;
            var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Original");
            var receipt=new EditorReplacement.Receipt(Guid.NewGuid(),original,original,stage,before,after,details,details with {Title="Edited"});
            File.WriteAllText(Path.Combine(journal,receipt.Id.ToString("N")+".json"),JsonSerializer.Serialize(receipt));
            Assert.True(LibraryFiles.TryRenameVerifiedSibling(original,before,receipt.Backup));
            if(phase is "published" or "undoParked")
                Assert.True(LibraryFiles.TryRenameVerifiedSibling(stage,after,original));
            if(phase=="undoParked")
            {
                File.WriteAllText(Path.Combine(journal,receipt.Id.ToString("N")+".committed"),"1");
                Assert.True(LibraryFiles.TryRenameVerifiedSibling(original,MediaSource.Capture(original).Stamp,receipt.Parked));
            }
            if(phase=="foreign") File.WriteAllText(original,"foreign occupant");
            var replacement=new EditorReplacement(journal);
            replacement.RecoverAll(_=>true);
            replacement.RecoverAll(_=>true);
            var index=new LibraryIndex(Path.Combine(dir,"index.db"),Path.Combine(AppProfile.LocalDirectory,"clip-details"),_=>new ClipHeader(2,null));
            var rootId=await index.RegisterRootAsync(root);
            int synced=0;
            await replacement.RecoverIndexAsync(_=>true,async(path,old,ct)=>
            {
                synced++;
                await index.ReconcileAsync(rootId,null,ct);
            },default);
            await replacement.RecoverIndexAsync(_=>true,(_,_,_)=>throw new InvalidOperationException("already synced"),default);
            if(phase=="foreign")
            {
                Assert.Equal("foreign occupant",File.ReadAllText(original));
                Assert.Equal("original media",File.ReadAllText(receipt.Backup));
                Assert.Equal("needsAttention",Assert.Single(replacement.Inventory(_=>true)).State);
                Assert.Equal(0,synced);
            }
            else
            {
                Assert.Equal(1,synced);
                var row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
                Assert.Equal(original,row.Path);
                if(phase=="published")
                {
                    Assert.Equal("edited media",File.ReadAllText(original));
                    Assert.Equal("original media",File.ReadAllText(receipt.Backup));
                    Assert.Equal("undoAvailable",Assert.Single(replacement.Inventory(_=>true)).State);
                    Assert.Equal("Edited",row.Details.Title);
                }
                else
                {
                    Assert.Equal("original media",File.ReadAllText(original));
                    Assert.Equal("Original",row.Details.Title);
                    if(phase=="undoParked")
                    {
                        Assert.Equal("edited media",File.ReadAllText(receipt.Parked));
                        Assert.Equal("restored",Assert.Single(replacement.Inventory(_=>true)).State);
                    }
                }
            }
        }
        finally { Directory.Delete(dir,true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restored_creation_stamp_rebind_preserves_draft_and_never_overwrites(bool native)
    {
        string dir=Path.Combine(Path.GetTempPath(),"muninn-draft-rebind-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path=Path.Combine(dir,"clip.mp4");
            File.WriteAllText(path,"source");
            var index=new LibraryIndex(Path.Combine(dir,"index.db"),null);
            var before=MediaSource.Capture(path).Stamp;
            var draft=native ? ClipEditDraft.ForParts(EditorParts.FromLegacy([new MediaRange(.2,.6),new MediaRange(1,1.4)],null).Add(4,.4).WithCrop(new EditCrop(20,10,200,100)),.3,false,[]) : ClipEditDraft.ForRanges([new(.2,.6),new(1,1.4)],.3,false,[],null);
            await index.SaveEditDraftAsync(path,before,null,draft);
            File.SetCreationTimeUtc(path,new DateTime(before.Created,DateTimeKind.Utc).AddMinutes(-10));
            var restored=MediaSource.Capture(path).Stamp;
            Assert.NotEqual(before.Created,restored.Created);
            Assert.True(before.MatchesPublishedRename(restored));
            await index.RebindRestoredDraftAsync(path,before,restored,default);
            var saved=Assert.IsType<StoredClipDraft>(await index.ReadEditDraftAsync(path,restored));
            Assert.Equal(draft.Serialize(),saved.Payload);
            var newer=draft with {Position=.4};
            await index.SaveEditDraftAsync(path,restored,saved.Payload,newer);
            await index.RebindRestoredDraftAsync(path,before,restored,default);
            Assert.Equal(newer.Serialize(),(await index.ReadEditDraftAsync(path,restored))!.Payload);
        }
        finally { Directory.Delete(dir,true); }
    }
}
