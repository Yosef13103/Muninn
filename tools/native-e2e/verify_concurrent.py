"""Independent post-exit oracle for concurrent isolation probes and paired evidence."""
import argparse,json,sqlite3,subprocess
from datetime import datetime
from pathlib import Path
import candidate_pin as pin
import verify_backend as backend
import verify_probes

def require(ok,msg):
    if not ok:raise ValueError(msg)
def read(p):return json.loads(p.read_text(encoding="utf-8-sig"))
def stamp(x):return datetime.fromisoformat(x.replace("Z","+00:00"))
def unique(events,kind):
    rows=[e for e in events if e["kind"]==kind]
    require(len(rows)==1,"Missing or ambiguous "+kind)
    return rows[0]
def verify(run):
    run=pin.contained(run,pin.EVIDENCE)
    proof=verify_probes.verify(run)
    _,package,meta=pin.load(run/"candidate.json")
    events=[json.loads(x) for x in (run/"ui.jsonl").read_text(encoding="utf-8-sig").splitlines()]
    ident=unique(events,"owned_identity");i=ident["data"]
    require(i["Head"]==meta["head"] and Path(i["Package"])==package and
            i["ManifestSha"]==meta["manifestSha256"] and i["LauncherSha"]==meta["launcherSha256"],"Owned identity/pin drift")
    require(i["Protocol"]==1 and i["Pid"]!=i["RunnerPid"],"Invalid identity")
    runner=read(run/"runner.json")
    require(i["RunnerSha"]==runner["binarySha256"] and i.get("RunnerDllSha")==runner["dllSha256"],"Runner binary evidence mismatch")
    lease=unique(events,"runtime_lease")["data"]
    require(lease["mode"]=="shared-semantic","Not a shared semantic run")
    ipc=unique(events,"owned_pipe")["data"]
    quit=unique(events,"owned_quit")
    require(ipc["pid"]==ipc["serverPid"]==quit["data"]["pid"]==i["Pid"] and ipc["pipe"]==i["Pipe"] and quit["data"]["graceful"],"Wrong pipe owner/quit")
    require(not any(e["kind"] in ("set","resize","modal","modal_action","failure","owned_cleanup","primary_failure") for e in events),"Non-semantic or failed action")
    actions=[e for e in events if e["kind"] in ("invoke","range","toggle","select")]
    require(actions and all(e["data"]["pid"]==i["Pid"] for e in actions),"Foreign or unbound UIA action")
    plan=unique(events,"scenario_plan")["data"]
    require(plan["mode"]=="focused" and plan["ids"] in (["concurrent.isolation-a"],["concurrent.isolation-b"]),"Wrong case")
    a=plan["ids"][0].endswith("-a");target="fixture-a" if a else "fixture-b";other="fixture-b" if a else "fixture-a";duration=4 if a else 3
    mutation=unique(events,"concurrent_mutation")
    require(mutation["data"]==dict(target=target,other=other,expectedFavorite=True,otherFavorite=False),"Wrong mutation")
    begin=unique(events,"concurrent_export_start");end=unique(events,"concurrent_export_end")
    require(begin["data"]==({"start":2,"end":6} if a else {"start":1,"end":4}),"Wrong trim")
    outcome=unique(events,"concurrent_outcome")
    require(outcome["data"]["target"]==target and outcome["data"]["other"]==other and abs(outcome["data"]["duration"]-duration)<.15,"Wrong isolation outcome")
    profile,media,settings,db=backend.profile_paths(i["Profile"])
    require(Path(i["Media"])==media and Path(i["Database"])==db and Path(i["Evidence"])==run/"owned","Wrong owned data/evidence root")
    output=pin.contained(Path((run/"owned/export-path.txt").read_text(encoding="utf-8-sig").strip()),media)
    require(output==Path(end["data"]["path"]) and output.name.endswith(" (edited).mp4") and backend.sha(output)==end["data"]["sha256"],"Wrong export")
    manifest=read(package/"manifest.json")
    ffprobe=pin.contained(package/"bin/ffmpeg/ffprobe.exe",package)
    expected=next(x for x in manifest["files"] if x["path"].replace("\\","/")=="ffmpeg/ffprobe.exe")
    require(backend.sha(ffprobe)==expected["sha256"],"ffprobe drift")
    probe=json.loads(subprocess.check_output([str(ffprobe),"-v","error","-show_format","-show_streams","-of","json",str(output)],timeout=20))
    actual=float(probe["format"]["duration"])
    require(abs(actual-duration)<.15 and {"video","audio"}<=set(s["codec_type"] for s in probe["streams"]),"Media verification failed")
    rows,ticks=backend.inspect_db(db,media,output)
    require(rows==9 and ticks is not None and abs(ticks/10_000_000-actual)<.2,"Export not indexed with expected duration")
    with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3) as conn:
        conn.execute("PRAGMA query_only=ON")
        roots=conn.execute("SELECT path FROM roots").fetchall()
        require(roots==[(str(media),)],"Unexpected library roots")
        clips=conn.execute("SELECT path,title,game,game_edited,favorite FROM clips").fetchall()
        favorites={Path(p).stem:(title,game,edited,fav) for p,title,game,edited,fav in clips if Path(p).name in ("fixture-a.mp4","fixture-b.mp4")}
        require(favorites=={target:(target,"Desktop",0,1),other:(other,"Desktop",0,0)},"Favorite or metadata crossed instances")
        # RangeExportDetails inherits every non-timeline field, including favorite.
        # Both exports use fixture-a; output inherits this instance's source state.
        require([fav for p,t,g,ed,fav in clips if Path(p)==output]==[1 if a else 0],"Export inherited wrong instance metadata")
        require(all(not fav for p,t,g,ed,fav in clips if Path(p).stem not in (target,other) and Path(p)!=output),"Unexpected favorite in DB")
    errors=profile/"local/quickclip-errors.log"
    if errors.exists():require(pin.contained(errors,profile).stat().st_size==0,"App errors including shutdown")
    # Distinct physical files, not hardlinked copies; NTFS stat supplies file IDs.
    files=[db,settings,output]+[pin.contained(media/f["path"],media) for f in manifest["fixtures"]]
    physical=[]
    for f in files:
        st=f.stat()
        require(st.st_ino and st.st_nlink==1,"Missing file ID or shared hardlink: "+str(f))
        physical.append([st.st_dev,st.st_ino])
    require(len(set(map(tuple,physical)))==len(physical),"Physical file identity collision")
    return dict(case=plan["ids"][0],sourceHead=meta["head"],identity=i,uiSha256=proof["uiSha256"],
                settingsUnchanged=proof["settingsUnchanged"],seedHashes=proof["seedHashes"],sqliteQuickCheck="ok",indexedRows=rows,
                favorites=favorites,exportPath=str(output),duration=actual,outputSha256=backend.sha(output),bytes=output.stat().st_size,
                fileIdentities=physical,actions=len(actions),registeredUtc=ident["utc"],mutationUtc=mutation["utc"],
                exportStartUtc=begin["utc"],exportEndUtc=end["utc"],outcomeUtc=outcome["utc"],quitUtc=quit["utc"],
                admittedPeers=[p for e in events if e["kind"]=="admission" for p in e["data"]["peers"]])
def pair(a,b):
    rows=sorted([verify(a),verify(b)],key=lambda x:x["case"])
    a,b=rows
    require([r["case"] for r in rows]==["concurrent.isolation-a","concurrent.isolation-b"],"Expected complementary scenarios")
    for k in ("Pid","RunnerPid","Package","Head","ManifestSha","LauncherSha","Profile","Media","Database","Pipe","Evidence"):
        require(a["identity"][k]!=b["identity"][k],"Peer identity collision: "+k)
    require(not set(map(tuple,a["fileIdentities"]))&set(map(tuple,b["fileIdentities"])),"Shared physical data files")
    require(a["outputSha256"]!=b["outputSha256"],"Expected independently different output")
    require(any(p["Pid"]==a["identity"]["Pid"] and p["Head"]==a["sourceHead"] and p["Profile"]==a["identity"]["Profile"] for p in b["admittedPeers"]) or
            any(p["Pid"]==b["identity"]["Pid"] and p["Head"]==b["sourceHead"] and p["Profile"]==b["identity"]["Profile"] for p in a["admittedPeers"]),"No verified live peer admission")
    overlap=(min(stamp(r["quitUtc"]) for r in rows)-max(stamp(r["registeredUtc"]) for r in rows)).total_seconds()
    require(overlap>0 and all(max(stamp(x["registeredUtc"]) for x in rows)<=stamp(r["mutationUtc"])<min(stamp(x["quitUtc"]) for x in rows) for r in rows),"Mutations did not occur during actual overlap")
    require(stamp(a["quitUtc"])<stamp(b["outcomeUtc"])<stamp(b["quitUtc"]),"No independent post-peer-shutdown outcome")
    export_overlap=max(0,(min(stamp(r["exportEndUtc"]) for r in rows)-max(stamp(r["exportStartUtc"]) for r in rows)).total_seconds())
    return dict(scope="Concurrent disposable semantic-only isolation, not performance or physical/capture qualification",
                overlapSeconds=overlap,exportWindowOverlapSeconds=export_overlap,independentShutdown=True,runs=rows)
def main():
    p=argparse.ArgumentParser();p.add_argument("--run",type=Path,action="append",required=True);p.add_argument("--out",type=Path,required=True);a=p.parse_args()
    require(len(a.run) in (1,2),"One run or complementary pair")
    result=verify(a.run[0]) if len(a.run)==1 else pair(*a.run)
    out=pin.contained(a.out,pin.EVIDENCE,False)
    with out.open("x",encoding="utf8") as f:json.dump(result,f,indent=2)
    print(json.dumps({k:v for k,v in result.items() if k not in ("runs","identity","fileIdentities","admittedPeers")}))
if __name__=="__main__":main()
