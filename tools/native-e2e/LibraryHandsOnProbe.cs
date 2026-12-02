using System.Diagnostics;
using System.IO;
using System.Text.Json;
namespace MuninnE2E;

internal static class LibraryHandsOnProbe
{
    private sealed record Row(string path,string id,int seen,long revision,int favorite);
    private sealed record State(string integrity,Row[] rows);
    private static string Python=>Environment.GetEnvironmentVariable("MUNINN_QA_PYTHON")??throw new InvalidOperationException("Use the reviewed Python launcher");
    private const string Oracle="""
import sys,sqlite3,json,pathlib
p=pathlib.Path(sys.argv[1])
assert p.is_file() and not p.is_symlink() and not p.is_junction()
with sqlite3.connect(p.as_uri()+"?mode=ro",uri=True,timeout=4) as c:
    c.execute("PRAGMA query_only=ON")
    rows=c.execute("SELECT path,id,new_seen,revision,favorite FROM clips WHERE availability=0 ORDER BY path").fetchall()
    print(json.dumps({"integrity":c.execute("PRAGMA quick_check").fetchone()[0],"rows":[dict(zip(("path","id","seen","revision","favorite"),r)) for r in rows]}))
""";
    private static State Read(Prepared f)
    {
        var db=CandidatePin.Contained(Path.Combine(f.Profile,"local","library","clips.sqlite3"),f.Profile);
        using var p=Core10.Start(Python,["-B","-c",Oracle,db],f.Profile,s=>{s.RedirectStandardOutput=true;s.RedirectStandardError=true;s.CreateNoWindow=true;s.Environment["TEMP"]=Path.Combine(f.Profile,"temp");s.Environment["TMP"]=s.Environment["TEMP"];});
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(15000)){Core10.StopOwned(p);throw new TimeoutException("SQLite oracle");}
        Check.That(p.ExitCode==0,"SQLite oracle: "+stderr.Result);
        var state=JsonSerializer.Deserialize<State>(stdout.Result)!;
        Check.That(state.integrity=="ok","SQLite quick_check failed");return state;
    }
    private static Row RowNamed(State state,string name)=>state.rows.Single(x=>Path.GetFileName(x.path)==name);
    private static string RuntimeId(FlaUI.Core.AutomationElements.AutomationElement e)
    {
        var id=e.Properties.RuntimeId.ValueOrDefault;
        Check.That(id is {Length:>0},"No UIA runtime ID");return string.Join(",",id!);
    }
    private static void Filter(NativePage p,string title)
    {
        p.Set("GallerySearch",title);
        Check.Wait(()=>{var cards=p.ClipCards();return cards.Length==1&&cards[0].Properties.Name.ValueOrDefault==title;},"Exact visible clip: "+title,35);
    }
    private static Process Launch(Prepared f)=>Core10.Start(Core10.Exe,["--native-preview"],Path.GetDirectoryName(Core10.Exe)!,s=>{
        var temp=Path.Combine(f.Profile,"temp");Directory.CreateDirectory(temp);
        s.Environment["TEMP"]=temp;s.Environment["TMP"]=temp;
        s.Environment["MUNINN_DATA_DIR"]=f.Profile;s.Environment.Remove("QUICKCLIP_PERSONAL_DATA_DIR");
        s.Environment["DOTNET_ROOT"]=Core10.Sdk;s.Environment["QUICKCLIP_DEV_DIAGNOSTICS"]="0";s.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]="1";
    });
    private static void Quit(Process child,Prepared fixture)
    {
        bool graceful=false;
        try{graceful=Core10.QuitOwnedPreview(child,fixture);}
        finally{if(!graceful)Core10.StopOwned(child);}
        Check.That(graceful,"Owned quit was not graceful");
    }
    private static void Add(Prepared f,string name)
    {
        var dest=CandidatePin.Contained(Path.Combine(f.Media,name),f.Media,false);
        Check.That(!File.Exists(dest),"Arrival already exists");
        File.Copy(Path.Combine(f.Media,"fixture-a.mp4"),dest,false);
        Check.That(Core10.Sha(dest)==f.SeedHashes["fixture-a.mp4"],"Arrival bytes differ");
    }
    private static void At(Stopwatch clock,double seconds)
    {
        while(clock.Elapsed.TotalSeconds<seconds)Thread.Sleep(250);
    }
    private static int Badges(string outdir)
    {
        outdir=CandidatePin.Contained(outdir,Path.Combine(Core10.Workspace,"7. Evidence"),false);
        Check.That(!outdir.StartsWith(Core10.Package+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(outdir)&&!File.Exists(outdir),"Fresh evidence outside package required");
        Core10.VerifyPackage();Directory.CreateDirectory(outdir);
        Prepared fixture;bool overlapPassed=false;
        State after;
        using(var admission=RuntimeAdmission.Acquire(false))
        {
            fixture=Core10.Prepare(outdir,admission);
            admission.CheckAdmission();admission.CheckProfileAvailable(fixture);
            var launchClock=Stopwatch.StartNew();
            using var child=Launch(fixture);
            try
            {
                using var page=new NativePage(child,Core10.Window(child),false);
                Core10.VerifyOwnedPipe(child,fixture);admission.Register(child,fixture,outdir);
                page.Get("ImportClip");Filter(page,"fixture-a");
                var initial=Read(fixture);var original=RowNamed(initial,"fixture-a.mp4");
                Check.That(original.seen==0&&page.HasVisibleText("NEW"),"Initial NEW projection not present");
                var visit=Stopwatch.StartNew();
                Check.Log("badge_initial",new{launchSeconds=launchClock.Elapsed.TotalSeconds,initial,visible=true});
                // No verified overlapping replay group in the pinned seed fixture.
                try
                {
                    string[] toolbar=["ImportClip","FavoritesOnly","Sort","SelectMode","GallerySearch"];
                    var before=toolbar.ToDictionary(id=>id,id=>RuntimeId(page.Get(id,false))); var queryBefore=page.Value("GallerySearch");
                    var probe=Stopwatch.StartNew();page.Click("FindLibraryOverlaps");
                    Check.Wait(()=>page.HasVisibleText("No verified overlapping replay footage found. Sequential montage is a separate action."),"No-overlap result",30);
                    var same=toolbar.ToDictionary(id=>id,id=>RuntimeId(page.Get(id,false))); var queryAfter=page.Value("GallerySearch");
                    Check.That(toolbar.All(id=>before[id]==same[id])&&queryBefore=="fixture-a"&&queryAfter==queryBefore,"Toolbar recreated or query changed");
                    Check.Log("overlap_no_result",new{passed=true,elapsedMs=probe.ElapsedMilliseconds,before,after=same,queryBefore,queryAfter});
                    overlapPassed=true;
                }
                catch(Exception ex){Check.Log("overlap_no_result",new{passed=false,error=ex.ToString()});throw;}
                At(visit,40);
                Add(fixture,"wave7-badge-late.mp4");
                Filter(page,"wave7-badge-late");
                Check.Wait(()=>RowNamed(Read(fixture),"wave7-badge-late.mp4").seen==0,"Later arrival unseen",30);
                Check.That(page.HasVisibleText("NEW"),"Later arrival NEW not visible");
                var lateObserved=visit.Elapsed.TotalSeconds;
                Filter(page,"fixture-a");
                Check.Log("badge_late_arrival",new{seconds=lateObserved});
                // Incidental query refresh must not restart the initial visit.
                At(visit,130);page.Set("GallerySearch","");Filter(page,"fixture-a");
                At(visit,270);
                var beforeDeadline=Read(fixture);
                Check.That(RowNamed(beforeDeadline,"fixture-a.mp4").seen==0&&page.HasVisibleText("NEW"),"Badge cleared before five minutes");
                Check.Log("badge_before_deadline",new{seconds=visit.Elapsed.TotalSeconds,beforeDeadline});
                At(visit,300);
                Check.Wait(()=>RowNamed(Read(fixture),"fixture-a.mp4").seen==1&&!page.HasVisibleText("NEW"),"Actual five-minute acknowledgement",30);
                var deadline=Read(fixture);
                Check.That(RowNamed(deadline,"wave7-badge-late.mp4").seen==0,"Later cohort cleared with initial visit");
                Check.That(initial.rows.Length==8&&initial.rows.All(r=>deadline.rows.Any(d=>d.path==r.path&&d.id==r.id&&d.revision==r.revision&&d.favorite==r.favorite&&d.seen==1)),"Initial cohort or unrelated data changed");
                Check.Log("badge_elapsed",new{seconds=visit.Elapsed.TotalSeconds,deadline});
                Filter(page,"wave7-badge-late");
                Check.That(page.HasVisibleText("NEW"),"Late cohort badge not visible");
                page.OpenClip("wave7-badge-late");
                Check.Wait(()=>RowNamed(Read(fixture),"wave7-badge-late.mp4").seen==1,"Viewed clip acknowledged",30);
                Check.Log("badge_viewed",new{duration=page.Maximum("PlaybackSeek"),seen=RowNamed(Read(fixture),"wave7-badge-late.mp4").seen});
                page.Nav("NavClips");page.Get("GallerySearch");
                Add(fixture,"wave7-mark-all-a.mp4");Add(fixture,"wave7-mark-all-b.mp4");
                Filter(page,"wave7-mark-all-a");
                Check.Wait(()=>Read(fixture).rows.Any(r=>Path.GetFileName(r.path)=="wave7-mark-all-b.mp4"&&r.seen==0),"Unfiltered arrival indexed",35);
                page.Click("MarkAllNewSeen");
                Check.Wait(()=>Read(fixture).rows.All(r=>r.seen==1),"Global mark all persisted",35);
                Check.That(!page.HasVisibleText("NEW"),"Mark all still displayed NEW");
                Add(fixture,"wave7-after-mark-all.mp4");Filter(page,"wave7-after-mark-all");
                Check.That(RowNamed(Read(fixture),"wave7-after-mark-all.mp4").seen==0&&page.HasVisibleText("NEW"),"Post-action arrival incorrectly acknowledged");
                after=Read(fixture);Core10.VerifyPreservation(fixture);
                Check.Log("badge_mark_all",new{after,physicalInput=false});
            }
            catch(Exception ex){Check.Log("library_phase_failure",new{error=ex.ToString()});throw;}
            finally{Quit(child,fixture);}
        }
        // Restart only the exact disposable profile under a freshly acquired
        // exclusive runtime lease. If another app arrived, fail closed.
        using(var admission=RuntimeAdmission.Acquire(false))
        {
            admission.CheckAdmission();admission.CheckProfileAvailable(fixture);
            Core10.VerifyPreservation(fixture);
            using var child=Launch(fixture);
            try
            {
                using var page=new NativePage(child,Core10.Window(child),false);
                Core10.VerifyOwnedPipe(child,fixture);admission.Register(child,fixture,outdir);
                page.Get("ImportClip");
                Filter(page,"fixture-a");Check.That(!page.HasVisibleText("NEW"),"Seen badge resurrected after restart");
                Filter(page,"wave7-after-mark-all");Check.That(page.HasVisibleText("NEW"),"Unseen badge lost after restart");
                var persisted=Read(fixture);
                Check.That(after.rows.SequenceEqual(persisted.rows),"Restart changed indexed rows or acknowledgement state");
                Core10.VerifyPreservation(fixture);
                Check.Log("badge_restart",new{passed=true,persisted});
            }
            catch(Exception ex){Check.Log("library_phase_failure",new{error=ex.ToString()});throw;}
            finally{Quit(child,fixture);}
        }
        var final=Read(fixture);Check.That(after.rows.SequenceEqual(final.rows),"Post-exit persistence differs");Core10.VerifyPreservation(fixture);
        foreach(var name in new[]{"wave7-badge-late.mp4","wave7-mark-all-a.mp4","wave7-mark-all-b.mp4","wave7-after-mark-all.mp4"})
            Check.That(Core10.Sha(Path.Combine(fixture.Media,name))==fixture.SeedHashes["fixture-a.mp4"],"Arrival media changed");
        File.WriteAllText(Path.Combine(outdir,"final.json"),JsonSerializer.Serialize(new{badgePassed=true,overlapPassed,fixture,final},new JsonSerializerOptions{WriteIndented=true}));
        Check.Log("wave7_probe_result",new{badgePassed=true,overlapPassed,fixture.Profile,fixture.Media});return overlapPassed?0:2;
    }
    private const string AnnotationOracle="""
import sys,sqlite3,json,pathlib
p=pathlib.Path(sys.argv[1])
with sqlite3.connect(p.as_uri()+"?mode=ro",uri=True,timeout=4) as c:
    c.execute("PRAGMA query_only=ON")
    assert c.execute("PRAGMA quick_check").fetchone()[0]=="ok"
    assert not c.execute("PRAGMA foreign_key_check").fetchall()
    row=c.execute("SELECT id,file_id,created_ticks,modified_ticks,bytes,title,game,game_edited,revision,favorite FROM clips WHERE path=? AND availability=0",(sys.argv[2],)).fetchall()
    assert len(row)==1
    keys=("id","file_id","created","modified","bytes","title","game","game_edited","revision","favorite")
    result=dict(zip(keys,row[0]))
    id=result["id"]
    result["tags"]=c.execute("SELECT t.name,t.game_id FROM tags t JOIN clip_tags m ON m.tag_id=t.id WHERE m.clip_id=? ORDER BY t.name,t.game_id",(id,)).fetchall()
    result["bookmarks"]=c.execute("SELECT offset_ticks,label FROM bookmarks WHERE clip_id=? ORDER BY offset_ticks,id",(id,)).fetchall()
    result["references"]=c.execute("SELECT r.name FROM reference_collections r JOIN clip_reference_collections m ON m.collection_id=r.id WHERE m.clip_id=? ORDER BY r.name",(id,)).fetchall()
    result["folders"]=c.execute("SELECT r.name,r.game_id FROM collections r JOIN clip_collections m ON m.collection_id=r.id WHERE m.clip_id=? ORDER BY r.name",(id,)).fetchall()
    print(json.dumps(result))
""";
    private static JsonElement ReadAnnotation(Prepared f)
    {
        var db=CandidatePin.Contained(Path.Combine(f.Profile,"local","library","clips.sqlite3"),f.Profile);
        using var p=Core10.Start(Python,["-B","-c",AnnotationOracle,db,CandidatePin.Contained(Path.Combine(f.Media,"fixture-a.mp4"),f.Media)],f.Profile,s=>{s.RedirectStandardOutput=true;s.RedirectStandardError=true;s.CreateNoWindow=true;s.Environment["TEMP"]=Path.Combine(f.Profile,"temp");s.Environment["TMP"]=s.Environment["TEMP"];});
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(15000)){Core10.StopOwned(p);throw new TimeoutException("SQLite annotation oracle");}
        Check.That(p.ExitCode==0,"SQLite annotation oracle: "+stderr.Result);
        return JsonSerializer.Deserialize<JsonElement>(stdout.Result);
    }
    private static int Metadata(string outdir)
    {
        outdir=CandidatePin.Contained(outdir,Path.Combine(Core10.Workspace,"7. Evidence"),false);
        Check.That(!outdir.StartsWith(Core10.Package+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(outdir)&&!File.Exists(outdir),"Fresh evidence outside package required");
        Core10.VerifyPackage();Directory.CreateDirectory(outdir);
        Prepared fixture;JsonElement after;
        using(var admission=RuntimeAdmission.Acquire(false))
        {
            fixture=Core10.Prepare(outdir,admission);admission.CheckAdmission();admission.CheckProfileAvailable(fixture);
            using var child=Launch(fixture);
            try
            {
                using var page=new NativePage(child,Core10.Window(child),false);
                Core10.VerifyOwnedPipe(child,fixture);admission.Register(child,fixture,outdir);
                page.Get("ImportClip");Filter(page,"fixture-a");page.OpenClip("fixture-a");
                var original=ReadAnnotation(fixture);
                Check.Log("metadata_before",original);
                page.Click("ClipTitle");page.Get("AnnotationTitle");page.Set("AnnotationTitle","cancelled-change");page.Click("CancelAnnotations");
                Check.Wait(()=>page.Find("AnnotationTitle")==null,"Cancel dismiss",20);
                Check.That(ReadAnnotation(fixture).GetRawText()==original.GetRawText(),"Cancel wrote metadata");
                Check.Log("metadata_cancel",new{passed=true});
                page.Click("ClipTitle");page.Set("AnnotationTitle","wave7 verified title");page.Set("AnnotationTags","wave7-tag");
                page.Click("AddBookmark");page.Set("BookmarkTime","-1");page.Click("SaveAnnotations");
                page.Get("SaveAnnotations");
                Check.That(page.Find("AnnotationTitle")!=null&&ReadAnnotation(fixture).GetRawText()==original.GetRawText(),"Invalid bookmark dismissed or wrote metadata");
                Check.Log("metadata_invalid",new{passed=true,overlayRetained=true});
                page.Set("BookmarkTime","1");page.Set("BookmarkLabel","wave7 marker");page.Click("SaveAnnotations");
                Check.Wait(()=>page.Find("AnnotationTitle")==null,"Save dismiss",30);
                after=ReadAnnotation(fixture);
                Check.That(after.GetProperty("title").GetString()=="wave7 verified title","Title not persisted");
                Check.That(after.GetProperty("tags").EnumerateArray().Any(x=>x[0].GetString()=="wave7-tag"),"Tag missing");
                Check.That(after.GetProperty("bookmarks").EnumerateArray().Any(x=>x[0].GetInt64()==10000000&&x[1].GetString()=="wave7 marker"),"Bookmark missing");
                foreach(var key in new[]{"id","file_id","created","modified","bytes","game","game_edited","favorite","folders","references"})
                    Check.That(after.GetProperty(key).GetRawText()==original.GetProperty(key).GetRawText(),"Unrelated field changed: "+key);
                Check.That(after.GetProperty("revision").GetInt64()>original.GetProperty("revision").GetInt64(),"Revision did not advance");
                Core10.VerifyPreservation(fixture);Check.Log("metadata_save",after);
                page.Nav("NavClips");page.Get("GallerySearch");Filter(page,"wave7 verified title");
                page.Click("SelectMode");var card=page.ClipCards().Single();page.Click(card.Properties.AutomationId.Value);
                page.Click("BulkReferenceCollection");page.Set("ReferenceCollectionName","Wave7 reference");page.Click("CreateReferenceCollection");
                Check.Wait(()=>page.HasVisibleText("Collection created."),"Create collection",20);
                page.Click("AddReferenceMembership");
                Check.Wait(()=>page.HasVisibleText("1 selected clip reference(s) processed. Game folders unchanged."),"Reference membership",20);
                page.Click("CloseReferenceCollections");
                var references=ReadAnnotation(fixture);
                Check.That(references.GetProperty("references")[0][0].GetString()=="Wave7 reference","Reference not persisted");
                foreach(var key in new[]{"id","file_id","created","modified","bytes","title","game","game_edited","favorite","folders","tags","bookmarks"})
                    Check.That(after.GetProperty(key).GetRawText()==references.GetProperty(key).GetRawText(),"Reference mutated unrelated data: "+key);
                after=references;Check.Log("metadata_reference",after);
                Core10.VerifyPreservation(fixture);
            }
            catch(Exception ex)
            {
                Check.Log("metadata_first_failure",new{error=ex.ToString()});
                try
                {
                    Core10.VerifyOwnedPipe(child,fixture);
                    using var cleanup=new NativePage(child,Core10.Window(child),false);
                    if(cleanup.Find("CancelAnnotations")!=null)cleanup.Click("CancelAnnotations");
                    if(cleanup.Find("CloseReferenceCollections")!=null)cleanup.Click("CloseReferenceCollections");
                }
                catch(Exception cleanup){Check.Log("metadata_cleanup_failure",new{error=cleanup.ToString()});}
                throw;
            }
            finally{Quit(child,fixture);}
        }
        Check.That(ReadAnnotation(fixture).GetRawText()==after.GetRawText(),"Persisted data changed on quit");
        using(var admission=RuntimeAdmission.Acquire(false))
        {
            admission.CheckAdmission();admission.CheckProfileAvailable(fixture);Core10.VerifyPreservation(fixture);
            using var child=Launch(fixture);
            try
            {
                using var page=new NativePage(child,Core10.Window(child),false);
                Core10.VerifyOwnedPipe(child,fixture);admission.Register(child,fixture,outdir);
                page.Get("ImportClip");Filter(page,"wave7 verified title");page.OpenClip("wave7 verified title");page.Click("ClipTitle");
                Check.That(page.Value("AnnotationTitle")=="wave7 verified title"&&page.Value("AnnotationTags").Contains("wave7-tag")&&page.Value("BookmarkLabel")=="wave7 marker","Metadata not visible after restart");
                page.Click("CancelAnnotations");Check.That(ReadAnnotation(fixture).GetRawText()==after.GetRawText(),"Restart changed metadata");
                Core10.VerifyPreservation(fixture);
            }
            catch(Exception ex){Check.Log("library_phase_failure",new{error=ex.ToString()});throw;}
            finally{Quit(child,fixture);}
        }
        Check.That(ReadAnnotation(fixture).GetRawText()==after.GetRawText(),"Post-restart data changed");Core10.VerifyPreservation(fixture);
        Check.Log("metadata_restart",new{passed=true,after});return 0;
    }

    internal const string BadgeCase="gallery.badge-cohorts";
    internal const string MetadataCase="gallery.metadata-restart";
    internal static bool IsCase(string? id)=>id is BadgeCase or MetadataCase;
    internal static int Run(string id,string outdir)
    {
        Check.That(IsCase(id)&&!RuntimeAdmission.Parallel,"Unknown or parallel library journey");
        RequireReview();
        Check.Log("library_journey",new{id,physicalInput=false});
        return id==BadgeCase?Badges(outdir):Metadata(outdir);
    }
    internal static void RequireReview()
    {
        Check.That(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MUNINN_QA_PIN"))&&
            Environment.GetEnvironmentVariable("MUNINN_QA_REVIEWED_INTEGRATED_HEAD")==Core10.SourceSha&&
            Core10.SourceSha is not ("64c408ae10a59172a536d8a59455b5c2707b616b" or "ff4c81007e8d3602f6203f1f2216f65de1973c4b"),
            "Use reviewed launcher with future integrated application pin");
    }
}