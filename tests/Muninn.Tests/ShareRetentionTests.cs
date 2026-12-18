using System.Text.Json;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.Tests;

public sealed class ShareRetentionTests
{
    [Fact]
    public void Expiration_uses_full_day_since_last_use()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(ClipSharing.RetentionExpired(now.AddHours(-23), now));
        Assert.False(ClipSharing.RetentionExpired(now.AddDays(1), now));
        Assert.True(ClipSharing.RetentionExpired(now.AddHours(-24), now));
    }

    [Fact]
    public void Retention_accepts_only_exact_generated_child_directory()
    {
        string root = Path.Combine(Path.GetTempPath(), "fixture-shares");
        string id = Guid.NewGuid().ToString("N");
        string owned = Path.Combine(root, "share-" + id, "video.mp4");
        Assert.True(ClipSharing.OwnedSharePath(root, owned, id));
        Assert.False(ClipSharing.OwnedSharePath(root, Path.Combine(root, "video.mp4"), id));
        Assert.False(ClipSharing.OwnedSharePath(root, Path.Combine(root, "share-" + id, "other", "video.mp4"), id));
        Assert.False(ClipSharing.OwnedSharePath(root, owned, Guid.NewGuid().ToString("N")));
        Assert.False(ClipSharing.OwnedSharePath(root, Path.ChangeExtension(owned, ".txt"), id));
    }
    [Fact]
    public void Flat_shares_are_unique_and_cleanup_never_removes_the_folder_or_adopts_other_files()
    {
        var temp = Directory.CreateTempSubdirectory("muninn-shares-");
        try
        {
            string folder = temp.CreateSubdirectory("prepared").FullName;
            string journal = temp.CreateSubdirectory("receipts").FullName;
            string library = temp.CreateSubdirectory("library").FullName;
            var settings = new AppSettings { ClipsFolder=library, AdditionalClipSources=[] };
            Assert.Equal(folder,ClipSharing.ValidateFolder(folder,settings));
            Assert.Throws<ExportException>(()=>ClipSharing.ValidateFolder(library,settings));
            Assert.Throws<ExportException>(()=>ClipSharing.ValidateFolder(temp.FullName,settings));
            string first = ClipSharing.NewOutput(folder,"Scene");
            string second = ClipSharing.NewOutput(folder,"Scene");
            Assert.NotEqual(first,second);
            Assert.Equal(folder,Path.GetDirectoryName(first));
            File.WriteAllText(first,"tracked");
            File.WriteAllText(second,"user");
            File.WriteAllText(Path.Combine(folder,".quickclip-tmp-123.mp4"),"unfinished");
            var legacy = Directory.CreateDirectory(Path.Combine(folder,"share-"+Guid.NewGuid().ToString("N")));
            File.WriteAllText(Path.Combine(legacy.FullName,"old.mp4"),"old");
            var unrelated = Directory.CreateDirectory(Path.Combine(folder,"other"));
            File.WriteAllText(Path.Combine(unrelated.FullName,"ignored.mp4"),"ignored");
            var rows = ClipSharing.ListShares(folder,default);
            Assert.Equal(3,rows.Length);
            Assert.Contains(rows,row=>row.Path==first);
            Assert.Contains(rows,row=>row.Path==second);
            Assert.Contains(rows,row=>Path.GetFileName(row.Path)=="old.mp4");
            string key = Assert.IsType<string>(ClipSharing.ReceiptKey(folder,first));
            Assert.False(ClipSharing.OwnedSharePath(folder,second,key));
            Assert.Null(ClipSharing.ReceiptKey(library,first));
            var now = DateTimeOffset.UtcNow;
            File.WriteAllText(Path.Combine(journal,key+".json"),JsonSerializer.Serialize(new
                { Path=first,Stamp=MediaSource.Capture(first).Stamp,UsedAt=now.AddDays(-2) }));
            ClipSharing.SweepExpired(library,journal,[],()=>true,now);
            Assert.True(File.Exists(first));
            ClipSharing.SweepExpired(folder,journal,[],()=>true,now);
            Assert.False(File.Exists(first));
            Assert.True(Directory.Exists(folder));
            Assert.Equal("user",File.ReadAllText(second));
        }
        finally { temp.Delete(recursive:true); }
    }

    [Fact]
    public void Sweep_removes_only_expired_unchanged_unprotected_owned_files()
    {
        var temp = Directory.CreateTempSubdirectory("quickclip-share-retention-");
        try
        {
            string root = Path.Combine(temp.FullName, "shared");
            string journal = Path.Combine(temp.FullName, "receipts");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(journal);
            var now = DateTimeOffset.UtcNow;
            string expired = Create(now.AddDays(-2));
            string recent = Create(now.AddHours(-2));
            string onClipboard = Create(now.AddDays(-2));
            string altered = Create(now.AddDays(-2));
            File.AppendAllText(altered, "changed");
            string untracked = Create(now.AddDays(-2), tracked: false);
            string other = Path.Combine(Path.GetDirectoryName(expired)!, "keep.txt");
            File.WriteAllText(other, "unowned");
            var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { onClipboard };
            ClipSharing.SweepExpired(root, journal, protectedPaths, () => false, now);
            Assert.True(File.Exists(expired));
            ClipSharing.SweepExpired(root, journal, protectedPaths, () => true, now);
            Assert.False(File.Exists(expired));
            Assert.All(new[] { recent, onClipboard, altered, untracked, other }, path => Assert.True(File.Exists(path)));

            string Create(DateTimeOffset usedAt, bool tracked = true)
            {
                string id = Guid.NewGuid().ToString("N");
                string dir = Path.Combine(root, "share-" + id);
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "fixture.mp4");
                File.WriteAllText(path, "generated fixture");
                if (tracked)
                {
                    var stamp = MediaSource.Capture(path).Stamp;
                    Assert.NotNull(stamp.Identity);
                    File.WriteAllText(Path.Combine(journal, id + ".json"),
                        JsonSerializer.Serialize(new { Path = path, Stamp = stamp, UsedAt = usedAt }));
                }
                return path;
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
