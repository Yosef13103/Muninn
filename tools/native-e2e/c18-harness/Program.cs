using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

internal static partial class Program
{
    private static string Parent=>Environment.GetEnvironmentVariable("MUNINN_QA_C18_ROOT")??throw new InvalidOperationException("Reviewed C18 launcher required");
    private sealed record Item(string Path,FileStamp Stamp,string Hash);
    private sealed record State(int Pid,string Folder,bool Restore,int Boundary,string[] Before,string[] After,
        Item Member,Item Music,Item[] Originals,Item Opaque);
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static Item Capture(string path)=>new(path,MediaSource.Capture(path).Stamp,Hash(path));
    private static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static void Unchanged(Item item){Need(Capture(item.Path)==item,"Changed original or soundtrack: "+item.Path);}
    private static string[] Names(Project p)=>p.Clips.Select(Path.GetFileName).OfType<string>().ToArray();
    private static async Task Generate(params string[] args)
    {
        var result=await Proc.RunAsync(Deps.FFmpeg??throw new IOException("Missing pinned ffmpeg"),["-hide_banner","-nostdin","-v","error",..args]);
        Need(result.ExitCode==0,result.StdErr);
    }
    private static void Persist(string path,object state)
    {
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough);
        JsonSerializer.Serialize(stream,state,state.GetType());stream.Flush(true);
    }
    private static async Task Interrupt(string dir,bool restore,int boundary)
    {
        string root=Directory.CreateDirectory(Path.Combine(dir,"gallery")).FullName;
        string pool=Directory.CreateDirectory(SharedReplayManifest.Pool(root)).FullName;
        string source=Path.Combine(pool,"shared.mkv");
        await Generate("-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1.5","-c:v","libx264","-threads","1",source);
        var stamp=MediaSource.Capture(source).Stamp;
        var slice=new SharedReplayManifest.Slice(Guid.NewGuid(),Path.GetRelativePath(root,source),stamp.Identity!,stamp.Created,stamp.Modified,stamp.Bytes,0,1_500_000,0,1_500_000,160,90);
        string manifest=new SharedReplayManifest(1,Guid.NewGuid(),Guid.NewGuid(),1,DateTimeOffset.UtcNow,"Fixture",0,1_500_000,[slice]).Publish(root,"middle");
        string first=Path.Combine(root,"z-first.mkv"),last=Path.Combine(root,"a-last.mkv"),song=Path.Combine(root,"music.wav");
        File.Copy(source,first);File.Copy(source,last);
        await Generate("-f","lavfi","-i","sine=frequency=440:sample_rate=44100","-t","2",song);
        Item[] originals=new[]{source,manifest,first,last,song}.Select(Capture).ToArray();
        var workspace=new ProjectWorkspace(root,()=>true);
        var p=workspace.Create("Restart");
        Need(await workspace.AddAsync(p,[MediaSource.Capture(first),MediaSource.Capture(manifest),MediaSource.Capture(last)],default)==3,"Missing project member");
        await workspace.SetMusicAsync(p,MediaSource.Capture(song),default);
        string[] all=Names(p);Need(all.SequenceEqual(new[]{"z-first.mkv","middle.mkv","a-last.mkv"}),"Unexpected original order");
        var member=Capture(p.Clips[1]);Need(member.Stamp.Identity!=stamp.Identity,"Shared member was not materialized");
        var music=Capture(p.Music!);
        string opaque=Path.Combine(p.Folder,".project-removed-0123456789abcdef0123456789abcdef.bak");File.WriteAllBytes(opaque,[1,4,9]);
        Guid id=Guid.Empty;
        if(restore){workspace.Remove(p,1);id=workspace.RemovedMembers(p).Single().Id;workspace.Move(p,1,0);}
        var state=new State(Environment.ProcessId,p.Folder,restore,boundary,Names(p),restore?[all[2],all[1],all[0]]:[all[0],all[2]],member,music,originals,Capture(opaque));
        Persist(Path.Combine(dir,"expected.json"),state);
        var fault=new ProjectWorkspace(root,()=>true,point=>{
            if((int)point!=boundary)return;
            Console.WriteLine(JsonSerializer.Serialize(new{phase="intentional_exit",pid=Environment.ProcessId,restore,boundary,point=point.ToString()}));Console.Out.Flush();
            Environment.Exit(91); // deliberately no managed finally blocks
        });
        if(restore)fault.RestoreRemoved(p,id);else fault.Remove(p,1);
        throw new InvalidOperationException("Failpoint was not reached");
    }
    private static void Reopen(string dir)
    {
        var state=JsonSerializer.Deserialize<State>(File.ReadAllBytes(Path.Combine(dir,"expected.json")))!;
        Need(state.Pid!=Environment.ProcessId,"Expected a distinct process");
        Need(File.Exists(Path.Combine(state.Folder,ProjectMemberRecovery.PendingName)),"Missing pending journal");
        var stage=Directory.EnumerateFiles(state.Folder,".quickclip-project-*.tmp").Select(Capture).ToArray();
        if(state.Boundary==2)Need(stage.Length==1,"Expected interrupted metadata staging file");
        var workspace=new ProjectWorkspace(Path.Combine(dir,"gallery"),()=>true);
        var p=workspace.Open(state.Folder);
        Need(p.RecoveredMemberOperation&&!File.Exists(Path.Combine(state.Folder,ProjectMemberRecovery.PendingName)),"Journal not reconciled");
        bool renamed=state.Boundary!=0;
        var expected=renamed?state.After:state.Before;
        Need(Names(p).SequenceEqual(expected),"Wrong order after restart");
        using(var saved=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(p.Folder,"project.json"))))
        {
            Need(saved.RootElement.GetProperty("clips").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(expected),"Wrong persisted order");
            Need(saved.RootElement.GetProperty("music").GetString()==Path.GetFileName(state.Music.Path),"Wrong soundtrack reference");
        }
        Need(p.Music==state.Music.Path,"Wrong soundtrack");
        Unchanged(state.Music);Unchanged(state.Opaque);foreach(var original in state.Originals)Unchanged(original);
        foreach(var residue in stage)Unchanged(residue);
        var removed=workspace.RemovedMembers(p);
        string occupant=state.Member.Path;
        if(state.Restore!=renamed)
        {
            var receipt=removed.Single();Need(receipt.Position==1&&receipt.Name=="middle.mkv","Wrong recovery receipt");
            occupant=Path.Combine(p.Folder,".project-removed-"+receipt.Id.ToString("N")+".bak");
        }
        else Need(removed.Length==0,"Unexpected active receipt");
        var actual=Capture(occupant);Need(state.Member.Stamp.MatchesPublishedRename(actual.Stamp)&&actual.Hash==state.Member.Hash,"Member changed");
        Need(!new ProjectWorkspace(Path.Combine(dir,"gallery"),()=>true).Open(p.Folder).RecoveredMemberOperation,"Recovery was not idempotent");
        var result=new{phase="reopened",passed=true,interruptedPid=state.Pid,reopenedPid=Environment.ProcessId,state.Restore,state.Boundary,order=expected,stagingResidue=stage.Length,memberHash=actual.Hash,soundtrackHash=state.Music.Hash,originals=state.Originals};
        Persist(Path.Combine(dir,"result.json"),result);Console.WriteLine(JsonSerializer.Serialize(result));
    }
    private sealed record TrashState(int Pid,Guid RootId,Guid IndexId,Guid ReceiptId,Item Video,Item[] Sounds,string Payload);
    private static bool TrashAllowed(string path,string gallery)=>LibraryFiles.EligibleFile(path)&&Path.GetDirectoryName(path)==gallery;
    private static async Task<string> LegacyPartRoundtrip(string dir,LibraryIndex index,MediaSource source)
    {
        var ranges=Enumerable.Range(0,64).Select(i=>new MediaRange(i/16d,(i+1)/16d)).ToArray();
        var old=ClipEditDraft.ForRanges(ranges,.3,false,[],null);
        Need(old.IsValid&&old.StorageVersion==2,"Invalid legacy 64-part fixture");
        await index.SaveEditDraftAsync(source.Path,source.Stamp,null,old);
        var file=new FileInfo(source.Path);var created=new DateTimeOffset(file.CreationTimeUtc);
        var clip=new ClipItem(file,new ClipDetails(created,"Fixture","Legacy 64"),new ClipHeader(null,created));
        var library=new QuickClip.Web.LibraryPageService(_=>Task.FromResult(new QuickClip.Web.LibrarySnapshot([clip],1)),()=>1,
            c=>MediaSource.Capture(c.Path),new QuickClip.Web.SessionMediaRegistry(),()=>[Path.GetDirectoryName(source.Path)!]);
        string id=(await library.PageAsync(new(0,10,"",true,false),1,default)).Items.Single().Id;
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var editor=new QuickClip.Web.WebEditorService(library,jobs);
            var service=new QuickClip.Web.WebEditDraftService(library,editor,
                s=>index.ReadEditDraftAsync(s.Path,s.Stamp),(s,p,d,ct)=>index.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            var opened=await service.ReadAsync(id,default,native:true);var parts=opened.Selection!.NativeParts!;
            Need(parts.Parts.Length==64&&parts.Ranges.SequenceEqual(ranges),"Legacy load truncated parts");
            var info=await editor.InspectAsync(id,default);
            var initial=parts.Project(new EditSelection(parts.Ranges,null,[], "mp4","high",null));
            var done=new TaskCompletionSource<EditSelection>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>{
                try
                {
                    using var view=new QuickClip.NativeUi.NativeEditView(info,initial,null!,id,default);
                    var quick=view.QuickFooter;var advanced=view.AdvancedTimeline;
                    void Arrange(System.Windows.FrameworkElement element){element.Measure(new System.Windows.Size(1200,350));element.Arrange(new System.Windows.Rect(0,0,1200,350));element.UpdateLayout();}
                    Arrange(quick);Arrange(advanced);
                    IEnumerable<System.Windows.Controls.Button> Buttons(System.Windows.DependencyObject root)
                    {
                        if(root is System.Windows.Controls.Button b)yield return b;
                        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
                            foreach(var child in Buttons(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return child;
                    }
                    System.Windows.Controls.Button Find(System.Windows.DependencyObject root,string aid)=>Buttons(root).Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==aid);
                    var qa=Find(quick,"AddRange");var aa=Find(advanced,"AddRange");
                    bool Feedback(System.Windows.Controls.Button b)=>!b.IsEnabled&&System.Windows.Controls.ToolTipService.GetShowOnDisabled(b)&&((string)b.ToolTip).Contains("10");
                    Need(Feedback(qa)&&Feedback(aa),"Legacy cap feedback missing");
                    string? feedback=null;view.Report+=s=>feedback=s;
                    view.AddRange();Need(view.Parts.Parts.SequenceEqual(parts.Parts)&&feedback?.Contains("10")==true,"Legacy add did not reject truthfully");
                    Need(view.SetRange(0,0,.125),"Legacy part edit refused");
                    view.SelectPart(63,false);
                    var remove=Find(quick,"QuickRemovePart");
                    Need(remove.IsEnabled,"Legacy part remove disabled");
                    remove.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Need(view.Parts.Parts.Length==63&&Feedback(qa)&&Feedback(aa)&&view.Parts.Parts.Select(x=>x.Id).SequenceEqual(parts.Parts.Take(63).Select(x=>x.Id)),"Legacy removal/identity failed");
                    var edited=view.Parts.Parts.ToArray();view.Undo();Need(view.Parts.Parts.Length==64,"Legacy undo lost part");
                    view.Redo();Need(view.Parts.Parts.SequenceEqual(edited),"Legacy redo differed");
                    done.SetResult(view.Selection);
                }
                catch(Exception ex){done.SetException(ex);}
            }){IsBackground=true};thread.SetApartmentState(ApartmentState.STA);thread.Start();
            var selection=await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await service.SaveAsync(id,selection,opened.Revision,.3,default);
            var reopened=await service.ReadAsync(id,default,native:true);
            var persisted=await index.ReadEditDraftAsync(source.Path,source.Stamp);
            Need(persisted?.State?.StorageVersion==3&&reopened.Selection!.NativeParts!.Parts.SequenceEqual(selection.NativeParts!.Parts),"Edited legacy roundtrip differed");
            Persist(Path.Combine(dir,"legacy.json"),new{passed=true,oldPayload=old.Serialize(),loaded=parts,edited=selection.NativeParts,reopened=reopened.Selection!.NativeParts,persistedPayload=persisted!.Payload,quickDisabled=true,advancedDisabled=true,undoRestored64=true});
            return persisted.Payload;
        }
        finally{await jobs.StopAsync();}
    }
    private static async Task TrashInterrupt(string dir)
    {
        string gallery=Directory.CreateDirectory(Path.Combine(dir,"gallery")).FullName;
        string video=Path.Combine(gallery,"original.mp4"),a=Path.Combine(dir,"a.wav"),b=Path.Combine(dir,"b.wav");
        await Generate("-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","4","-c:v","libx264","-threads","1",video);
        await Generate("-f","lavfi","-i","sine=frequency=440:sample_rate=48000:duration=1",a);
        await Generate("-f","lavfi","-i","sine=frequency=880:sample_rate=48000:duration=1",b);
        var index=new LibraryIndex(Path.Combine(dir,"library.sqlite3"));
        var rootId=await index.RegisterRootAsync(gallery);await index.ReconcileAsync(rootId);
        var row=(await index.ReadGalleryAsync(rootId,null)).Single();
        await index.SaveGalleryDetailsAsync(new(row.Path,row.Stamp,row.Details),row.Details with{Title="V5 recovered",IsFavorite=true,Tags=["Fixture"],Bookmarks=[new(1,"Keep")]},default);
        row=(await index.ReadGalleryAsync(rootId,null)).Single();
        var source=MediaSource.Capture(video);
        var first=(await EditorSound.ImportAsync(a,.1,4,default)) with{TrimLength=.8,Gain=.5};
        var second=(await EditorSound.ImportAsync(b,.4,4,default)) with{TrimStart=.2,TrimLength=.7,Gain=1.5,Muted=true};
        var parts=EditorParts.FromLegacy([new MediaRange(.2,.6),new MediaRange(1,1.4)],null).Add(4,.4).WithCrop(new EditCrop(20,10,120,60));
        var draft=ClipEditDraft.ForParts(parts,.3,false,[]) with{Sounds=[first,second]};
        Need(draft.IsValid&&draft.StorageVersion==5,"Expected valid v5 draft");
        string legacyPayload=await LegacyPartRoundtrip(dir,index,source);
        await index.SaveEditDraftAsync(video,source.Stamp,legacyPayload,draft);
        Need((await index.ReadEditDraftAsync(video,source.Stamp))?.Payload==draft.Serialize(),"Initial draft mismatch");
        var journal=new NativeTrashJournal(Path.Combine(dir,"journal"),path=>TrashAllowed(path,gallery)?gallery:null);
        bool Allowed(string path)=>TrashAllowed(path,gallery);
        var original=Capture(video);var sounds=new[]{Capture(a),Capture(b)};
        var receipt=await journal.MoveAsync(Guid.NewGuid(),source,row.Details,Allowed,index.ValidateTrashAsync,default);
        Need(!File.Exists(video)&&Hash(receipt.Retained)==original.Hash,"Trash move lost original");
        await index.ReconcileAsync(rootId);Need((await index.ReadGalleryAsync(rootId,null)).Count==0,"Gallery still shows trashed source");
        File.WriteAllText(video,"foreign fixture");
        bool rejected=false;
        try{await journal.RestoreAsync(receipt.Id,Allowed,index.RebindTrashRestoreAsync,default);}
        catch(ExportException){rejected=true;}
        Need(rejected&&File.ReadAllText(video)=="foreign fixture"&&Hash(receipt.Retained)==original.Hash,"Foreign occupant changed");
        File.Delete(video);
        File.SetCreationTimeUtc(receipt.Retained,new DateTime(source.Stamp.Created,DateTimeKind.Utc).AddMinutes(-10));
        Persist(Path.Combine(dir,"expected.json"),new TrashState(Environment.ProcessId,rootId,receipt.IndexId,receipt.Id,original,sounds,draft.Serialize()));
        bool interrupted=false;
        try{await journal.RestoreAsync(receipt.Id,Allowed,(_,_,_,_,_)=>throw new IOException("intentional index interruption"),default);}
        catch(IOException ex) when(ex.Message=="intentional index interruption"){interrupted=true;}
        Need(interrupted&&journal.Inventory(Allowed,default).Single().IndexRepairPending&&!File.Exists(receipt.Retained)&&Hash(video)==original.Hash,"Expected pending repair");
        Environment.Exit(91);
    }
    private static async Task TrashReopen(string dir)
    {
        var e=JsonSerializer.Deserialize<TrashState>(File.ReadAllBytes(Path.Combine(dir,"expected.json")))!;
        Need(e.Pid!=Environment.ProcessId,"Distinct reopen process required");
        string gallery=Path.Combine(dir,"gallery"),video=Path.Combine(gallery,"original.mp4");
        Need(e.Video.Path==video&&e.Sounds.Select(s=>s.Path).SequenceEqual(new[]{Path.Combine(dir,"a.wav"),Path.Combine(dir,"b.wav")}),"Unexpected fixture identity");
        var index=new LibraryIndex(Path.Combine(dir,"library.sqlite3"));
        var journal=new NativeTrashJournal(Path.Combine(dir,"journal"),path=>TrashAllowed(path,gallery)?gallery:null);
        bool Allowed(string path)=>TrashAllowed(path,gallery);
        Need(journal.Inventory(Allowed,default).Single().IndexRepairPending,"Missing persisted pending repair");
        await journal.RestoreAsync(e.ReceiptId,Allowed,index.RebindTrashRestoreAsync,default);
        Need(journal.Inventory(Allowed,default).Length==0,"Trash inventory not resolved");
        var row=(await index.ReadGalleryAsync(e.RootId,null)).Single();
        Need(row.Details.IndexId==e.IndexId&&row.Details.Title=="V5 recovered"&&row.Details.IsFavorite&&row.Details.Tags.SequenceEqual(new[]{"Fixture"})&&row.Details.Bookmarks.Single().Seconds==1,"Restored metadata mismatch");
        var actual=Capture(video);
        Need(actual.Hash==e.Video.Hash&&e.Video.Stamp.MatchesPublishedRename(actual.Stamp)&&e.Video.Stamp.Created!=actual.Stamp.Created,"Restored file identity mismatch");
        foreach(var sound in e.Sounds)Unchanged(sound);
        var stored=await index.ReadEditDraftAsync(video,actual.Stamp);
        Need(stored?.State?.StorageVersion==5&&stored.Payload==e.Payload,"Exact restored v5 payload mismatch");
        var restored=stored!.State!.Sounds!;
        Need(restored.Length==2&&restored[1].Muted,"Missing restored sound settings");
        string muted=Path.Combine(dir,"muted.wav"),unmuted=Path.Combine(dir,"unmuted.wav");
        await EditorSound.RenderMixAsync(restored,4,muted,default);
        await EditorSound.RenderMixAsync([restored[0],restored[1] with{Muted=false}],4,unmuted,default);
        foreach(var sound in e.Sounds)Unchanged(sound);
        Need(Capture(video)==actual,"Source changed during mix");
        Persist(Path.Combine(dir,"result.json"),new{phase="trash-reopened",passed=true,pid=Environment.ProcessId,interruptedPid=e.Pid,video=actual,indexId=e.IndexId,payload=stored.Payload,muted=Capture(muted),unmuted=Capture(unmuted)});
    }
    private static async Task<int> Main(string[] args)
    {
        try
        {
            Need(args.Length==2||args.Length==4,"Invalid arguments");
            string parent=Path.GetFullPath(Parent),dir=Path.GetFullPath(args[1]);
            string name=Path.GetFileName(dir);
            Need(Path.GetDirectoryName(dir)==parent&&System.Text.RegularExpressions.Regex.IsMatch(name,@"^(w9-restart-(false|true)-[0-3]|montage|overlap|trash-v5)$"),"Unexpected fixture path");
            Need(Environment.GetEnvironmentVariable("MUNINN_DATA_DIR")==Path.Combine(dir,"profile")&&Environment.GetEnvironmentVariable("MUNINN_QA_C18_APP_SHA")==Hash(typeof(AppProfile).Assembly.Location),"Profile or application identity mismatch");
            for(string? p=parent;p!=null;p=Path.GetDirectoryName(p))Need((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"Reparse fixture ancestor");
            AppProfile.TestRoot=Path.Combine(dir,"profile");AppSettings.SaveDisabled=true;
            Need(LibraryFiles.InspectPath(parent,true)==ClipAvailability.Available,"Unsafe fixture parent");
            if(args[0] is "interrupt" or "montage" or "overlap" or "trash-interrupt"){Need(!Directory.Exists(dir),"Fixture already exists");Directory.CreateDirectory(dir);}
            Need(LibraryFiles.InspectPath(dir,true)==ClipAvailability.Available,"Unsafe fixture");
            if(args[0]=="interrupt"){
                Need(args.Length==4&&name==$"w9-restart-{args[2]}-{args[3]}"&&int.Parse(args[3]) is >=0 and <=3,"Restart case mismatch");
                await Interrupt(dir,bool.Parse(args[2]),int.Parse(args[3]));
            }
            else if(args[0]=="reopen"){Need(args.Length==2&&name.StartsWith("w9-restart-"),"Wrong reopen case");Reopen(dir);}
            else if(args[0]=="montage"&&name=="montage")await MontageCase(dir);
            else if(args[0]=="overlap"&&name=="overlap")await OverlapCase(dir);
            else if(args[0]=="trash-interrupt"&&name=="trash-v5")await TrashInterrupt(dir);
            else if(args[0]=="trash-reopen"&&name=="trash-v5")await TrashReopen(dir);
            else throw new ArgumentException("Unknown mode");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
