using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

public sealed class LibraryNewBadgeTests
{
    private static long At(int seconds)=>checked(seconds*Stopwatch.Frequency);
    [Fact]
    public void Five_minutes_is_per_arrival_not_rebuild_and_revisit_starts_a_new_visit()
    {
        var first=Guid.NewGuid();var second=Guid.NewGuid();var late=Guid.NewGuid();
        var cohorts=new NewBadgeCohorts();
        cohorts.Observe([first,second],At(0));
        cohorts.Observe([first,second],At(120)); // resize/filter/rebuild
        cohorts.Observe([first,second,late],At(299));
        Assert.Empty(cohorts.Due(At(299)));
        Assert.Equal(new[]{first,second}.Order(),cohorts.Due(At(300)).Order());
        cohorts.Acknowledge([first,second]);
        cohorts.Observe([late],At(300));
        Assert.Empty(cohorts.Due(At(598)));
        Assert.Equal(new[]{late},cohorts.Due(At(599)));
        cohorts.Acknowledge([late]);cohorts.EndVisit(At(600));cohorts.Observe([late],At(600));
        Assert.Empty(cohorts.Due(At(899)));
        Assert.Equal(new[]{late},cohorts.Due(At(900)));
    }

    [Fact]
    public async Task Acknowledgement_persists_by_clip_identity_without_invalidating_annotation_revision()
    {
        var scratch=Directory.CreateTempSubdirectory("muninn-new-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var path=Path.Combine(root,"first.mp4");
            File.WriteAllBytes(path,[1,2,3]);
            var db=Path.Combine(scratch.FullName,"clips.sqlite3");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var rootId=await index.RegisterRootAsync(root);await index.ReconcileAsync(rootId);
            var first=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            Assert.False(first.NewSeen);
            var old=first.Details.IndexId!.Value;
            // Simulate a v9 database: additive migration must preserve rows.
            using(var connection=new LibraryDatabase(db).Open())
            {
                LibraryDatabase.Execute(connection,null,"DROP TABLE physical_folder_tags; DROP TABLE remux_restores; DROP TABLE remux_proof_bindings; DROP TABLE remux_retained_media; DROP TABLE replay_retained_media; ALTER TABLE replay_unions DROP COLUMN cleanup_complete; ALTER TABLE replay_unions DROP COLUMN cleanup_started; ALTER TABLE replay_unions DROP COLUMN cleanup_eligible; DROP TABLE clip_reference_collections; DROP TABLE reference_collections; ALTER TABLE clips DROP COLUMN new_seen; PRAGMA user_version=9;");
            }
            index=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var migrated=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            Assert.Equal(old,migrated.Details.IndexId);Assert.False(migrated.NewSeen);
            var late=Path.Combine(root,"late.mp4");File.WriteAllBytes(late,[4,5,6]);
            await index.ReconcileAsync(rootId);
            Assert.Equal(1,await index.MarkNewSeenAsync([old]));
            Assert.Equal(0,await index.MarkNewSeenAsync([old]));
            var reopened=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var rows=await reopened.ReadGalleryAsync(rootId,null);
            var seen=rows.Single(r=>r.Details.IndexId==old);
            var newcomer=rows.Single(r=>r.Path==late);
            Assert.True(seen.NewSeen);Assert.False(newcomer.NewSeen);
            Assert.Equal(first.Details.IndexRevision,seen.Details.IndexRevision);
            Assert.Equal(first.Identity,seen.Identity);
            var items=PersonalLibrary.MaterializeIndexedClips(rows,default,null,[root],[]);
            var registry=new SessionMediaRegistry();
            var service=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot(items,0)),()=>0,c=>MediaSource.Capture(c.Path),registry);
            var summary=await service.SummaryAsync(default);
            Assert.Equal(new[]{newcomer.Details.IndexId!.Value},summary.NewBadgeIds);
            var page=await service.PageAsync(new(0,100,"",true,false),0,default);
            Assert.False(NativeWindow.GalleryIsNew(page.Items.Single(c=>c.IndexId==old),DateTime.UtcNow));
            Assert.True(NativeWindow.GalleryIsNew(page.Items.Single(c=>c.IndexId==newcomer.Details.IndexId),DateTime.UtcNow));
            using var verify=new LibraryDatabase(db).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(verify,null,"PRAGMA quick_check;"));
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(path));
        }
        finally{scratch.Delete(true);}
    }
    [Fact]
    public void Temporary_empty_summary_and_late_arrival_do_not_restart_observed_age()
    {
        var first=Guid.NewGuid();var late=Guid.NewGuid();
        var cohorts=new NewBadgeCohorts();
        cohorts.Observe([first],At(0));
        // Summary unavailable/empty during an ordinary UI refresh.
        cohorts.Observe([],At(200));
        Assert.Empty(cohorts.Due(At(300),[]));
        cohorts.Observe([first,late],At(299));
        Assert.Equal(TimeSpan.FromSeconds(1),cohorts.UntilNextDue(At(299),[first,late]));
        Assert.Equal(new[]{first},cohorts.Due(At(300),[first,late]));
        Assert.Equal(TimeSpan.Zero,cohorts.UntilNextDue(At(300),[first,late]));
        Assert.Empty(cohorts.Due(At(598),[late]));
        Assert.Equal(new[]{late},cohorts.Due(At(599),[late]));
        cohorts.Acknowledge([first,late]);cohorts.EndVisit(At(600));cohorts.Observe([first,late],At(600));
        Assert.Empty(cohorts.Due(At(899),[first,late]));
        Assert.Equal(2,cohorts.Due(At(900),[first,late]).Length);
    }

    [Fact]
    public async Task Mark_all_snapshot_across_games_preserves_later_arrivals_annotations_and_media_after_reopen()
    {
        var scratch=Directory.CreateTempSubdirectory("mna-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var a=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"Game A")).FullName,"a.mp4");
            var b=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"Game B")).FullName,"b.mp4");
            File.WriteAllBytes(a,[1,2,3]);File.WriteAllBytes(b,[4,5,6]);
            var db=Path.Combine(scratch.FullName,"index.sqlite3");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var before=await index.ReadGalleryAsync(rid,null);
            var original=before.Single(x=>x.Path==a);
            await index.SaveGalleryDetailsAsync(new(original.Path,original.Stamp,original.Details),
                original.Details with{Title="Owner title",IsFavorite=true,Tags=["Review"],Bookmarks=[new(1,"Keep")]},default);
            before=await index.ReadGalleryAsync(rid,null);
            var items=PersonalLibrary.MaterializeIndexedClips(before,default,null,[root],[]);
            var service=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot(items,0)),()=>0,c=>MediaSource.Capture(c.Path),new());
            var filtered=await service.PageAsync(new(0,100,"Owner title",true,false),0,default);
            Assert.Single(filtered.Items);
            var snapshot=(await service.SummaryAsync(default)).NewBadgeIds.ToArray();
            Assert.Equal(2,snapshot.Length);
            string late=Path.Combine(root,"late.mp4");File.WriteAllBytes(late,[7,8,9]);
            await index.ReconcileAsync(rid);
            Assert.Equal(2,await index.MarkNewSeenAsync(snapshot));
            Assert.Equal(0,await index.MarkNewSeenAsync(snapshot));
            var reopened=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var after=await reopened.ReadGalleryAsync(rid,null);
            Assert.Equal(3,after.Count);
            foreach(var old in before)
            {
                var current=after.Single(x=>x.Path==old.Path);
                Assert.True(current.NewSeen);
                Assert.Equal(old.Details.IndexId,current.Details.IndexId);
                Assert.Equal(old.Details.IndexRevision,current.Details.IndexRevision);
                Assert.Equal(old.Details.Title,current.Details.Title);
                Assert.Equal(old.Details.Game,current.Details.Game);
                Assert.Equal(old.Details.IsFavorite,current.Details.IsFavorite);
                Assert.Equal(old.Details.Tags,current.Details.Tags);
                Assert.Equal(old.Details.Bookmarks,current.Details.Bookmarks);
                Assert.Equal(old.Identity,current.Identity);
            }
            Assert.False(after.Single(x=>x.Path==late).NewSeen);
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(a));
            Assert.Equal(new byte[]{4,5,6},File.ReadAllBytes(b));
            Assert.Equal(new byte[]{7,8,9},File.ReadAllBytes(late));
            using var connection=new LibraryDatabase(db).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA quick_check;"));
        }
        finally{scratch.Delete(true);}
    }


    [Fact]
    public void Earned_acknowledgements_survive_departure_but_incomplete_dwell_restarts()
    {
        var first=Guid.NewGuid();var late=Guid.NewGuid();var newcomer=Guid.NewGuid();
        var cohorts=new NewBadgeCohorts();
        cohorts.Observe([first],At(0));
        cohorts.Observe([first,late],At(240));
        cohorts.EarnDue(At(299));
        Assert.False(cohorts.HasPending);
        // Deadline reached during a busy operation; minimize/leave before write.
        cohorts.EndVisit(At(300));
        Assert.Equal(new[]{first},cohorts.Pending());
        Assert.Null(cohorts.UntilNextDue(At(301)));
        cohorts.Observe([first,late,newcomer],At(600));
        Assert.Equal(new[]{first},cohorts.Pending());
        Assert.Equal(TimeSpan.FromMinutes(5),cohorts.UntilNextDue(At(600)));
        cohorts.Acknowledge([first]);
        // Real new snapshot does not contain the committed identity.
        cohorts.Observe([late,newcomer],At(601));
        cohorts.EarnDue(At(899));
        Assert.Empty(cohorts.Pending());
        cohorts.EarnDue(At(900));
        Assert.Equal(new[]{late,newcomer}.Order(),cohorts.Pending().Order());
        cohorts.EndVisit(At(901));
        Assert.Equal(2,cohorts.Pending().Length);
        cohorts.Acknowledge([late,newcomer]);
        Assert.False(cohorts.HasPending);
    }

    [Fact]
    public async Task Frozen_acknowledgement_survives_sqlite_contention_rollback_and_reopen()
    {
        var scratch=Directory.CreateTempSubdirectory("ac-new-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var a=Path.Combine(root,"a.mp4");var b=Path.Combine(root,"b.mp4");
            File.WriteAllBytes(a,[1,2,3]);File.WriteAllBytes(b,[4,5,6]);
            string db=Path.Combine(scratch.FullName,"index.db");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var rows=await index.ReadGalleryAsync(rid,null);
            var first=rows.Single(x=>x.Path==a);var second=rows.Single(x=>x.Path==b);
            var firstId=first.Details.IndexId!.Value;var secondId=second.Details.IndexId!.Value;
            using(var writer=new LibraryDatabase(db).Open())
            {
                using var held=writer.BeginTransaction(deferred:false);
                Guid[] requested=[firstId];
                var job=index.MarkNewSeenAsync(requested);
                requested[0]=secondId; // cannot broaden a submitted command
                // Commit another real SQLite write while acknowledgement is queued.
                LibraryDatabase.Execute(writer,held,"UPDATE clips SET favorite=1,revision=revision+1 WHERE id=$id;",
                    ("$id",secondId.ToString("N")));
                held.Commit();
                Assert.Equal(1,await job.WaitAsync(TimeSpan.FromSeconds(10)));
            }
            var reopened=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var after=await reopened.ReadGalleryAsync(rid,null);
            Assert.True(after.Single(x=>x.Path==a).NewSeen);
            Assert.False(after.Single(x=>x.Path==b).NewSeen);
            Assert.True(after.Single(x=>x.Path==b).Details.IsFavorite);
            Assert.Equal(first.Details.IndexRevision,after.Single(x=>x.Path==a).Details.IndexRevision);
            // New physical recording arrives after the acknowledgement.
            string late=Path.Combine(root,"late.mp4");File.WriteAllBytes(late,[7,8,9]);await reopened.ReconcileAsync(rid);
            var newcomer=(await reopened.ReadGalleryAsync(rid,late)).Single();
            var lateId=newcomer.Details.IndexId!.Value;
            using(var writer=new LibraryDatabase(db).Open())
                LibraryDatabase.Execute(writer,null,$"""
                    CREATE TRIGGER ac_badge_abort BEFORE UPDATE OF new_seen ON clips
                    WHEN NEW.id='{lateId:N}' AND NEW.new_seen=1
                    BEGIN SELECT RAISE(ABORT,'fixture acknowledgement failure'); END;
                    """);
            await Assert.ThrowsAnyAsync<Microsoft.Data.Sqlite.SqliteException>(()=>reopened.MarkNewSeenAsync([secondId,lateId]));
            after=await new LibraryIndex(db,null,_=>new ClipHeader(4,null)).ReadGalleryAsync(rid,null);
            Assert.False(after.Single(x=>x.Path==b).NewSeen);Assert.False(after.Single(x=>x.Path==late).NewSeen);
            using(var writer=new LibraryDatabase(db).Open())LibraryDatabase.Execute(writer,null,"DROP TRIGGER ac_badge_abort;");
            Assert.Equal(1,await reopened.MarkNewSeenAsync([secondId]));
            after=await new LibraryIndex(db,null,_=>new ClipHeader(4,null)).ReadGalleryAsync(rid,null);
            Assert.True(after.Single(x=>x.Path==a).NewSeen);Assert.True(after.Single(x=>x.Path==b).NewSeen);
            Assert.False(after.Single(x=>x.Path==late).NewSeen);
            Assert.Equal(second.Identity,after.Single(x=>x.Path==b).Identity);
            Assert.Equal(second.Details.IndexRevision+1,after.Single(x=>x.Path==b).Details.IndexRevision);
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(a));Assert.Equal(new byte[]{4,5,6},File.ReadAllBytes(b));
            Assert.Equal(new byte[]{7,8,9},File.ReadAllBytes(late));
            using var check=new LibraryDatabase(db).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(check,null,"PRAGMA quick_check;"));
            Assert.Null(LibraryDatabase.Scalar(check,null,"PRAGMA foreign_key_check;"));
        }
        finally{scratch.Delete(true);}
    }
}

// Production window -> session -> SQLite route. The window is never shown; dwell
// is supplied as monotonic timestamps, so nothing here waits for wall-clock time.
[Collection("Exclusive routing settings file")]
public sealed class NativeLibraryNewBadgeTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static T Field<T>(NativeWindow w,string name)=>(T)typeof(NativeWindow).GetField(name,Private)!.GetValue(w)!;
    private static void Set(NativeWindow w,string name,object? value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(w,value);
    private static object? Call(NativeWindow w,string name,params object[] args)=>typeof(NativeWindow).GetMethod(name,Private)!.Invoke(w,args);
    private static Task CallAsync(NativeWindow w,string name,params object[] args)=>(Task)Call(w,name,args)!;
    private static long Ago(long now,int seconds)=>now-seconds*Stopwatch.Frequency;

    private static Border NewBadge(NativeWindow window,ClipDto clip)
    {
        var row=(Grid)window.RenderRow(new NativeGalleryRow(window,"cards","Fixture","",[clip],250,250,1));
        var poster=(Grid)((StackPanel)row.Children[0]).Children[0];
        var badge=poster.Children.OfType<StackPanel>().SelectMany(p=>p.Children.OfType<Border>())
            .Single(b=>b.Child is TextBlock{Text:"NEW"});
        // Off-screen cards have no PresentationSource; register as a realized card does.
        badge.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        return badge;
    }

    [Fact]
    public Task Earned_dwell_and_viewed_clip_persist_without_rebuild_and_unearned_or_late_clips_stay_new()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("nb-window-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        string database=Path.Combine(AppProfile.LocalDirectory,"library","clips.sqlite3");
        string trigger="nb_abort_"+Guid.NewGuid().ToString("N");
        bool triggered=false;
        NativeWindow? window=null;
        void DropTrigger()
        {
            if(!triggered)return;
            using var connection=new LibraryDatabase(database).Open();
            LibraryDatabase.Execute(connection,null,$"DROP TRIGGER IF EXISTS {trigger};");triggered=false;
        }
        try
        {
            string a=Path.Combine(scratch.FullName,"earned.mp4"),b=Path.Combine(scratch.FullName,"partial.mp4"),c=Path.Combine(scratch.FullName,"late.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            var session=Field<NativeLibrarySession>(window,"session");
            var index=LibraryIndex.ForCurrentProfile();
            var rid=await index.RegisterRootAsync(scratch.FullName);await index.ReconcileAsync(rid);
            async Task<bool> Seen(string path)=>(await LibraryIndex.ForCurrentProfile().ReadGalleryAsync(rid,path)).Single().NewSeen;
            var rows=await index.ReadGalleryAsync(rid,null);
            Guid idA=rows.Single(r=>r.Path==a).Details.IndexId!.Value,idB=rows.Single(r=>r.Path==b).Details.IndexId!.Value;
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            var clipA=page.Items.Single(x=>x.IndexId==idA);var clipB=page.Items.Single(x=>x.IndexId==idB);
            Set(window,"clips",page.Items.ToArray());Set(window,"libraryReady",true);Set(window,"loading",false);
            Call(window,"BuildRows",false);
            var list=(ListBox)window.FindName("GalleryList");var items=list.ItemsSource;
            var badgeA=NewBadge(window,clipA);var badgeB=NewBadge(window,clipB);
            Assert.Equal(Visibility.Visible,badgeA.Visibility);Assert.Equal(Visibility.Visible,badgeB.Visibility);

            var cohorts=Field<NewBadgeCohorts>(window,"badgeCohorts");
            long now=Stopwatch.GetTimestamp();
            cohorts.Observe([idA],Ago(now,301));
            cohorts.Observe([idA,idB],Ago(now,120)); // later arrival: own deadline

            // A failed commit must not hide the badge or lose the earned dwell.
            using(var connection=new LibraryDatabase(database).Open())
                LibraryDatabase.Execute(connection,null,$"""
                    CREATE TRIGGER {trigger} BEFORE UPDATE OF new_seen ON clips
                    WHEN NEW.id='{idA:N}' AND NEW.new_seen=1
                    BEGIN SELECT RAISE(ABORT,'fixture acknowledgement failure'); END;
                    """);
            triggered=true;
            await CallAsync(window,"TickNewBadgesAsync");
            Assert.False(await Seen(a));Assert.Equal(Visibility.Visible,badgeA.Visibility);
            Assert.Equal(new[]{idA},cohorts.Pending());
            DropTrigger();
            await CallAsync(window,"TickNewBadgesAsync"); // bounded retry, not an immediate loop
            Assert.False(await Seen(a));
            Set(window,"badgeWriteFailedAt",Ago(Stopwatch.GetTimestamp(),16));
            await CallAsync(window,"TickNewBadgesAsync");
            Assert.True(await Seen(a));Assert.False(await Seen(b));
            Assert.False(cohorts.HasPending);
            Assert.Equal(Visibility.Collapsed,badgeA.Visibility);Assert.Equal(Visibility.Visible,badgeB.Visibility);
            Assert.Same(items,list.ItemsSource);
            // An in-flight pre-commit projection cannot resurrect the badge.
            Assert.False(clipA.NewSeen);
            Assert.Equal(Visibility.Collapsed,NewBadge(window,clipA).Visibility);

            // Navigation, another active clip and a decoder that is not ready are not views.
            await CallAsync(window,"MarkViewedClipAsync",clipB);
            Set(window,"activeClip",clipA);await CallAsync(window,"MarkViewedClipAsync",clipB);
            Set(window,"activeClip",clipB);await CallAsync(window,"TickNewBadgesAsync");
            Assert.False(await Seen(b));
            File.Copy(a,c);await index.ReconcileAsync(rid);
            await CallAsync(window,"MarkViewedClipAsync",clipB);
            Assert.True(await Seen(b));Assert.False(await Seen(c));
            Assert.Equal(Visibility.Collapsed,badgeB.Visibility);
            Assert.True(Field<ClipDto>(window,"activeClip").NewSeen);
            Assert.Same(items,list.ItemsSource);
            Set(window,"activeClip",null);

            // Restart: no in-memory suppression; only persisted state decides.
            Call(window,"DisposeWindow");window=null;
            window=new NativeWindow();
            Assert.Empty(Field<HashSet<Guid>>(window,"seenThisWindow"));
            var reopened=Field<NativeLibrarySession>(window,"session");
            var after=await reopened.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(3,after.Items.Length);
            var late=after.Items.Single(x=>x.IndexId!=idA&&x.IndexId!=idB);
            Assert.Equal(new[]{late.IndexId!.Value},(await reopened.SummaryAsync(default)).NewBadgeIds);
            foreach(var clip in after.Items)
                Assert.Equal(clip.Id==late.Id?Visibility.Visible:Visibility.Collapsed,NewBadge(window,clip).Visibility);
        }
        finally
        {
            try{DropTrigger();}
            finally
            {
                if(window!=null)Call(window,"DisposeWindow");
                (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
                scratch.Delete(true);
            }
        }
    });

    [Fact]
    public Task Acknowledgement_keeps_the_unchanged_watch_queue_containers()=>NativeOverlayTests.Sta(()=>{
        Assert.True(AppSettings.SaveDisabled);
        var window=new NativeWindow();
        try
        {
            ClipDto Clip(string id)=>new(id,id,"Fixture","2026-01-01T00:00:00.000Z",1,1,false,false,[],null)
                {IndexId=Guid.NewGuid(),FileCreatedAtUtc=DateTime.UtcNow};
            var first=Clip("a");var second=Clip("b");
            var view=new WatchView();
            Set(window,"watch",view);Set(window,"clips",new[]{first,second});
            Call(window,"BuildWatchQueue",first);
            var containers=view.Queue.Items.Cast<ListBoxItem>().ToArray();
            Assert.Equal(2,containers.Length);
            Call(window,"ApplyCommittedBadgeAcknowledgement",new object[]{new[]{first.IndexId!.Value}});
            Call(window,"BuildWatchQueue",second);
            Assert.Equal(containers.Length,view.Queue.Items.Count);
            for(int i=0;i<containers.Length;i++)Assert.Same(containers[i],view.Queue.Items[i]);
            Assert.Same(containers[1],view.Queue.SelectedItem);
            Assert.True(((ClipDto)containers[0].Tag).NewSeen);
            Assert.False(((ClipDto)containers[1].Tag).NewSeen);
        }
        finally{Call(window,"DisposeWindow");}
        return Task.CompletedTask;
    });
}
