"""Independent post-exit C-18/C-11 service oracle; never launches the product."""
import argparse,json,sqlite3,subprocess,math,struct,re,hashlib
from pathlib import Path
import candidate_pin as pin
import reviewed_candidate as reviewed
from verify_library_h5 import require,load
from motion_media_oracle import source_pts,decode_frame,mae
from run_c18_services import DONOR,DONOR_SHA,inventory

def item_path(item,case):
    p=pin.contained(Path(item["Path"]),case)
    require(p.is_file() and p.stat().st_size==item["Stamp"]["Bytes"] and pin.sha(p)==item["Hash"],"Fixture bytes changed: "+str(p))
    return p
def restart(case,restore,boundary):
    e=load(case/"expected.json");r=load(case/"result.json")
    require(e["Restore"] is restore and r["Restore"] is restore and e["Boundary"]==r["Boundary"]==boundary,"Wrong restart case")
    require(r["phase"]=="reopened" and r["passed"] is True and r["interruptedPid"]==e["Pid"] and r["reopenedPid"]!=e["Pid"],"Separate reopen not proven")
    before=["a-last.mkv","z-first.mkv"] if restore else ["z-first.mkv","middle.mkv","a-last.mkv"]
    after=["a-last.mkv","middle.mkv","z-first.mkv"] if restore else ["z-first.mkv","a-last.mkv"]
    expected=after if boundary!=0 else before
    require(e["Before"]==before and e["After"]==after and r["order"]==expected,"Restart order differs")
    folder=pin.contained(Path(e["Folder"]),case)
    saved=load(folder/"project.json")
    require(saved["clips"]==expected and saved["music"]==Path(e["Music"]["Path"]).name,"Persisted project order/music differs")
    require(not (folder/".project-member-operation.json").exists(),"Pending journal remains")
    require(r["originals"]==e["Originals"],"Original evidence differs")
    for item in [*e["Originals"],e["Music"],e["Opaque"]]:item_path(item,case)
    member=Path(e["Member"]["Path"]);require(member.parent==folder and member.name=="middle.mkv","Wrong recovered member")
    receipts=[]
    for p in folder.glob(".project-removed-*.json"):
        receipt=load(pin.contained(p,folder))
        retained=folder/(p.stem+".bak")
        if retained.exists():
            require(receipt["Name"]=="middle.mkv" and receipt["Position"]==1,"Unexpected active receipt")
            receipts.append(retained)
    removed="middle.mkv" not in expected
    require(len(receipts)==int(removed) and member.exists()!=removed,"Member/receipt occupancy mismatch")
    actual=pin.contained(receipts[0] if removed else member,folder)
    require(actual.stat().st_size==e["Member"]["Stamp"]["Bytes"] and pin.sha(actual)==e["Member"]["Hash"]==r["memberHash"],"Recovered member bytes differ")
    require(r["soundtrackHash"]==e["Music"]["Hash"],"Soundtrack evidence differs")
    residues=list(folder.glob(".quickclip-project-*.tmp"))
    require(len(residues)==r["stagingResidue"]==int(boundary==2),"Unexpected staging residue")
    return dict(case=case.name,order=expected,interruptedPid=e["Pid"],reopenedPid=r["reopenedPid"],memberHash=r["memberHash"],stagingResidue=len(residues))

def db_rows(path,root):
    with sqlite3.connect(path.as_uri()+"?mode=ro",uri=True,timeout=4) as c:
        c.execute("PRAGMA query_only=ON")
        require(c.execute("PRAGMA quick_check").fetchall()==[("ok",)] and not c.execute("PRAGMA foreign_key_check").fetchall(),"Library database integrity failure")
        rows=c.execute("SELECT id,path,availability,bytes FROM clips").fetchall()
        require(all(Path(x[1]).is_relative_to(root) for x in rows),"Indexed path outside disposable gallery")
        return rows

def stream_info(fp,path):
    return json.loads(subprocess.check_output([str(fp),"-v","error","-show_streams","-show_format","-of","json",str(path)],timeout=30))
def pcm(ff,path,ordinal):
    return subprocess.check_output([str(ff),"-v","error","-nostdin","-i",str(path),"-map",f"0:a:{ordinal}","-c:a","pcm_s32le","-f","s32le","-"],timeout=30)
def framemd5(ff,path):
    s=subprocess.check_output([str(ff),"-v","error","-nostdin","-i",str(path),"-map","0:v","-f","framemd5","-"],text=True,timeout=30)
    return [x.rsplit(",",1)[-1].strip() for x in s.splitlines() if x and not x.startswith("#")]

def trash_v5(case,ff,fp):
    e=load(case/"expected.json");r=load(case/"result.json")
    require(r["phase"]=="trash-reopened" and r["passed"] is True and
            r["interruptedPid"]==e["Pid"] and r["pid"]!=e["Pid"],"Distinct Trash restart not proven")
    video=item_path(e["Video"],case)
    require(video==case/"gallery/original.mp4" and item_path(r["video"],case)==video and
            r["video"]["Hash"]==e["Video"]["Hash"],"Restored original identity differs")
    before=e["Video"]["Stamp"];after=r["video"]["Stamp"]
    require(before["Created"]!=after["Created"] and all(before[k]==after[k] for k in ("Modified","Bytes","Identity")),
            "Creation-stamp rebind not proven")
    require(len(e["Sounds"])==2 and [item_path(x,case).name for x in e["Sounds"]]==["a.wav","b.wav"],
            "Restored sound assets missing")
    require(r["payload"]==e["Payload"],"Restored payload differs")
    draft=json.loads(r["payload"]);sounds=draft["Sounds"];parts=draft["NativeParts"]
    require(len(sounds)==2 and all(s["Source"]["Path"]==x["Path"] and s["Source"]["Stamp"]==x["Stamp"]
            for s,x in zip(sounds,e["Sounds"])),"Draft sound identities differ")
    require([(s["Offset"],s["TrimStart"],s["TrimLength"],s["Gain"],s.get("Muted",False)) for s in sounds]
            ==[(.1,0,.8,.5,False),(.4,.2,.7,1.5,True)],"Draft sound controls differ")
    require([(p["Range"]["Start"],p["Range"]["End"]) for p in parts["Parts"]]==[(.2,.6),(1,1.4),(.4,2.4)]
            and parts["SelectedId"]==parts["Parts"][2]["Id"] and
            parts["Parts"][2]["Crop"]==dict(X=20,Y=10,W=120,H=60),"Draft part order, selection or crop differs")
    db=pin.contained(case/"library.sqlite3",case);rows=db_rows(db,case/"gallery")
    canon=lambda x:str(x).replace("-","").lower()
    require(len(rows)==1 and canon(rows[0][0])==canon(e["IndexId"])==canon(r["indexId"])
            and Path(rows[0][1])==video and rows[0][2]==0 and rows[0][3]==after["Bytes"],"Restored Gallery row differs")
    with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=4) as c:
        require(c.execute("SELECT version,payload,created_ticks,modified_ticks,bytes,file_id FROM edit_drafts ORDER BY created_ticks").fetchall()
                ==[(5,e["Payload"],stamp["Created"],stamp["Modified"],stamp["Bytes"],stamp["Identity"]) for stamp in sorted((before,after),key=lambda x:x["Created"])],
                "Persisted v5 payload/key mismatch")
    require((case/"journal"/(canon(e["ReceiptId"])+".done")).is_file() and
            not list((case/"gallery").glob(".muninn-trash-*.bak")),"Unresolved Trash receipt")
    def levels(item):
        p=item_path(item,case)
        streams=[s for s in stream_info(fp,p)["streams"] if s["codec_type"]=="audio"]
        require(len(streams)==1 and int(streams[0]["sample_rate"])==48000,"Invalid recovered PCM")
        n=streams[0]["channels"];raw=pcm(ff,p,0)
        require(n>=1 and abs(len(raw)/(4*n*48000)-4)<.02,"Recovered PCM length differs")
        samples=struct.unpack("<"+"i"*(len(raw)//4),raw)[::n]
        def band(hz,start,end):
            chunk=samples[round(start*48000):round(end*48000)]
            a=sum(x*math.cos(2*math.pi*hz*i/48000) for i,x in enumerate(chunk))
            b=sum(x*math.sin(2*math.pi*hz*i/48000) for i,x in enumerate(chunk))
            return 20*math.log10(max(2*math.hypot(a,b)/len(chunk)/2**31,1e-12))
        return dict(first=band(440,.5,.75),second=band(880,.5,.75),secondEarly=band(880,.15,.35),
                    firstLate=band(440,1.2,1.4),secondLate=band(880,1.2,1.4))
    legacy=load(case/"legacy.json")
    initial=json.loads(legacy["oldPayload"]);loaded=legacy["loaded"];edited=legacy["edited"]
    ranges=[dict(Start=i/16,End=(i+1)/16) for i in range(64)]
    require(legacy["passed"] is True and legacy["quickDisabled"] is True and legacy["advancedDisabled"] is True
            and legacy["undoRestored64"] is True and initial["Ranges"]==ranges
            and [p["Range"] for p in loaded["Parts"]]==ranges,"64-part legacy load or cap evidence differs")
    expected_parts=[dict(p) for p in loaded["Parts"][:63]]
    expected_parts[0]["Range"]=dict(Start=0,End=.125)
    require(edited["Parts"]==expected_parts and len({p["Id"] for p in loaded["Parts"]})==64
            and legacy["reopened"]==edited and json.loads(legacy["persistedPayload"])["NativeParts"]==edited,
            "Legacy edit/remove/reopen changed independent identities")
    muted=levels(r["muted"]);unmuted=levels(r["unmuted"])
    require(-40<muted["first"]<-10 and -40<unmuted["second"]<-10 and muted["second"]<-65
            and abs(muted["first"]-unmuted["first"])<1 and unmuted["secondEarly"]<-65
            and unmuted["firstLate"]<-65 and unmuted["secondLate"]<-65,"Restored mute/placement PCM differs")
    return dict(case="trash-v5",interruptedPid=e["Pid"],reopenedPid=r["pid"],indexId=e["IndexId"],
                originalSha256=e["Video"]["Hash"],soundHashes=[s["Hash"] for s in e["Sounds"]],
                legacyParts=dict(loaded=64,edited=63,quickDisabled=True,advancedDisabled=True,undoRestored64=True,evidenceSha256=pin.sha(case/"legacy.json")),payloadSha256=hashlib.sha256(e["Payload"].encode()).hexdigest().upper(),
                pcmDb=dict(muted=muted,unmuted=unmuted))
def montage(case,ff,fp):
    r=load(case/"result.json");require(r["phase"]=="montage" and r["passed"] is True and r["cancelled"]=="Cancelled" and r["failed"]=="Failed","Montage outcome differs")
    root=pin.contained(Path(r["root"]),case);project=pin.contained(Path(r["project"]),root)
    for item in [*r["originals"],*r["members"],r["music"],r["badItem"]]:item_path(item,case)
    order=[pin.contained(Path(p),project) for p in r["order"]]
    expected=["blue.mp4","red.mp4","green.mp4"]
    require([p.name for p in order]==expected and load(project/"project.json")["clips"]==expected,"Montage order differs")
    output=pin.contained(Path(r["output"]),root)
    require(pin.sha(output)==r["outputHash"] and list((root/"Montages").glob("*.mp4"))==[output],"Unexpected output files or bytes")
    rows=db_rows(pin.contained(Path(r["database"]),case),root)
    match=[x for x in rows if Path(x[1])==output]
    require(len(match)==1 and match[0][2]==0 and match[0][3]==output.stat().st_size,"Montage index differs")
    size,duration,pts=source_pts(fp,output)
    require(size==(160,90) and abs(duration-4.5)<=.15,"Montage dimensions/duration differ")
    errors=[]
    for i,src in enumerate(order):
        t=i*1.5+.75;idx=min(range(len(pts)),key=lambda j:abs(pts[j]-t))
        actual=decode_frame(ff,output,idx);expected_pixels=decode_frame(ff,src,5)
        err=mae(actual,expected_pixels)
        require(err<=12 and all(mae(actual,decode_frame(ff,other,5))>err+20 for other in order if other!=src),"Actual montage frame order differs")
        errors.append(err)
    audio=[s for s in stream_info(fp,output)["streams"] if s["codec_type"]=="audio"]
    require(len(audio)==1 and audio[0].get("tags",{}).get("handler_name")=="Soundtrack","Soundtrack stream absent")
    raw=pcm(ff,output,0);channels=audio[0]["channels"];rate=int(audio[0]["sample_rate"])
    require(channels>=1 and rate==48000 and len(raw)//(4*channels)>=rate*4,"Soundtrack duration differs")
    # Decode actual PCM and compare energy near 440Hz against two wrong frequencies.
    samples=struct.unpack("<"+"i"*(len(raw)//4),raw)[rate*channels//2:rate*channels:channels]
    def energy(freq):
        a=sum(x*math.cos(2*math.pi*freq*i/rate) for i,x in enumerate(samples))
        b=sum(x*math.sin(2*math.pi*freq*i/rate) for i,x in enumerate(samples))
        return a*a+b*b
    require(energy(440)>100*max(energy(220),energy(880),1),"Actual soundtrack tone missing")
    return dict(outputHash=r["outputHash"],order=expected,duration=duration,dimensions=list(size),mae=errors,soundtrackHz=440,rows=len(rows))

def overlap(case,ff,fp):
    r=load(case/"result.json")
    require(r["phase"]=="overlap" and r["passed"] is True and all(r[k] is True for k in ("invalid","busy","limit")),"Overlap negative controls missing")
    root=pin.contained(Path(r["root"]),case)
    originals=[pin.contained(Path(x["Path"]),root,False) for x in r["originals"]]
    require(len(originals)==len(set(originals))==5,"Original fixtures incomplete")
    second=item_path(r["second"],case)
    master=pin.contained(Path(r["master"]),case);retained=pin.contained(Path(r["retained"]),case)
    require(pin.sha(master)==r["masterHash"] and pin.sha(retained)==r["retainedHash"],"Overlap evidence bytes drift")
    rows=db_rows(pin.contained(Path(r["database"]),case),root)
    def canonical(g):return str(g).replace("-","").lower()
    for path,id in r["originalIds"].items():
        require(any(Path(x[1])==Path(path) and canonical(x[0])==canonical(id) for x in rows),"Original indexed identity differs")
    require(set(map(Path,r["originalIds"]))==set(originals),"Original identity inventory differs")
    with sqlite3.connect(Path(r["database"]).as_uri()+"?mode=ro",uri=True,timeout=4) as c:
        active={canonical(id):value for id,value in c.execute("SELECT clip_id,active FROM replay_unions")}
        stored={}
        if "retainedItems" in r:
            stored={canonical(i):pin.contained(Path(p),root) for i,p in c.execute(
                "SELECT m.clip_id,t.retained_path FROM replay_union_members m JOIN replay_retained_media t ON m.clip_id=t.clip_id WHERE m.union_id=?",
                (canonical(r["otherId"]),))}
            require(len(stored)==len(r["retainedItems"])==len(set(stored.values()))==2 and set(stored.values())=={item_path(x,case) for x in r["retainedItems"]},"Active union storage differs")
    for item,path in zip(r["originals"],originals):
        member=stored.get(canonical(r["originalIds"][str(path)]))
        if member is not None:
            require(not path.exists() and any(x==dict(item,Path=str(member)) for x in r["retainedItems"]),"Retained original changed")
        else:item_path(item,case)
    require(active.get(canonical(r["combined"]))==0 and active.get(canonical(r["otherId"]))==1,"Targeted Undo did not preserve other union")
    require(any(Path(x[1])==second and canonical(x[0])==canonical(r["otherId"]) for x in rows),"Other union index absent")
    start=round(r["firstUs"]*30/1_000_000);end=round(r["lastUs"]*30/1_000_000)
    require(start==0 and 180<=end<=220,"Unexpected union span")
    ref=framemd5(ff,master);actual=framemd5(ff,retained)
    require(len(ref)==270 and actual==ref[start:end+1],"Decoded union frames differ from continuous source")
    streams=[s for s in stream_info(fp,retained)["streams"] if s["codec_type"]=="audio"]
    require([s.get("tags",{}).get("handler_name") for s in streams]==["QuickClip Full Mix","Game","Chat","Mic"],"Union audio stream layout differs")
    samples=[]
    for i in range(4):
        a=pcm(ff,retained,i);b=pcm(ff,master,i)
        expected_bytes=(r["lastUs"]*48000//(1_000_000*1024)+1)*1024*4
        require(len(a)==expected_bytes and a==b[:len(a)],"Decoded union PCM differs from source")
        samples.append(len(a)//4)
    return dict(retainedSha256=r["retainedHash"],frames=len(actual),pcmSamples=samples,targetedUndo=True,otherResultSha256=pin.sha(second),originals=len(originals))

def historical():
    require(pin.sha(DONOR)==DONOR_SHA,"Historical donor pin changed")
    d=load(DONOR);folder=DONOR.parent
    for item in d["logs"]:
        require(pin.sha(pin.contained(folder/item["path"],folder))==item["sha256"],"Historical donor log/source drift")
    snapshot=pin.EVIDENCE/"wave9-20261130/snapshots/library-games"
    for item in d["files"]:require(pin.sha(pin.contained(snapshot/item["path"],snapshot))==item["sha256"],"Historical donor source snapshot drift")
    cases=[]
    for row in d["processCases"]:
        case=pin.contained(Path(row["fixture"]),pin.ROOT/"5. Data/Fixtures/lg")
        require(pin.sha(case/"expected.json")==row["expectedSha256"] and pin.sha(case/"result.json")==row["resultSha256"],"Historical case hash changed")
        result=restart(case,row["restore"],row["boundary"])
        require(result["order"]==row["order"] and result["interruptedPid"]==row["beforePid"] and result["reopenedPid"]==row["afterPid"],"Historical restart pin differs")
        cases.append(result)
    require(len(cases)==8,"Incomplete historical restart matrix")
    return dict(scope="historical read-only restart revalidation; not current candidate acceptance",sourcePinSha256=DONOR_SHA,accepted=False,cases=cases)

def restart_child_receipts(case, out, row):
    """Bind existing supervisor receipts and actual child stdout; no decoding.
    The old Trash producer emits no stdout marker, so report weaker evidence.
    """
    name=row["case"]
    e=load(pin.contained(case/"expected.json",case))
    result=load(pin.contained(case/"result.json",case))
    trash=name=="trash-v5"
    before,after=row["before"],row["after"]
    def checked_log(mode,event,code):
        log=pin.contained(out/(name+"-"+mode+".log"),out)
        side=pin.contained(log.with_suffix(".exit.json"),out)
        require(load(side)==event and event["exit"]==event["expectedExit"]==code and
                type(event["pid"]) is int and event["pid"]>0 and
                type(event["elapsedSeconds"]) in (int,float) and
                math.isfinite(event["elapsedSeconds"]) and event["elapsedSeconds"]>0 and
                pin.sha(log)==event["logSha256"],"Child exit/log identity differs")
        return log.read_text(encoding="utf-8-sig").splitlines()
    interrupt=checked_log("trash-interrupt" if trash else "interrupt",before,91)
    reopen=checked_log("trash-reopen" if trash else "reopen",after,0)
    require(before["pid"]==e["Pid"]==result["interruptedPid"] and
            after["pid"]==result["pid" if trash else "reopenedPid"] and
            before["pid"]!=after["pid"] and result["passed"] is True,
            "Distinct restart process identities differ")
    def marker(lines,phase):
        rows=[]
        for line in lines:
            if not line.lstrip().startswith("{"):continue
            try:record=json.loads(line)
            except ValueError:raise ValueError("Malformed child phase marker")
            require(isinstance(record,dict),"Invalid child phase record")
            if "phase" in record:rows.append(record)
        require(len(rows)==1 and rows[0].get("phase")==phase,"Missing/duplicate/wrong child phase marker")
        return rows[0]
    if trash:
        require(result["phase"]=="trash-reopened","Wrong Trash phase")
        # Empty old stdout is not a successful phase marker. New producers
        # may supply both explicit markers; never accept one-sided evidence.
        stdout_bound=bool(interrupt or reopen)
        if stdout_bound:
            x=marker(interrupt,"trash-intentional-exit")
            require(x["pid"]==before["pid"],"Trash failpoint PID differs")
            require(marker(reopen,"trash-reopened")==result,"Trash reopened stdout differs")
    else:
        _,_,restore,boundary=name.split("-")
        restore=restore=="true";boundary=int(boundary)
        points=("IntentPublished","Renamed","BeforeMetadataPublish","MetadataPublished")
        require(e["Restore"] is restore and type(e["Boundary"]) is int and e["Boundary"]==boundary,
                "Restart operation/boundary differs")
        x=marker(interrupt,"intentional_exit")
        require(x["pid"]==before["pid"] and x["restore"] is restore and
                type(x["boundary"]) is int and x["boundary"]==boundary and x["point"]==points[boundary],
                "Interrupt stdout does not match failpoint")
        require(marker(reopen,"reopened")==result,"Reopened stdout differs from persisted result")
        stdout_bound=True
    return dict(case=name,beforePid=before["pid"],afterPid=after["pid"],
                beforeExit=91,afterExit=0,stdoutBound=stdout_bound,
                scope="Separate service child processes, not application restart")


def verify(run,restart_only=False):
    run=pin.contained(run,pin.EVIDENCE);out=pin.contained(run/"owned",run)
    _,package,info=pin.load(run/"candidate.json");review=load(run/"review.json");manifest=load(package/"manifest.json")
    require(info.get("sourceKind") in (None,"clean-integrated") and "sourcePinSha256" not in info and review["head"]==info["head"] and review["buildLogSha256"]==manifest["buildLogSha256"],"Reviewed clean pin differs")
    reviewed.verify_receipt(review)
    s=load(out/"service-pin.json");r=load(out/"service-result.json");runner=load(run/"runner.json")
    require(s["sourceHead"]==r["sourceHead"]==info["head"] and s["manifestSha256"]==info["manifestSha256"] and s["historicalLibraryPinSha256"]==DONOR_SHA,"Service pin drift")
    events=[json.loads(l) for l in (run/"ui.jsonl").read_text(encoding="utf-8-sig").splitlines()]
    leases=[e for e in events if e.get("kind")=="runtime_lease"];supervisors=[e["data"] for e in events if e.get("kind")=="c18_supervisor"]
    require(len(leases)==1 and leases[0]["data"]["mode"]=="exclusive" and len(supervisors)==1 and supervisors[0]["pid"]==s["supervisorPid"] and supervisors[0]["sourceHead"]==info["head"],"Exclusive service supervisor evidence missing")
    require(not any(e.get("kind") in ("failure","c18_primary_failure") for e in events) and r["physicalInput"] is False and r["capture"] is False,"Service run failed or unsafe")
    files=inventory(package,manifest);runtime=out/"bin"
    require(all(pin.sha(pin.contained(runtime/rel,runtime))==digest for rel,digest in files.items()),"Service package copy drift")
    require(s["appSha256"]==r["appSha256"]==files[Path("Muninn.dll")] and s["harnessSha256"]==r["harnessSha256"]==pin.sha(runtime/"QuickClip.Tests.dll"),"Service binary identity differs")
    require(set(s["harnessSources"])=={"Program.cs","ServiceCases.cs","C18.csproj"} and s["build"]==load(out/"build.exit.json") and s["build"]["exit"]==s["build"]["expectedExit"]==0 and pin.sha(out/"build.log")==s["build"]["logSha256"],"Service build evidence differs")
    for name,digest in s["harnessSources"].items():
        require(digest==runner["sourceFiles"]["c18-harness/"+name]==pin.sha(pin.contained(out/"build"/name,out/"build")),"Harness source identity differs")
    ff=runtime/"ffmpeg/ffmpeg.exe";fp=runtime/"ffmpeg/ffprobe.exe"
    expected=[f"w9-restart-{b}-{n}" for b in ("false","true") for n in range(4)]+["montage","overlap"]
    matrix=r.get("matrixVersion",1)
    require(type(matrix) is int and matrix in (1,2),"Unknown service matrix")
    if matrix==2:expected.append("trash-v5")
    # W04+ runner source contains the v5 case; do not permit downgrade of that evidence.
    has_v5="private static async Task TrashInterrupt" in (out/"build/Program.cs").read_text(encoding="utf-8-sig")
    require(has_v5==(matrix==2),"Service matrix/source mismatch")
    require([x["case"] for x in r["cases"]]==expected,"Incomplete service case matrix")
    def exit_check(case,mode,event,expected):
        log=out/(case+"-"+mode+".log")
        require(load(log.with_suffix(".exit.json"))==event and event["exit"]==event["expectedExit"]==expected and pin.sha(log)==event["logSha256"],"Owned child exit/log mismatch")
    fixture_root=pin.contained(Path(s["fixtureRoot"]),pin.ROOT/"5. Data/Fixtures")
    require(fixture_root.parent==pin.ROOT/"5. Data/Fixtures" and re.fullmatch(r"c18-[0-9a-f]{32}",fixture_root.name) and r["fixtureRoot"]==str(fixture_root),"Invalid or mismatched service fixture root")
    results=[]
    for row in r["cases"]:
        name=row["case"];case=pin.contained(fixture_root/name,fixture_root)
        require(pin.sha(case/"result.json")==row["resultSha256"],"Result hash changed")
        if name.startswith("w9-restart"):
            _,_,restore,boundary=name.split("-");restore=restore=="true";boundary=int(boundary)
            require(pin.sha(case/"expected.json")==row["expectedSha256"],"Interrupted expected state hash changed")
            exit_check(name,"interrupt",row["before"],91);exit_check(name,"reopen",row["after"],0)
            process=restart_child_receipts(case,out,row)
            result=restart(case,restore,boundary)
            require(result["interruptedPid"]==row["before"]["pid"] and result["reopenedPid"]==row["after"]["pid"],"Process restart PID binding differs")
            result["processReceipt"]=process
        elif name=="trash-v5":
            require(pin.sha(case/"expected.json")==row["expectedSha256"],"Trash expected state hash changed")
            exit_check(name,"trash-interrupt",row["before"],91);exit_check(name,"trash-reopen",row["after"],0)
            process=restart_child_receipts(case,out,row)
            if restart_only:
                e=load(case/"expected.json");r=load(case/"result.json")
                video=item_path(e["Video"],case)
                require(item_path(r["video"],case)==video and r["payload"]==e["Payload"],"Retained Trash data differs")
                for item in e["Sounds"]:item_path(item,case)
                rows=db_rows(pin.contained(case/"library.sqlite3",case),case/"gallery")
                canon=lambda x:str(x).replace("-","").lower()
                require(len(rows)==1 and canon(rows[0][0])==canon(e["IndexId"])==canon(r["indexId"]) and
                        Path(rows[0][1])==video and rows[0][2]==0 and rows[0][3]==video.stat().st_size,
                        "Retained Trash index differs")
                result=dict(case=name,interruptedPid=e["Pid"],reopenedPid=r["pid"],indexId=e["IndexId"],
                            originalSha256=e["Video"]["Hash"],scope="Retained index/media identity only; no decode")
            else:result=trash_v5(case,ff,fp)
            require(result["interruptedPid"]==row["before"]["pid"] and result["reopenedPid"]==row["after"]["pid"],"Trash restart PID binding differs")
            result["processReceipt"]=process
        else:
            exit_check(name,name,row["run"],0)
            require(load(case/"result.json")["pid"]==row["run"]["pid"],"Service PID mismatch")
            if restart_only:
                if name=="montage":
                    saved=load(case/"result.json")
                    root=pin.contained(Path(saved["root"]),case);project=pin.contained(Path(saved["project"]),root)
                    for item in [*saved["originals"],*saved["members"],saved["music"],saved["badItem"]]:item_path(item,case)
                    order=[pin.contained(Path(p),project).name for p in saved["order"]]
                    require(order==load(project/"project.json")["clips"]==["blue.mp4","red.mp4","green.mp4"],"Retained montage order differs")
                    output=pin.contained(Path(saved["output"]),root)
                    require(pin.sha(output)==saved["outputHash"] and list((root/"Montages").glob("*.mp4"))==[output],"Retained montage output differs")
                    rows=db_rows(pin.contained(Path(saved["database"]),case),root)
                    matches=[x for x in rows if Path(x[1])==output]
                    require(len(matches)==1 and matches[0][2:]==(0,output.stat().st_size),"Retained montage index differs")
                    result=dict(case=name,outputHash=pin.sha(output),indexId=matches[0][0],order=order,
                                scope="Retained output/order/index, original hashes; no new montage execution or decode")
                else:result=dict(case=name,scope="Prior overlap media proof not repeated")
            else:result=montage(case,ff,fp) if name=="montage" else overlap(case,ff,fp)
        results.append(result)
    if restart_only:
        pairs=[x["processReceipt"] for x in results if "processReceipt" in x]
        return dict(sourceHead=info["head"],manifestSha256=info["manifestSha256"],
                    serviceResultSha256=pin.sha(out/"service-result.json"),results=results,
                    restartPairs=len(pairs),stdoutBoundPairs=sum(x["stdoutBound"] for x in pairs),
                    accepted=False,scope="Retained service-only process restart receipts and montage persistence; no new runtime, decode, or current candidate acceptance")
    return dict(sourceHead=info["head"],manifestSha256=info["manifestSha256"],serviceResultSha256=pin.sha(out/"service-result.json"),ownerIds=["C-18","C-11"]+(["C-14"] if matrix==2 else []),gates=["H5-06"],results=results,scope="Packaged service-only restart, actual ordered montage/index, positive overlap/targeted Undo and v5 Trash if matrix 2; no native overlay preview, physical, visual or owner acceptance")

if __name__=="__main__":
    p=argparse.ArgumentParser();g=p.add_mutually_exclusive_group(required=True);g.add_argument("--historical",action="store_true");g.add_argument("--run",type=Path);g.add_argument("--restart-receipts",type=Path);p.add_argument("--out",type=Path,required=True);a=p.parse_args()
    result=historical() if a.historical else verify(a.restart_receipts or a.run,restart_only=a.restart_receipts is not None)
    with pin.contained(a.out,pin.EVIDENCE,False).open("x",encoding="utf8") as f:json.dump(result,f,indent=2)
    print(json.dumps(result))
