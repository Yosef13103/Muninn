"""Post-exit, read-only oracle for permanent Library H5 journeys."""
import argparse,json,sqlite3
from pathlib import Path
import candidate_pin as pin
import verify_backend as backend

def require(ok,msg):
    if not ok:raise ValueError(msg)

def load(p):return json.loads(p.read_text(encoding="utf-8-sig"))
def verify_owned_restart(events):
    """Existing owned UIA launch/pipe/identity/graceful-exit records.
    Only actual runner observations are evidence; session recreation is not.
    """
    import datetime
    kinds=("runtime_lease","owned_pipe","owned_identity","owned_quit")
    sequence=[e for e in events if e.get("kind") in kinds]
    require([e["kind"] for e in sequence]==list(kinds)*2,
            "Restart requires first owned exit before second exclusive launch")
    a,b=[sequence[:4],sequence[4:]]
    first,second=a[2]["data"],b[2]["data"]
    stable=("Protocol","RunnerPid","RunnerStartTicks","RunnerPath","RunnerSha","RunnerDllSha",
            "Package","Head","ManifestSha","LauncherSha","Profile","Media","Database","Pipe","Evidence")
    require(all(k in first and k in second and first[k]==second[k] for k in stable),
            "Restart changed pinned runner/profile identity")
    require(first["Protocol"]==1 and type(first.get("StartTicks")) is int and
            type(second.get("StartTicks")) is int and type(first["RunnerStartTicks"]) is int and
            0<first["RunnerStartTicks"]<=first["StartTicks"]<second["StartTicks"],
            "Restart process creation identity differs")
    require(type(first.get("Pid")) is int and type(second.get("Pid")) is int and
            first["Pid"]>0 and second["Pid"]>0 and first["Pid"]!=second["Pid"],
            "Distinct owned app processes required")
    for rows,identity in ((a,first),(b,second)):
        lease,pipe,_,quit=[x["data"] for x in rows]
        require(lease["mode"]=="exclusive" and pipe["pid"]==pipe["serverPid"]==identity["Pid"] and
                pipe["pipe"]==identity["Pipe"] and quit["pid"]==identity["Pid"] and
                quit["graceful"] is True and quit["via"]=="verified profile-scoped pipe",
                "Restart lease/pipe/graceful exit differs")
    def ticks(row):
        try:t=datetime.datetime.fromisoformat(row["utc"])
        except (KeyError,ValueError,TypeError):raise ValueError("Invalid restart observation time")
        require(t.tzinfo is not None,"Restart observation time must have offset")
        d=t.astimezone(datetime.timezone.utc)-datetime.datetime(1,1,1,tzinfo=datetime.timezone.utc)
        return (d.days*86400+d.seconds)*10_000_000+d.microseconds*10
    clock=[ticks(x) for x in sequence]
    require(all(x<=y for x,y in zip(clock,clock[1:])) and
            clock[0]-10<=first["StartTicks"]<=clock[2]+10 and
            clock[3]-10<=second["StartTicks"] and clock[4]-10<=second["StartTicks"]<=clock[6]+10,
            "Restart creation/exit ordering differs")
    return dict(firstPid=first["Pid"],secondPid=second["Pid"],firstStartTicks=first["StartTicks"],
                secondStartTicks=second["StartTicks"],scope="Owned process transition, no product acceptance")


def envelope(run,launches):
    run=pin.contained(run,pin.EVIDENCE)
    _,package,info=pin.load(run/"candidate.json")
    require(info.get("sourceKind") in (None,"clean-integrated") and "sourcePinSha256" not in info,"Dirty or overlay application pin cannot qualify")
    review=load(run/"review.json")
    require(review["passed"]>=2188 and review["skipped"]==56 and pin.sha(pin.contained(Path(review["buildLog"]),pin.EVIDENCE))==review["buildLogSha256"],"Reviewed strict regression log differs")
    require(review["head"]==info["head"],"Reviewed application identity mismatch")
    manifest=load(package/"manifest.json")
    require(review["buildLogSha256"]==manifest["buildLogSha256"],"Reviewed log mismatch")
    raw=run/"ui.jsonl"
    events=[json.loads(x) for x in raw.read_text(encoding="utf-8-sig").splitlines()]
    def of(kind):return [e["data"] for e in events if e["kind"]==kind]
    def one(kind):
        rows=of(kind);require(len(rows)==1,"Missing/duplicate "+kind);return rows[0]
    p=one("package")
    require((p["sourceSha"],p["manifestSha"],p["launcherSha"])==(info["head"],info["manifestSha256"],info["launcherSha256"]),"Package identity drift")
    require(not any(of(k) for k in ("failure","primary_failure","library_phase_failure","metadata_first_failure","owned_cleanup")),"First failure retained; not a pass")
    leases=of("runtime_lease")
    require(len(leases)==launches and all(x["mode"]=="exclusive" for x in leases),"Exclusive runtime admission required")
    fixture=load(run/"owned/fixture.json")
    profile,media,settings,db=backend.profile_paths(fixture["Profile"])
    expected={f["path"]:f["sha256"] for f in manifest["fixtures"]}
    require(Path(fixture["Media"])==media and fixture["SeedHashes"]==expected,"Fixture mismatch")
    require(backend.sha(settings)==fixture["SettingsHash"],"Settings changed")
    backend.verify_seeds(media,expected)
    rows,_=backend.inspect_db(db,media)
    identities=of("owned_identity");pipes=of("owned_pipe")
    runner=load(run/"runner.json")
    require(len(identities)==len(pipes)==launches and len({x["Pid"] for x in identities})==launches,"Owned process identity missing or duplicate")
    for identity,pipe in zip(identities,pipes):
        require(identity["Head"]==info["head"] and identity["ManifestSha"]==info["manifestSha256"] and identity["LauncherSha"]==info["launcherSha256"] and Path(identity["Package"])==package and Path(identity["Profile"])==profile and Path(identity["Media"])==media and Path(identity["Database"])==db and Path(identity["Evidence"])==run/"owned" and identity["RunnerSha"]==runner["binarySha256"] and identity["RunnerDllSha"]==runner["dllSha256"] and identity["Pid"]==pipe["pid"]==pipe["serverPid"] and identity["Pipe"]==pipe["pipe"],"Owned identity mismatch")
    if launches==2:verify_owned_restart(events)
    return run,info,of,one,profile,media,db,expected,rows

def badge_rows(conn):
    return [dict(zip(("path","id","seen","revision","favorite"),x)) for x in conn.execute("SELECT path,id,new_seen,revision,favorite FROM clips WHERE availability=0 ORDER BY path")]
def named(rows,name):
    found=[r for r in rows if Path(r["path"]).name==name]
    require(len(found)==1,"Missing/duplicate fixture "+name);return found[0]

def verify(run):
    run,info,of,one,profile,media,db,expected,count=envelope(run,2)
    journey=one("library_journey")
    require(journey["physicalInput"] is False,"Physical input not authorized")
    events=[json.loads(x) for x in (run/"ui.jsonl").read_text(encoding="utf-8-sig").splitlines()]
    transition=verify_owned_restart(events)
    def pos(kind):
        hits=[i for i,e in enumerate(events) if e["kind"]==kind]
        require(len(hits)==1,"Missing/duplicate "+kind)
        return hits[0]
    quits_at=[i for i,e in enumerate(events) if e["kind"]=="owned_quit"]
    ids_at=[i for i,e in enumerate(events) if e["kind"]=="owned_identity"]
    if journey["id"]=="gallery.badge-cohorts":
        require(ids_at[0]<pos("badge_mark_all")<quits_at[0]<ids_at[1]<pos("badge_restart")<quits_at[1],
                "Badge observation not in actual process phase")
    elif journey["id"]=="gallery.metadata-restart":
        # Existing producer writes metadata_restart after both graceful exits.
        require(ids_at[0]<pos("metadata_reference")<quits_at[0]<ids_at[1]<quits_at[1]<pos("metadata_restart"),
                "Metadata observation not in actual process phase")
    quits=of("owned_quit")
    require(len(quits)==2 and all(q["graceful"] for q in quits) and [q["pid"] for q in quits]==[x["Pid"] for x in of("owned_identity")],"Both owned exits must be graceful")
    with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=4) as c:
        c.execute("PRAGMA query_only=ON")
        require(c.execute("PRAGMA foreign_key_check").fetchall()==[],"Foreign key failure")
        if journey["id"]=="gallery.badge-cohorts":
            initial=one("badge_initial")["initial"]["rows"]
            before=one("badge_before_deadline")
            elapsed=one("badge_elapsed")
            late=one("badge_late_arrival")["seconds"]
            require(len(initial)==8 and all(r["seen"]==0 for r in initial),"Initial unseen cohort incomplete")
            require(270<=before["seconds"]<300 and all(named(before["beforeDeadline"]["rows"],Path(r["path"]).name)["seen"]==0 for r in initial),"Premature acknowledgement")
            require(elapsed["seconds"]>=300 and 40<=late<elapsed["seconds"],"Real elapsed cohort deadline missing")
            deadline=elapsed["deadline"]["rows"]
            for original in initial:
                actual=named(deadline,Path(original["path"]).name)
                require(actual==dict(original,seen=1),"Initial cohort identity/revision changed")
            require(named(deadline,"wave7-badge-late.mp4")["seen"]==0,"Later cohort cleared early")
            toolbar=one("overlap_no_result")
            require(toolbar["passed"] is True and toolbar["queryBefore"]==toolbar["queryAfter"]=="fixture-a" and toolbar["before"]==toolbar["after"] and set(toolbar["before"])=={"ImportClip","FavoritesOnly","Sort","SelectMode","GallerySearch"} and all(toolbar["before"].values()),"No-match toolbar identity not proven")
            viewed=one("badge_viewed");require(viewed["seen"]==1 and viewed["duration"]>0,"Viewed clip readiness not proven")
            final=badge_rows(c);recorded=one("badge_mark_all")["after"]["rows"]
            for original in initial:require(named(final,Path(original["path"]).name)==dict(original,seen=1),"Initial metadata changed after Mark All/restart")
            require(one("badge_restart")["passed"] is True and final==recorded==one("badge_restart")["persisted"]["rows"] and len(final)==count==12,"Badge restart DB differs")
            require(all(r["seen"]==(0 if Path(r["path"]).name=="wave7-after-mark-all.mp4" else 1) for r in final),"Incorrect final acknowledgement state")
            for name in ("wave7-badge-late.mp4","wave7-mark-all-a.mp4","wave7-mark-all-b.mp4","wave7-after-mark-all.mp4"):
                require(backend.sha(pin.contained(media/name,media))==expected["fixture-a.mp4"],"Arrival bytes changed")
            result={"gates":["H5-04","H5-06","H5-07"],"elapsedSeconds":elapsed["seconds"],"lateObservedSeconds":late,"toolbarMs":toolbar["elapsedMs"],"rows":count}
        elif journey["id"]=="gallery.metadata-restart":
            before=one("metadata_before");saved=one("metadata_save");final=one("metadata_reference")
            require(one("metadata_cancel")["passed"] and one("metadata_invalid")["passed"] and one("metadata_invalid")["overlayRetained"],"Cancel/invalid proof absent")
            require(saved["title"]=="wave7 verified title" and saved["revision"]>before["revision"] and any(x[0]=="wave7-tag" for x in saved["tags"]) and [10000000,"wave7 marker"] in saved["bookmarks"],"Actual annotation proof incomplete")
            require(final==one("metadata_restart")["after"] and one("metadata_restart")["passed"],"Metadata restart evidence mismatch")
            keys=("id","file_id","created","modified","bytes","title","game","game_edited","revision","favorite")
            row=c.execute("SELECT id,file_id,created_ticks,modified_ticks,bytes,title,game,game_edited,revision,favorite FROM clips WHERE path=? AND availability=0",(str(media/"fixture-a.mp4"),)).fetchall()
            require(len(row)==1 and dict(zip(keys,row[0]))=={k:final[k] for k in keys},"Persisted metadata row differs")
            for k in ("id","file_id","created","modified","bytes","game","game_edited","favorite","folders"):
                require(before[k]==saved[k]==final[k],"Unrelated metadata changed: "+k)
            for k,sql in {
                "tags":"SELECT t.name,t.game_id FROM tags t JOIN clip_tags m ON m.tag_id=t.id WHERE m.clip_id=? ORDER BY t.name,t.game_id",
                "bookmarks":"SELECT offset_ticks,label FROM bookmarks WHERE clip_id=? ORDER BY offset_ticks,id",
                "references":"SELECT r.name FROM reference_collections r JOIN clip_reference_collections m ON m.collection_id=r.id WHERE m.clip_id=? ORDER BY r.name",
                "folders":"SELECT r.name,r.game_id FROM collections r JOIN clip_collections m ON m.collection_id=r.id WHERE m.clip_id=? ORDER BY r.name"}.items():
                require([list(x) for x in c.execute(sql,(final["id"],))]==final[k],"Persisted "+k+" differs")
            require(final["references"]==[["Wave7 reference"]] and saved["tags"]==final["tags"] and saved["bookmarks"]==final["bookmarks"],"Reference operation changed metadata")
            result={"gates":["H5-14"],"rows":count,"annotation":final}
        else:raise ValueError("Unknown Library journey")
    return dict(sourceHead=info["head"],manifestSha256=info["manifestSha256"],uiSha256=pin.sha(run/"ui.jsonl"),processRestart=transition,result=result,scope="Library semantic/persistence subchecks only; no H5 or owner-ID closure, physical or visual approval")

def main():
    p=argparse.ArgumentParser();p.add_argument("--run",type=Path,required=True);p.add_argument("--out",type=Path,required=True);a=p.parse_args()
    report=verify(a.run)
    with pin.contained(a.out,pin.EVIDENCE,False).open("x",encoding="utf8") as f:json.dump(report,f,indent=2)
    print(json.dumps(report))
if __name__=="__main__":main()
