using QuickClip.NativeUi;
using QuickClip.Web;
using QuickClip.Gallery;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class NativeGalleryWatcherTests(MediaFixture media)
{
    [Theory]
    [InlineData(1084,16,210,null,4,210)]
    [InlineData(1084,16,210,440,2,440)]
    [InlineData(350,16,250,800,1,350)]
    [InlineData(1084,16,210,180,5,180)]
    public void Gallery_dimensions_keep_preset_and_continuous_targets_stable(double inner,double gap,double minimum,int? custom,int columns,double card)
    {
        var actual=NativeWindow.GalleryDimensions(inner,gap,minimum,custom);
        Assert.Equal(columns,actual.Columns);Assert.Equal(card,actual.Width,4);
    }

    [Theory]
    [InlineData(190,null)]
    [InlineData(250,null)]
    [InlineData(330,null)]
    [InlineData(250,517)]
    public void Gallery_card_width_is_monotonic_across_column_boundaries(double preset,int? custom)
    {
        double last=0;
        for(int viewport=160;viewport<=2600;viewport++)
        {
            var (columns,width)=NativeWindow.GalleryDimensions(viewport,16,preset,custom);
            Assert.InRange(width,last,custom??preset);
            Assert.True(columns*width+(columns-1)*16<=viewport+.001);
            last=width;
        }
    }

    [Theory]
    [InlineData(800,600,700,550,100,50,700,550)]
    [InlineData(800,600,790,595,236,300,564,300)]
    [InlineData(800,600,-10,-10,236,300,0,0)]
    public void Gallery_context_menu_anchor_clamps_to_application_viewport(double viewportW,double viewportH,double x,double y,double menuW,double menuH,double expectedX,double expectedY)
    {
        var point=NativeWindow.ClampGalleryMenu(new System.Windows.Point(x,y),new System.Windows.Size(menuW,menuH),new System.Windows.Size(viewportW,viewportH));
        Assert.Equal(new System.Windows.Point(expectedX,expectedY),point);
    }

    [Fact]
    public void Scopes_are_bounded_and_parent_subsumes_child()
    {
        var root=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"muninn-watch"));
        var pending=new GalleryDiskChanges();
        pending.Add(Path.Combine(root,"A","Child"));pending.Add(Path.Combine(root,"A"));
        Assert.Equal(Path.Combine(root,"A"),Assert.Single(pending.Drain()!));
        for(int i=0;i<17;i++)pending.Add(Path.Combine(root,i.ToString()));
        Assert.True(pending.Pending);Assert.Null(pending.Drain());Assert.False(pending.Pending);
        pending.Merge(null);pending.Add(Path.Combine(root,"B"));Assert.Null(pending.Drain());
    }
    [Fact]
    public async Task Published_replay_reconciles_new_destination_without_watcher_notification()
    {
        var scratch=Directory.CreateTempSubdirectory("muninn-publication-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            var a=scratch.CreateSubdirectory("A").FullName;
            var b=scratch.CreateSubdirectory("B").FullName;
            settings.ClipsFolder=a;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            File.Copy(media.TwoTracks,Path.Combine(a,"keep.mp4"));
            var service=LibraryPageService.ForPersonalLibrary(new SessionMediaRegistry(),reconcileOnFirstLoad:true);
            var query=new LibraryPageQuery(0,100,"",true,false);
            async Task<ClipDto[]> Read()=>(await service.PageAsync(query,0,default)).Items;
            var keep=Assert.Single(await Read());
            settings.ClipsFolder=b;settings.AdditionalClipSources=[a];
            string saved=Path.Combine(b,"published.mp4");
            File.Copy(media.TwoTracks,saved);
            var pending=new GalleryDiskChanges();
            NativeWindow.QueueRecorderPublication(pending,saved);
            pending.Add(b); // A duplicate watcher receipt coalesces with publication.
            Assert.Equal(b,Assert.Single(pending.Drain()!));
            NativeWindow.QueueRecorderPublication(pending,saved);
            await service.RefreshFromDiskAsync(pending.Drain(),default);
            var second=await Read();
            Assert.Equal(2,second.Length);
            Assert.Equal(keep.Id,second.Single(x=>x.Title=="keep").Id);
            var added=second.Single(x=>x.Title=="published");
            NativeWindow.QueueRecorderPublication(pending,saved);
            await service.RefreshFromDiskAsync(pending.Drain(),default);
            Assert.Equal(added.Id,(await Read()).Single(x=>x.Title=="published").Id);
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public async Task Real_watcher_reconciles_scoped_creates_changes_renames_and_deletes()
    {
        var scratch=Directory.CreateTempSubdirectory("muninn-watch-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            var a=scratch.CreateSubdirectory("A").FullName;var b=scratch.CreateSubdirectory("B").FullName;
            var excluded=scratch.CreateSubdirectory("Excluded").FullName;
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=["Excluded"];settings.EnableLibraryIndex=true;
            string keep=Path.Combine(b,"keep.mp4"),changed=Path.Combine(a,"changed.mp4"),gone=Path.Combine(a,"gone.mp4");
            foreach(var f in new[]{keep,changed,gone})File.Copy(media.TwoTracks,f);
            var service=LibraryPageService.ForPersonalLibrary(new SessionMediaRegistry(),reconcileOnFirstLoad:true);
            var query=new LibraryPageQuery(0,100,"",true,false);
            async Task<ClipDto[]> Read()=>(await service.PageAsync(query,0,default)).Items;
            var first=await Read();Assert.Equal(3,first.Length);
            var batches=System.Threading.Channels.Channel.CreateUnbounded<string[]?>();
            using var watcher=new NativeGalleryWatcher(scratch.FullName,["Excluded"],scopes=>batches.Writer.TryWrite(scopes));
            Assert.False(NativeGalleryWatcher.Relevant(scratch.FullName,Path.Combine(excluded,"ignored.mp4"),["Excluded"]));
            Assert.False(NativeGalleryWatcher.Relevant(scratch.FullName,Path.Combine(a,".quickclip-tmp-foo.mp4"),[]));
            Assert.False(NativeGalleryWatcher.Relevant(scratch.FullName,Path.Combine(scratch.FullName,".quickclip-sources","hidden.mkv"),[]));
            File.Copy(media.TwoTracks,Path.Combine(a,"added.mp4"));
            File.Move(gone,Path.Combine(a,"renamed.mp4"));
            File.SetLastWriteTimeUtc(changed,DateTime.UtcNow.AddMinutes(-15));
            File.Copy(media.TwoTracks,Path.Combine(excluded,"ignored.mp4"));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var batch=await batches.Reader.ReadAsync(timeout.Token);
            Assert.NotNull(batch);
            Assert.Equal(new[]{Path.Combine(a,"added.mp4"),changed,gone,Path.Combine(a,"renamed.mp4")}.Order(),batch!.Order());
            await service.RefreshFromDiskAsync(batch,timeout.Token);
            var second=await Read();Assert.Equal(new[]{"added","changed","keep","renamed"},second.Select(x=>x.Title).Order().ToArray());
            Assert.Equal(first.Single(x=>x.Title=="keep").Id,second.Single(x=>x.Title=="keep").Id);
            Assert.NotEqual(first.Single(x=>x.Title=="changed").Id,second.Single(x=>x.Title=="changed").Id);
            File.Delete(Path.Combine(a,"renamed.mp4"));
            batch=await batches.Reader.ReadAsync(timeout.Token);await service.RefreshFromDiskAsync(batch,timeout.Token);
            Assert.DoesNotContain(await Read(),x=>x.Title=="renamed");
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }
}
