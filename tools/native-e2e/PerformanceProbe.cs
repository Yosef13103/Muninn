using System.Diagnostics;
using System.IO;

namespace MuninnE2E;

// Controlled native workload. Distinct from semantic acceptance and from
// cross-frontend comparison. Never samples private windows or captures audio.
internal static class PerformanceProbe
{
    internal const string Case="performance.native-controlled";
    internal const int AddedClips=128;
    internal const string RetentionCase="performance.native-retention";
    internal static bool IsPerformance(string? id)=>id is Case or RetentionCase;
    internal static void Seed(Prepared fixture)
    {
        Core10.VerifyProfile(fixture.Profile);
        var source=Path.Combine(fixture.Media,"Training Lab","Color calibration.mp4");
        Check.That(File.Exists(source)&&Core10.Sha(source)==fixture.SeedHashes["Training Lab/Color calibration.mp4"],"Benchmark seed mismatch");
        var folder=Path.Combine(fixture.Media,"qa-perf");
        Check.That(!Directory.Exists(folder),"Benchmark fixture collision");
        Directory.CreateDirectory(folder);
        var now=new DateTime(2026,11,25,12,0,0,DateTimeKind.Utc);
        for(int i=0;i<AddedClips;i++)
        {
            var path=Path.Combine(folder,$"qa-perf-{i:D3}.mp4");
            File.Copy(source,path,false);
            File.SetCreationTimeUtc(path,now.AddSeconds(i));
            File.SetLastWriteTimeUtc(path,now.AddSeconds(i));
        }
        Check.Log("performance_fixture",new{added=AddedClips,original=fixture.SeedHashes.Count,sourceSha=Core10.Sha(source),bytesPerClip=new FileInfo(source).Length});
    }
    internal static void Run(AcceptanceContext c)
    {
        var p=c.Page;
        void Phase(string name,Action body)
        {
            var sw=Stopwatch.StartNew();
            Check.Log("performance_phase_start",new{name});
            body();
            Check.Log("performance_phase_end",new{name,elapsedMs=sw.Elapsed.TotalMilliseconds});
        }
        Phase("gallery-ready",()=>{
            p.Get("ImportClip");p.ResizeOwned(1440,900);p.Click("SizeM");
            p.Set("GallerySearch","qa-perf-127");
            Check.Wait(()=>p.ClipCards().Any(e=>e.Properties.Name.ValueOrDefault=="qa-perf-127"),"Last benchmark clip indexed",90);
            p.Set("GallerySearch","");
            Check.Wait(()=>p.ClipCards().Length>0,"Gallery displayed",30);
        });
        Phase("warmup",()=>Thread.Sleep(5000));
        Phase("idle-gallery",()=>Thread.Sleep(15000));
        Phase("navigation-6-cycles",()=>{
            for(int i=0;i<6;i++)
            {
                var sw=Stopwatch.StartNew();
                p.Nav("NavGames");p.Get("GameSearch");
                p.Nav("NavSettings");p.Get("SettingsSearch");
                p.Nav("NavClips");p.Get("ImportClip");
                Check.Wait(()=>p.ClipCards().Length>0,"Gallery after navigation");
                Check.Log("performance_latency",new{workload="navigation-cycle",iteration=i,ms=sw.Elapsed.TotalMilliseconds});
            }
        });
        Phase("editor-open",()=>{
            p.Set("GallerySearch","fixture-a");p.OpenClip("fixture-a");p.Click("ModeAdvanced");p.Get("NativeTimeline");
        });
        Phase("editor-scrub-6",()=>{
            int i=0;
            foreach(double t in new[]{1d,6d,2d,5d,3d,0d})
            {
                var sw=Stopwatch.StartNew();
                p.SetRange("NativeTimeline",t);
                Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-t)<.12,"Timeline UIA seek readback");
                Check.Log("performance_latency",new{workload="timeline-uia-readback",iteration=i++,ms=sw.Elapsed.TotalMilliseconds});
            }
        });
        Phase("editor-playback-4s",()=>{
            p.Click("PlaybackplayPause");
            Thread.Sleep(4000);
            p.Click("PlaybackplayPause");
            Check.That(p.Position("NativeTimeline")>2,"Playback timeline did not advance");
        });
        Phase("gallery-return",()=>{
            p.Click("ModeWatch");p.Nav("NavClips");p.Get("ImportClip");p.Set("GallerySearch","");
            Check.Wait(()=>p.ClipCards().Length>0,"Gallery return");
        });
        Phase("idle-after-navigation",()=>Thread.Sleep(15000));
        Check.Log("performance_complete",new{scope="UIA readiness, not rendered frame or pointer latency",addedClips=AddedClips,physical=false});
    }
    // Fresh disposable index for each run; same seed manifest, OS cache not flushed.
    // No physical input or pixel assertions. Actual seek settlement is not UIA readback.
    internal static void Retention(AcceptanceContext c)
    {
        var p=c.Page;
        void Phase(string name,Action body)
        {
            var sw=Stopwatch.StartNew();Check.Log("performance_phase_start",new{name});body();
            Check.Log("performance_phase_end",new{name,elapsedMs=sw.Elapsed.TotalMilliseconds});
        }
        void GalleryReady()
        {
            p.Get("ImportClip");Check.Wait(()=>p.ClipCards().Length>0,"Gallery visible",30);
        }
        int ThumbnailFiles()
        {
            var directory=Path.Combine(c.Fixture.Profile,"local","thumbs");
            return Directory.Exists(directory)?Directory.EnumerateFiles(directory,"*.jpg").Count():0;
        }
        Phase("gallery-ready",()=>{
            p.Get("ImportClip");p.ResizeOwned(1440,900);p.Click("SizeM");
            p.Set("GallerySearch","qa-perf-127");
            Check.Wait(()=>p.ClipCards().Length==1&&p.ClipCards()[0].Properties.Name.ValueOrDefault=="qa-perf-127","Indexed search result",90);
            p.Set("GallerySearch","");GalleryReady();
        });
        Check.Log("performance_usable",new{scope="launch to interactive indexed search and restored gallery; not first paint"});
        Phase("gallery-search-resize-scroll",()=>{
            for(int i=0;i<3;i++)
            {
                var sw=Stopwatch.StartNew();p.Set("GallerySearch",$"qa-perf-{i:D3}");
                Check.Wait(()=>p.ClipCards().Length==1&&p.ClipCards()[0].Properties.Name.ValueOrDefault==$"qa-perf-{i:D3}","Exact indexed query",20);
                p.Set("GallerySearch","");Check.Wait(()=>p.ClipCards().Length>1,"Search clear");
                Check.Log("performance_latency",new{workload="search-and-clear",iteration=i,ms=sw.Elapsed.TotalMilliseconds});
            }
            foreach(int width in new[]{1200,1440,1320,1440})
            {
                var sw=Stopwatch.StartNew();p.ResizeOwned(width,900);GalleryReady();
                Check.Log("performance_latency",new{workload="resize-uia",width,ms=sw.Elapsed.TotalMilliseconds});
            }
            var gallery=p.Get("Gallery",false);
            bool scroll=gallery.Patterns.Scroll.IsSupported&&gallery.Patterns.Scroll.Pattern.VerticallyScrollable.Value;
            Check.Log("performance_scroll_capability",new{scroll});
            if(scroll){
                foreach(double percent in new[]{25d,60d,95d,0d}){
                    var sw=Stopwatch.StartNew();gallery=p.Get("Gallery",false);
                    double before=gallery.Patterns.Scroll.Pattern.VerticalScrollPercent.Value;
                    var cards=p.ClipCards().Select(x=>x.Properties.AutomationId.ValueOrDefault).ToArray();
                    gallery.Patterns.Scroll.Pattern.SetScrollPercent(-1,percent);
                    try{
                        Check.Wait(()=>Math.Abs(p.Get("Gallery",false).Patterns.Scroll.Pattern.VerticalScrollPercent.Value-before)>.1
                            &&!p.ClipCards().Select(x=>x.Properties.AutomationId.ValueOrDefault).SequenceEqual(cards),"Scroll viewport change",8);
                        Check.Log("performance_latency",new{workload="scroll-uia",requested=percent,before,actual=p.Get("Gallery",false).Patterns.Scroll.Pattern.VerticalScrollPercent.Value,ms=sw.Elapsed.TotalMilliseconds});
                    }catch(TimeoutException){Check.Log("performance_scroll_unsettled",new{requested=percent,before,actual=p.Get("Gallery",false).Patterns.Scroll.Pattern.VerticalScrollPercent.Value});}
                    Thread.Sleep(700);
                }
            }
            Check.Log("performance_thumbnails",new{phase="gallery-workload",generatedFiles=ThumbnailFiles(),scope="disk artifacts, not visible pixels"});
        });
        Phase("warmup",()=>Thread.Sleep(5000));
        Phase("idle-gallery",()=>Thread.Sleep(15000));
        for(int block=0;block<3;block++)
        {
            int batch=block;
            Phase($"editor-block-{block+1}",()=>{
                for(int j=0;j<4;j++)
                {
                    int i=batch*4+j;var sw=Stopwatch.StartNew();
                    p.Set("GallerySearch","fixture-a");p.OpenClip("fixture-a");
                    Check.Log("performance_latency",new{workload="editor-watch-open",iteration=i,ms=sw.Elapsed.TotalMilliseconds});
                    p.Click("ModeQuickEdit");p.Get("AddRange");p.Click("ModeAdvanced");p.Get("NativeTimeline");
                    Check.Log("performance_latency",new{workload="editor-advanced-ready",iteration=i,ms=sw.Elapsed.TotalMilliseconds});
                    // Give both real audio waveform requests opportunity to complete.
                    Thread.Sleep(1200);
                    foreach(double target in new[]{1d,5d,0d}){
                        var seek=Stopwatch.StartNew();p.SetRange("NativeTimeline",target);
                        Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-target)<.12,"Timeline UIA readback");
                        Check.Log("performance_latency",new{workload="timeline-uia-readback",iteration=i,target,ms=seek.Elapsed.TotalMilliseconds});
                    }
                    if(j==0){
                        p.Click("PlaybackplayPause");Thread.Sleep(2000);p.Click("PlaybackplayPause");
                        Check.That(p.Position("NativeTimeline")>1,"Playback timeline advance");
                    }
                    p.Click("ModeWatch");var leave=Stopwatch.StartNew();p.Nav("NavClips");GalleryReady();
                    p.Set("GallerySearch","");Check.Wait(()=>p.ClipCards().Length>1,"Gallery after editor");
                    Check.Log("performance_latency",new{workload="editor-close-gallery",iteration=i,ms=leave.Elapsed.TotalMilliseconds});
                    Check.Log("retention_cycle",new{iteration=i+1,thumbnailFiles=ThumbnailFiles()});
                }
            });
            Phase($"idle-after-block-{block+1}",()=>Thread.Sleep(block==2?60000:15000));
        }
        Check.Log("performance_complete",new{scope="12 actual Watch/Quick/Advanced opens and closes; fresh-profile indexed gallery; UIA, not rendered latency",addedClips=AddedClips,physical=false});
    }
}
