"""Read-only requirement-level evidence, independently checking actual persisted fixture data."""
import argparse,json,sqlite3
from pathlib import Path
import candidate_pin as pin
import verify_backend as backend

CASES={
 "editor.v3-parts":("A-06","ordered-overlap-per-part-crop-and-export"),
 "shell.clips-search-scope":("G0-05","clips-only-search"),
 "recovery.trash-restore":("C-12","trash-workspace-inventory-cancel-restore"),
 "gallery.preset-geometry":("C-05","presets-stable-on-owned-window-resize"),
 "gallery.favorite-continuity":("C-08","favorite-in-place-filter-and-revisit"),
 "games.store-filter":("GM-05","store-filter-preserves-discovery-state"),
 "editor.gain-controls":("E-09","numeric-gain-roundtrip-mute-and-mode-continuity"),
}
def require(ok,msg):
    if not ok:raise ValueError(msg)
UPDATE_CASE="settings.session-mutations"
UPDATE_IDS={"Checkforupdatesautomatically","CheckForUpdatesNow"}
UPDATE_REASON="Protected preview: no update service access."
UPDATE_SCOPE="UIA read-only; no update action requested; not service-call telemetry"

def verify_update_preview(events, planned_ids, settings_hash, saved_preference):
    """Independent receipt check, not telemetry of the app's updater internals."""
    gates=[(i,e["data"]) for i,e in enumerate(events) if e["kind"]=="update_preview_gate"]
    if UPDATE_CASE not in planned_ids:
        require(not gates,"Unexpected protected update receipts")
        return None
    require(saved_preference is False,"Prepared preview automatic updates must remain off")
    starts=[i for i,e in enumerate(events) if e["kind"]=="case_start" and e["data"].get("id")==UPDATE_CASE]
    ends=[i for i,e in enumerate(events) if e["kind"]=="case_result" and e["data"].get("id")==UPDATE_CASE]
    require(len(starts)==len(ends)==1 and len(gates)==2 and starts[0]<gates[0][0]<gates[1][0]<ends[0],
            "Missing, duplicate or misordered protected update receipts")
    require(events[ends[0]]["data"].get("status")=="passed","Protected update scenario failed")
    for (_,record),phase in zip(gates,("before","after")):
        expected=dict(phase=phase,automaticDisabled=True,manualDisabled=True,preference=False,
                      observedPreference=False,reason=UPDATE_REASON,settingsHash=settings_hash,scope=UPDATE_SCOPE)
        require(record==expected and all(record[k] is expected[k] for k in
                ("automaticDisabled","manualDisabled","preference","observedPreference")),
                "Protected update receipt mismatch")
    require(not any(e["kind"] in ("invoke","toggle","select","set","range") and
                    e["data"].get("id") in UPDATE_IDS for e in events),
            "Protected update action requested")
    return dict(automaticDisabled=True,manualDisabled=True,preferenceUnchanged=True,
                updateActionRequested=False,settingsHash=settings_hash,scope=UPDATE_SCOPE)

def verify(run):
    run=pin.contained(run,pin.EVIDENCE)
    _,package,data=pin.load(run/"candidate.json")
    raw=run/"ui.jsonl"
    events=[json.loads(x) for x in raw.read_text(encoding="utf-8-sig").splitlines()]
    def of(kind):return [e["data"] for e in events if e["kind"]==kind]
    pack=of("package")
    require(len(pack)==1 and pack[0]["sourceSha"]==data["head"] and pack[0]["manifestSha"]==data["manifestSha256"] and pack[0]["launcherSha"]==data["launcherSha256"],"Package/log identity mismatch")
    plan=of("scenario_plan")
    require(len(plan)==1 and len(set(plan[0]["ids"]))==len(plan[0]["ids"]),"Ambiguous scenario plan")
    results=of("case_result")
    require(len(results)==len(plan[0]["ids"]) and {r["id"] for r in results}==set(plan[0]["ids"]) and all(r["status"]=="passed" for r in results),"Incomplete or failed scenario run")
    require(len(of("suite_pass"))==1 and len(of("owned_quit"))==1 and of("owned_quit")[0]["graceful"],"Owned run did not complete gracefully")
    fixture=json.loads((run/"owned/fixture.json").read_text(encoding="utf-8-sig"))
    profile,media,settings,db=backend.profile_paths(fixture["Profile"])
    require(Path(fixture["Media"])==media and of("suite_pass")[0]["profile"]==str(profile),"Fixture/log mismatch")
    manifest=json.loads((package/"manifest.json").read_text(encoding="utf-8-sig"))
    expected={f["path"]:f["sha256"] for f in manifest["fixtures"]}
    require(fixture["SeedHashes"]==expected,"Fixture manifest mismatch")
    require(backend.sha(settings)==fixture["SettingsHash"],"Preview settings changed")
    update_preview=verify_update_preview(events,plan[0]["ids"],fixture["SettingsHash"],
        json.loads(settings.read_text(encoding="utf-8-sig"))["CheckForUpdates"])
    backend.verify_seeds(media,expected)
    rows,_=backend.inspect_db(db,media)
    current=None; found=[]; seen=set()
    for event in events:
        kind=event["kind"];d=event["data"]
        if kind=="case_start":current=d["id"]
        elif kind=="case_result":current=None
        elif kind=="requirement_probe":
            require(current in CASES and (d["id"],d["check"])==CASES[current] and current not in seen,"Unknown/duplicate/misattributed requirement probe")
            seen.add(current)
            found.append(dict(case=current,**d))
    require(seen==set(plan[0]["ids"])&CASES.keys(),"Missing requirement probe")
    if "shell.clips-search-scope" in seen:
        ev=next(x["details"] for x in found if x["case"]=="shell.clips-search-scope")
        require(ev["workspaces"]==["Watch","Quick Edit","Advanced","Games","Settings","Jobs","Keys","Recently Deleted"] and ev["clipsFilter"] is True and ev["clipsRestored"] is True,"Incomplete search scope evidence")
    if "recovery.trash-restore" in seen:
        ev=next(x["details"] for x in found if x["case"]=="recovery.trash-restore")
        require(ev["file"].startswith("native-e2e-trash-") and Path(ev["file"]).name==ev["file"],"Invalid trash fixture")
        restored=pin.contained(media/ev["file"],media)
        require(backend.sha(restored)==ev["sha256"]==expected["fixture-a.mp4"] and all(ev[k] is True for k in ("inlineConfirmation","canceled","emptyAfterRestore")),"Trash restore proof mismatch")
        with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3) as conn:
            require(conn.execute("SELECT count(*) FROM clips WHERE path=? AND availability=0",(str(restored),)).fetchone()==(1,),"Restored clip not indexed")
    if "editor.v3-parts" in seen:
        from verify_editor_v3 import verify_editor
        ev=next(x for x in found if x["case"]=="editor.v3-parts")
        ev["mediaOracle"]=verify_editor(package,manifest,media,db,expected,ev["details"])
        if "disclosures" in ev["details"]:
            disclosures=of("editor_v3_disclosure")
            require([(x["mode"],x["ordinal"]) for x in disclosures]==[("separate",1),("combined",1),("combined",2)],"Incomplete output disclosure")
            require([x["estimate"] for x in disclosures]==ev["details"]["disclosures"],"Disclosure record mismatch")
            for x in disclosures:
                require("repeat overlaps" in x["label"].lower() and "0:06.000 kept" in x["estimate"] and "2 stems mixed to one track" in x["estimate"],"Missing repeated duration/audio disclosure")
                require(("2 files" if x["mode"]=="separate" else "1 file") in x["estimate"] and ("individual crop sizes" if x["mode"]=="separate" else "720 × 720") in x["estimate"],"Missing output count/canvas disclosure")
    favorite=None
    if "gallery.favorite-continuity" in seen:
        ev=next(x for x in found if x["case"]=="gallery.favorite-continuity")
        require(ev["details"]["source"]=="fixture-a.mp4" and ev["details"]["expectedFavorite"] is True,"Unexpected favorite fixture oracle")
        # Query persisted row after process exit. Never write SQLite, never
        # infer identity from UIA's session media token.
        with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3) as conn:
            conn.execute("PRAGMA query_only=ON")
            records=conn.execute("SELECT id,title,game,game_edited,favorite,revision,bytes FROM clips WHERE path=?",(str(media/"fixture-a.mp4"),)).fetchall()
        require(len(records)==1,"Favorite fixture not indexed exactly once")
        id,title,game,edited,fav,revision,size=records[0]
        require(title=="fixture-a" and game=="Desktop" and edited==0 and fav==1 and revision>=3 and size==(media/"fixture-a.mp4").stat().st_size,"Persisted favorite or metadata integrity mismatch")
        favorite=dict(id=id,title=title,game=game,gameEdited=edited,favorite=bool(fav),revision=revision,bytes=size)
    semantic=None
    if "agent.semantic-plan" in plan[0]["ids"]:
        source=pin.contained(run/"semantic-plan.json",run)
        steps=json.loads(source.read_text(encoding="utf-8-sig"))["steps"]
        admitted=of("semantic_plan");done=of("semantic_plan_pass");observed=of("semantic_step")
        require(len(admitted)==1 and admitted[0]==dict(sha256=pin.sha(source),steps=len(steps),physicalInput=False,screenshot=False),"Semantic plan admission mismatch")
        require(done==[dict(steps=len(steps))] and len(observed)==len(steps),"Incomplete semantic plan")
        require(all(o==dict(index=i,Op=s["op"],Id=s.get("id"),Label=s.get("label"),status="passed") for i,(o,s) in enumerate(zip(observed,steps))),"Step order or identity mismatch")
        geometry={s["label"]+".geometry.json" for s in steps if s["op"]=="geometry"}
        require({p.name for p in (run/"owned").glob("*.geometry.json")}==geometry,"Semantic geometry evidence mismatch")
        for name in geometry:
            g=json.loads(pin.contained(run/"owned"/name,run/"owned").read_text(encoding="utf8"))
            require(g["width"]>0 and g["height"]>0 and len(g["items"])>0 and g["source"].startswith("UIA3"),"Invalid geometry")
        semantic=dict(planSha256=pin.sha(source),steps=len(steps),geometry=sorted(geometry),physicalInput=False,screenshot=False)
    performance=None
    if any(case in ("performance.native-controlled","performance.native-retention") for case in plan[0]["ids"]):
        probes=of("performance_fixture")
        require(len(probes)==1 and probes[0]["added"]==128,"Invalid benchmark seed record")
        folder=pin.contained(media/"qa-perf",media)
        paths=[folder/f"qa-perf-{i:03}.mp4" for i in range(128)]
        require(set(folder.iterdir())==set(paths),"Unexpected benchmark fixture files")
        for path in paths:
            require(backend.sha(pin.contained(path,folder))==expected["Training Lab/Color calibration.mp4"],"Benchmark seed mutated")
        with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3) as conn:
            conn.execute("PRAGMA query_only=ON")
            indexed={Path(p) for p, in conn.execute("SELECT path FROM clips WHERE availability=0")}
        require(set(paths)<=indexed,"Benchmark clips not indexed")
        performance=dict(added=128,indexed=rows,sourceHash=expected["Training Lab/Color calibration.mp4"])
    return dict(sourceHead=data["head"],manifestSha256=data["manifestSha256"],uiSha256=pin.sha(raw),probes=found,
                persistedFavorite=favorite,performanceFixture=performance,semanticPlan=semantic,protectedUpdatePreview=update_preview,seedHashes=len(expected),settingsUnchanged=True,indexedRows=rows,sqliteQuickCheck="ok",
                scope="Semantic subchecks and post-exit database read; no whole-owner, physical, visual, hardware or release approval")

def main():
    p=argparse.ArgumentParser();p.add_argument("--run",type=Path,required=True);p.add_argument("--out",type=Path,required=True);a=p.parse_args()
    result=verify(a.run)
    out=pin.contained(a.out,pin.EVIDENCE,False)
    with out.open("x",encoding="utf8") as f:json.dump(result,f,indent=2)
    print(json.dumps({k:v for k,v in result.items() if k!="probes"}))
if __name__=="__main__":main()
