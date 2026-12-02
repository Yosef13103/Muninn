using System.Text;

using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Tests;

public sealed class ProjectVerifiedLoadTests
{
    [Fact]
    public async Task Native_open_preserves_legacy_order_unicode_soundtrack_and_external_additions()
    {
        var scratch=Directory.CreateTempSubdirectory("project-verified-");
        try
        {
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var project=workspace.Create("Original");
            string z=Path.Combine(scratch.FullName,"z.mp4"),a=Path.Combine(scratch.FullName,"a.mp4");
            File.WriteAllBytes(z,[1,2,3]);File.WriteAllBytes(a,[4,5,6]);
            var originals=new[]{MediaSource.Capture(z),MediaSource.Capture(a)};
            await workspace.AddAsync(project,originals,default);
            string external=Path.Combine(project.Folder,"external.mkv");
            File.WriteAllBytes(external,[7,8,9]);File.SetCreationTimeUtc(external,DateTime.UtcNow.AddDays(-1));
            Directory.CreateDirectory(project.MusicFolder);
            string music=Path.Combine(project.MusicFolder,"song.wav");File.WriteAllBytes(music,[10,11]);
            string metadata=Path.Combine(project.Folder,"project.json");
            const string json="{\"clips\":[\"z.mp4\",\"a.mp4\"],\"music\":\"song.wav\"}";
            foreach(var encoding in new Encoding[]{new UTF8Encoding(true),new UnicodeEncoding(false,true),
                new UnicodeEncoding(true,true),new UTF32Encoding(false,true),new UTF32Encoding(true,true)})
            {
                File.WriteAllText(metadata,json,encoding);var saved=File.ReadAllBytes(metadata);
                var loaded=workspace.Open(project.Folder);
                Assert.Equal(new[]{"z.mp4","a.mp4","external.mkv"},loaded.Clips.Select(Path.GetFileName));
                Assert.Equal(music,loaded.Music);Assert.Equal(saved,File.ReadAllBytes(metadata));
            }
            File.WriteAllText(metadata,json);
            var renamed=workspace.Rename(workspace.Open(project.Folder),"Renamed");
            Assert.Equal("Renamed",renamed.Name);
            Assert.Equal(new[]{"z.mp4","a.mp4","external.mkv"},renamed.Clips.Select(Path.GetFileName));
            Assert.Equal("song.wav",Path.GetFileName(renamed.Music));
            Assert.Equal(originals[0],MediaSource.Capture(z));Assert.Equal(originals[1],MediaSource.Capture(a));
            Assert.Equal(new byte[]{10,11},File.ReadAllBytes(renamed.Music!));
            string renamedMetadata=Path.Combine(renamed.Folder,"project.json");
            File.WriteAllText(renamedMetadata,"{\"clips\":null,\"music\":null}");
            var legacy=workspace.Open(renamed.Folder);
            Assert.Equal("external.mkv",Path.GetFileName(legacy.Clips[0]));Assert.Null(legacy.Music);
            File.Delete(renamedMetadata);
            Assert.Equal(legacy.Clips,workspace.Open(renamed.Folder).Clips);
            Assert.False(File.Exists(renamedMetadata));
        }
        finally{scratch.Delete(true);}
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"clips\":[null]}")]
    [InlineData("{\"clips\":[\"..\\\\escape.mp4\"]}")]
    [InlineData("{\"clips\":[\"a.mp4\",\"A.MP4\"]}")]
    [InlineData("{\"clips\":[\"missing.mp4\"]}")]
    [InlineData("{\"clips\":[\"a.mp4\"],\"clips\":[\"b.mp4\"]}")]
    [InlineData("{\"Clips\":[\"a.mp4\"]}")]
    [InlineData("{\"music\":\"missing.wav\"}")]
    [InlineData("{\"music\":\"..\\\\song.wav\"}")]
    public async Task Invalid_saved_metadata_is_not_silently_replaced_by_edit_or_export(string corrupt)
    {
        var scratch=Directory.CreateTempSubdirectory("project-invalid-");
        try
        {
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var project=workspace.Create("Saved");
            string a=Path.Combine(scratch.FullName,"a.mp4"),b=Path.Combine(scratch.FullName,"b.mp4");
            File.WriteAllBytes(a,[1,2,3]);File.WriteAllBytes(b,[4,5,6]);
            var sources=new[]{MediaSource.Capture(a),MediaSource.Capture(b)};
            await workspace.AddAsync(project,sources,default);
            string metadata=Path.Combine(project.Folder,"project.json");
            File.WriteAllText(metadata,corrupt,new UTF8Encoding(false));var bytes=File.ReadAllBytes(metadata);
            var reopened=new ProjectWorkspace(scratch.FullName,()=>true);
            Assert.Contains("metadata was retained",Assert.Throws<IOException>(()=>reopened.Open(project.Folder)).Message);
            Assert.Throws<IOException>(()=>workspace.Move(project,0,1));
            await Assert.ThrowsAsync<IOException>(()=>workspace.SetMusicAsync(project,null,default));
            Assert.Throws<IOException>(()=>workspace.Remove(project,0));
            var jobs=new MediaJobs(new MediaOwnership(),()=>1);
            Assert.Throws<IOException>(()=>workspace.Export(project,true,jobs,(_,_)=>Task.CompletedTask,null,default));
            Assert.Empty(jobs.Snapshot());Assert.False(Directory.Exists(Path.Combine(scratch.FullName,"Montages")));
            Assert.Equal(bytes,File.ReadAllBytes(metadata));
            Assert.Equal(sources[0],MediaSource.Capture(a));Assert.Equal(sources[1],MediaSource.Capture(b));
            Assert.Equal(new[]{"a.mp4","b.mp4"},project.Clips.Select(Path.GetFileName));
            Assert.Empty(Directory.EnumerateFiles(project.Folder,".project-removed-*"));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public void Unavailable_or_oversized_metadata_never_looks_like_missing_metadata()
    {
        var scratch=Directory.CreateTempSubdirectory("project-unavailable-");
        try
        {
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var project=workspace.Create("Saved");
            string metadata=Path.Combine(project.Folder,"project.json");
            var valid=File.ReadAllBytes(metadata);
            using(var held=new FileStream(metadata,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Assert.Throws<IOException>(()=>workspace.Open(project.Folder));
            Assert.Equal(valid,File.ReadAllBytes(metadata));
            File.WriteAllBytes(metadata,new byte[1048577]);
            Assert.Throws<IOException>(()=>workspace.Open(project.Folder));
            Assert.Equal(1048577,new FileInfo(metadata).Length);
            File.WriteAllBytes(metadata,[0xff,0xff,0xff]);
            Assert.Throws<IOException>(()=>workspace.Open(project.Folder));
            Assert.Equal(new byte[]{0xff,0xff,0xff},File.ReadAllBytes(metadata));
            File.Delete(metadata);Directory.CreateDirectory(metadata);
            Assert.Throws<IOException>(()=>workspace.Open(project.Folder));
            Assert.True(Directory.Exists(metadata));
        }
        finally{scratch.Delete(true);}
    }
}
