using System.IO;
using System.Runtime.InteropServices;
using QuickClip;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

internal static partial class Program
{
    // Generated local fixtures only; no recording, app window, desktop or hardware.
    private static async Task MontageCase(string dir)
    {
        var root=Directory.CreateDirectory(Path.Combine(dir,"gallery")).FullName;
        var originals=new List<Item>();
        foreach(var name in new[]{"red","green","blue"})
        {
            string path=Path.Combine(root,name+".mp4");
            await Generate("-n","-f","lavfi","-i",$"color=c={name}:size=160x90:rate=10:duration=1.5","-c:v","libx264","-threads","1",path);
            originals.Add(Capture(path));
        }
        string song=Path.Combine(root,"music.wav");
        await Generate("-n","-f","lavfi","-i","sine=frequency=440:sample_rate=48000:duration=6",song);
        originals.Add(Capture(song));
        var workspace=new ProjectWorkspace(root,()=>true);
        var project=workspace.Create("Ordered montage");
        Need(await workspace.AddAsync(project,originals.Take(3).Select(x=>MediaSource.Capture(x.Path)).ToArray(),default)==3,"Project membership");
        await workspace.SetMusicAsync(project,MediaSource.Capture(song),default);
        workspace.Move(project,2,0);
        var reopened=workspace.Open(project.Folder);
        Need(Names(reopened).SequenceEqual(new[]{"blue.mp4","red.mp4","green.mp4"}),"Reopened montage order");
        var order=reopened.Clips.ToArray();
        var music=Capture(reopened.Music!);
        var members=order.Select(Capture).ToArray();
        var index=new LibraryIndex(Path.Combine(dir,"library.sqlite3"));
        var rootId=await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        bool indexed=false;
        var submit=workspace.Export(reopened,true,jobs,async(path,ct)=>{
            await index.ReconcileAsync(rootId,cancellationToken:ct);
            indexed=(await index.ReadGalleryAsync(rootId,path,ct)).Count==1;
        },null,default);
        var result=await submit.Completion.WaitAsync(TimeSpan.FromMinutes(2));
        Need(result.State==MediaJobState.Completed&&result.Output!=null&&indexed,"Montage export/index failed: "+result.Message);
        string output=result.Output!;
        string[] published=Directory.GetFiles(Path.Combine(root,"Montages"),"*.mp4");
        Need(published.Length==1&&published[0]==output,"Unexpected published montage files");
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker=jobs.Submit(new("fixture blocker",false,[],Path.Combine(dir,"blocker.tmp"),async(_,ct)=>{
            entered.TrySetResult();await gate.Task.WaitAsync(ct);return "";
        }));
        MediaJobView cancelled;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var queued=workspace.Export(reopened,true,jobs,(_,_)=>throw new InvalidOperationException("Cancelled output must not index"),null,default);
            Need(jobs.Snapshot().Single(x=>x.Id==queued.Id).State==MediaJobState.Queued,"Expected queued cancellation");
            jobs.Cancel(queued.Id);cancelled=await queued.Completion.WaitAsync(TimeSpan.FromSeconds(15));
            Need(cancelled.State==MediaJobState.Cancelled,"Queued export not cancelled");
        }
        finally{gate.TrySetResult();await blocker.Completion.WaitAsync(TimeSpan.FromSeconds(15));}
        string bad=Path.Combine(root,"broken.mp4");File.WriteAllText(bad,"synthetic invalid video");
        var badItem=Capture(bad);
        var badProject=workspace.Create("Invalid montage");
        Need(await workspace.AddAsync(badProject,[MediaSource.Capture(bad)],default)==1,"Invalid fixture member not added");
        var broken=workspace.Export(badProject,true,jobs,(_,_)=>throw new InvalidOperationException("Failed output must not index"),null,default);
        var failed=await broken.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Need(failed.State==MediaJobState.Failed,"Unreadable member did not fail");
        Need(Directory.GetFiles(Path.Combine(root,"Montages"),"*.mp4").SequenceEqual(published),"Cancel/error published an output");
        await index.ReconcileAsync(rootId);
        Need((await index.ReadGalleryAsync(rootId,output)).Count==1,"Montage index lost");
        foreach(var item in originals.Concat(members).Append(music).Append(badItem))Unchanged(item);
        Need(Names(workspace.Open(project.Folder)).SequenceEqual(Names(reopened)),"Montage order changed after export");
        Persist(Path.Combine(dir,"result.json"),new{phase="montage",passed=true,pid=Environment.ProcessId,root,project=reopened.Folder,order,music,originals,members,badItem,output,outputHash=Hash(output),database=Path.Combine(dir,"library.sqlite3"),cancelled=cancelled.State.ToString(),failed=failed.State.ToString()});
    }

    [DllImport("QuickClipCapture.dll",CharSet=CharSet.Unicode)]
    private static extern int qc_test_write_replay_slice(string master,string path,string proof,long fromUs,long toUs,long epoch,out long startUs,out long endUs,[Out]char[] error,int errorLength);

    private static async Task OverlapCase(string dir)
    {
        string root=Directory.CreateDirectory(Path.Combine(dir,"gallery")).FullName;
        string master=Path.Combine(dir,"master.mp4");
        string[] roles=["QuickClip Full Mix","Game","Chat","Mic"];
        var args=new List<string>{"-n","-f","lavfi","-i","testsrc2=size=96x64:rate=30:duration=9"};
        for(int i=0;i<roles.Length;i++)args.AddRange(["-f","lavfi","-i",$"sine=frequency={439+247*i}:sample_rate=48000:duration=9"]);
        args.AddRange(["-map","0:v"]);
        for(int i=0;i<roles.Length;i++)args.AddRange(["-map",$"{i+1}:a","-metadata:s:a:"+i,"handler_name="+roles[i]]);
        args.AddRange(["-c:a","aac","-aac_pns","0","-c:v","libx264","-profile:v","high","-g","30","-sc_threshold","0","-bf","0","-threads","2","-video_track_timescale","30",master]);
        await Generate(args.ToArray());
        var catalog=new ReplaySegmentCatalog(Path.Combine(dir,"sources.sqlite3"));
        var session=Guid.NewGuid();var gate=new object();
        // Test-only packet-proof mux from generated master; does not open capture devices.
        CaptureEngine.Initialize();
        string Save(string name,long from,long to)
        {
            string stage=ClipNaming.ReserveStagingPath(root,".mkv");
            string proof=SharedReplayStore.ProofPath(stage);
            var error=new char[1024];
            Need(qc_test_write_replay_slice(master,stage,proof,from,to,17,out long first,out long last,error,error.Length)!=0,new string(error).TrimEnd('\0'));
            using var handle=File.OpenHandle(proof,FileMode.Open,FileAccess.Read,FileShare.Read);
            Need(StandardReplayPublication.TryDescribeCreatedProof(handle,out var ownership),"Proof ownership missing");
            handle.Dispose();
            var receipt=new ReplaySaveReceipt(stage,"Fixture",session,15,null,TimeSpan.Zero,TimeSpan.FromTicks(first*10),TimeSpan.FromTicks(last*10),17,17,DateTimeOffset.UnixEpoch.AddTicks(first*10),[]){VideoOutput=new(96,64,30)};
            string path=StandardReplayPublication.Publish(receipt,root,name,()=>true,gate,catalog,ownership);
            ClipDetailsStore.Write(path,new(receipt.CapturedAt!.Value,receipt.Game){RecordingSessionId=session});
            return path;
        }
        string[] originals=[Save("replay",1,4_043_000),Save("replay",2_043_000,6_043_000),Save("replay",3_043_000,7_043_000)];
        session=Guid.NewGuid();
        string[] other=[Save("other",1,4_043_000),Save("other",2_043_000,6_043_000)];
        var items=originals.Concat(other).Select(Capture).ToArray();
        var db=Path.Combine(dir,"library.sqlite3");
        var index=new LibraryIndex(db,Path.Combine(AppProfile.LocalDirectory,"clip-details"));
        var settings=new AppSettings{ClipsFolder=root};
        var rootId=await index.RegisterRootAsync(root);await index.ReconcileAsync(rootId);
        var service=new ReplayOverlapService(index,catalog);
        var registry=new SessionMediaRegistry();
        var library=new LibraryPageService(async ct=>new LibrarySnapshot(PersonalLibrary.MaterializeIndexedClips(await index.ReadGalleryAsync(rootId,null,ct),ct,null,null,null),1),()=>1,item=>MediaSource.Capture(item.Path),registry,()=>[root]);
        var workflow=new NativeReplayOverlapWorkflow(library,()=>service,()=>settings,(result,ct)=>index.UndoReplayUnionAsync(settings,ct,result));
        var rows=await index.ReadGalleryAsync(rootId,null);
        var originalIds=rows.Where(x=>items.Any(i=>i.Path==x.Path)).ToDictionary(x=>x.Path,x=>x.Details.IndexId);
        Need(originalIds.Count==5&&originalIds.Values.All(x=>x!=null),"Missing original indexed IDs");
        async Task<string[]> CardIds(string[] paths)
        {
            var cards=(await library.PageAsync(new(0,100,"",true,false),1,default)).Items;
            return cards.Where(c=>registry.TryGetBinding(c.Id,out string path,out _)&&paths.Contains(path)).Select(c=>c.Id).ToArray();
        }
        var ids=await CardIds(originals);Need(ids.Length==3,"Original opaque IDs");
        bool invalid=false;try{await workflow.FindAsync([ids[0],ids[0]],default);}catch(ArgumentException){invalid=true;}
        Need(invalid,"Duplicate selection accepted");
        var group=(await workflow.FindAsync(ids,default)).Single();
        Need(group.Clips.Select(c=>c.Media.Path).SequenceEqual(originals),"Positive proof group order");
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        bool limit=false;try{await workflow.CombineAsync(group,29,jobs,default);}catch(ArgumentOutOfRangeException){limit=true;}
        Need(limit,"Invalid union limit accepted");
        bool busy=false;using(MediaOwnership.Current.TryReserveVisibility([MediaSource.Capture(originals[0])])){
            var rejected=await workflow.CombineAsync(group,60,jobs,default);
            busy=rejected.Job.State==MediaJobState.Failed&&rejected.ResultId==null&&
                rejected.Job.Message=="Close the selected clips and let any media jobs finish before combining.";
        }
        Need(busy,"Busy union accepted");
        var firstResult=await workflow.CombineAsync(group,60,jobs,default);
        Need(firstResult.Job.State==MediaJobState.Completed,"Combine job failed");
        Guid combined=firstResult.ResultId??throw new InvalidOperationException("Missing combined ID");
        var row=(await index.ReadGalleryAsync(rootId,null)).Single(x=>x.Details.IndexId==combined);
        Need(row.IsCombined&&File.Exists(row.Path),"Combined row missing");
        string retained=Path.Combine(dir,"combined-proof.mp4");File.Copy(row.Path,retained,false);
        Need(Hash(retained)==Hash(row.Path),"Combined evidence bytes changed");
        var otherGroup=(await workflow.FindAsync(await CardIds(other),default)).Single();
        var otherResult=await workflow.CombineAsync(otherGroup,60,jobs,default);
        Need(otherResult.Job.State==MediaJobState.Completed,"Second combine job failed");
        var otherId=otherResult.ResultId??throw new InvalidOperationException("Missing second combined ID");
        var otherRow=(await index.ReadGalleryAsync(rootId,null)).Single(x=>x.Details.IndexId==otherId);
        var second=Capture(otherRow.Path);
        var nativeId=(await CardIds([row.Path])).Single();
        Need(await workflow.UndoAsync(nativeId,default),"Targeted Undo failed");
        var remaining=await index.ReadGalleryAsync(rootId,null);
        Need(remaining.Any(x=>x.Details.IndexId==otherId&&x.IsCombined)&&!remaining.Any(x=>x.Details.IndexId==combined),"Targeted Undo affected wrong result");
        Need(originals.All(p=>remaining.Any(x=>x.Path==p&&x.Details.IndexId==originalIds[p])),"Original indexed IDs not restored");
        // Undo restores the selected group. The other active union still owns its originals.
        var storage=await index.ReplayStorageDirectoryAsync(otherId,default);
        var retainedItems=Directory.GetFiles(storage,"*.mkv").Select(Capture).ToArray();
        Need(retainedItems.Length==other.Length,"Retained member count differs");
        foreach(var item in items)
        {
            if(originals.Contains(item.Path))Unchanged(item);
            else
            {
                Need(!File.Exists(item.Path),"Active member left visible");
                Need(retainedItems.Count(i=>i.Stamp==item.Stamp&&i.Hash==item.Hash)==1,"Retained original changed");
            }
        }
        Unchanged(second);
        Persist(Path.Combine(dir,"result.json"),new{phase="overlap",passed=true,pid=Environment.ProcessId,root,database=db,master,masterHash=Hash(master),originals=items,retainedItems,originalIds,combined,combinedPath=row.Path,retained,retainedHash=Hash(retained),otherId,second,firstUs=group.FirstUs,lastUs=group.LastUs,invalid,busy,limit});
    }
}
