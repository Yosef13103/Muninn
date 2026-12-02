"""Fail-closed independent H5-01/12 evidence oracle.
Requires an integrated Editor producer for moving-resize v1; historical paused
resize records intentionally cannot qualify. Only synthetic fixture decoder
frames, not desktop/window capture. No physical or monitor claims.
"""
import argparse,json,math,re,subprocess,hashlib,sqlite3
from contextlib import closing
from pathlib import Path
import candidate_pin as pin
import verify_backend as backend
from verify_library_h5 import envelope,require,load
from motion_media_oracle import source_pts,verify_frame_files,decoder_crop,retained_output,verify_retained_media,probe,geometry

MODES=("Watch","Quick Edit","Advanced")
def number(v):
    return type(v) in (int,float) and math.isfinite(v)
def rect(v):
    return isinstance(v,dict) and all(type(v.get(k)) is int for k in ("X","Y","Width","Height")) and v["Width"]>0 and v["Height"]>0
def diagnose_clock_bracket_failure(doc):
    """Describe the failed observation without granting any acceptance.

    The producer records completed frames only after its bracket assertion.
    Its outer samples can bound progress but cannot reconstruct the two inner
    time-pos reads or establish which predicate failed.
    """
    error=doc.get("error") or ""
    if doc.get("passed") is not False:
        return None
    mode=next((m for m in MODES if m+" moving screenshot clock bracket" in error),None)
    if mode is None:
        return None
    cases=[r for r in doc.get("records",[]) if r.get("stage")=="moving-resize-v1" and r.get("mode")==mode]
    if len(cases)!=1:
        return dict(mode=mode,accepted=False,classification="unresolved",reason="Missing or ambiguous failed sweep record")
    case=cases[0]
    samples=case.get("samples",[])
    frames=case.get("frames",[])
    if len(samples)<2 or not isinstance(frames,list):
        return dict(mode=mode,accepted=False,classification="unresolved",reason="Incomplete failed sweep samples")
    before,after=samples[-2:]
    step=after.get("step")
    if (type(step) is not int or before.get("step")!=step or
        any(f.get("step")==step for f in frames) or
        not all(number(s.get(k)) for s in (before,after) for k in ("ms","decoderTime")) or after["ms"]<=before["ms"]):
        return dict(mode=mode,accepted=False,classification="unresolved",reason="No unambiguous outer screenshot samples")
    stable=all(s.get("visible") is True and s.get("paused") is False and s.get("seeking") is False and s.get("reason")==0 and
        rect(s.get("actualRect")) and s.get("actualRect")==s.get("expectedRect") and
        all(s.get(k)==case.get(k) and type(case.get(k)) is int and case[k]>0 for k in ("decoderEntry","decoderInstance","hwnd"))
        for s in (before,after))
    return dict(mode=mode,step=step,accepted=False,classification="unresolved-clock-bracket",
                outerElapsedMs=after["ms"]-before["ms"],outerDecoderAdvanceSeconds=after["decoderTime"]-before["decoderTime"],
                outerStateStable=stable,completedFrameSteps=[f.get("step") for f in frames],
                innerBracketAvailable=False,reason="Inner screenshot time-pos reads not emitted for rejected frame; cannot distinguish screenshot overhead from clock discontinuity or establish visible flashing.")

def validate_motion(records):
    cases=[r for r in records if r.get("stage")=="moving-resize-v1"]
    if len(cases)!=3 or {r.get("mode") for r in cases}!=set(MODES):
        legacy=[r.get("mode") for r in records if r.get("stage")=="moving-resize"]
        if legacy:raise ValueError("Schema incompatible: legacy moving-resize records exist for "+", ".join(legacy)+"; per-step identities/actual rectangles and spread decoder frame records required; not a playback failure finding")
        raise ValueError("Missing moving-resize-v1 evidence in all three modes; paused or absent evidence cannot qualify")
    for r in cases:
        samples=r["samples"]
        require(len(samples)>=16,"Insufficient resize sample coverage")
        require(r["hideBefore"]==r["hideAfter"] and r["showBefore"]==r["showAfter"],"Unexpected HWND visibility transition")
        require(r["hideReasons"] and all(x==0 for x in r["hideReasons"]),"Missing or nonzero hide reasons")
        entry=r["decoderEntry"];hwnd=r["hwnd"];instance=r["decoderInstance"]
        require(type(entry) is int and entry>0 and type(hwnd) is int and hwnd>0 and type(instance) is int and instance>0,"Decoder entry/HWND identity missing")
        steps=set();positions=[];times=[];last_step=-1
        for s in samples:
            require(s["decoderEntry"]==entry and s["hwnd"]==hwnd and s["decoderInstance"]==instance,"Decoder/HWND replaced")
            require(s["visible"] is True and s["paused"] is False and s["seeking"] is False and s["reason"]==0,"Playback paused/seeking/hidden during resize")
            require(rect(s["expectedRect"]) and rect(s["actualRect"]) and s["actualRect"]==s["expectedRect"],"Actual HWND placement absent or differs")
            require(type(s["step"]) is int and 0<=s["step"]<16,"Invalid resize step")
            require(number(s["decoderTime"]) and number(s["ms"]) and s["decoderTime"]>=0,"Missing real decoder clock")
            require((s["outputW"],s["outputH"])==(1280,720),"Actual decoder geometry unavailable")
            require(r["audio"] is not None and r["audioFilter"] is not None and r["mute"] is not None and r["volume"] is not None and s["audio"]==r["audio"] and s["audioFilter"]==r["audioFilter"] and s["mute"]==r["mute"] and s["volume"]==r["volume"],"Audio state changed")
            require(s["step"]>=last_step and s["ms"]>=0,"Nonmonotonic step/time observations");last_step=s["step"]
            steps.add(s["step"]);positions.append(s["decoderTime"]);times.append(s["ms"])
        require(steps==set(range(16)) and len({(s["actualRect"]["Width"],s["actualRect"]["Height"]) for s in samples})>=4,"Resize steps or real geometry change missing")
        require(all(b>a for a,b in zip(times,times[1:])) and all(b>=a-.001 for a,b in zip(positions,positions[1:])),"Nonmonotonic observations")
        require(positions[-1]-positions[0]>=.5 and len(set(positions))>=8,"No sustained decoder movement across resizing")
        require(abs((positions[-1]-positions[0])-(times[-1]-times[0])/1000)<=.25,"Decoder advance inconsistent with measured wall time")
        require(all(b-a<=250 for a,b in zip(times,times[1:])),"Resize sampling gap exceeds 250ms")
        distinct=[times[i] for i,v in enumerate(positions) if i==0 or v>positions[i-1]+.001]
        require(all(b-a<=250 for a,b in zip(distinct,distinct[1:])) and times[-1]-distinct[-1]<=250,"Decoder progress stalled during resizing")
        frames=r["frames"]
        require(len(frames)>=3 and len({f["step"] for f in frames})>=3 and min(f["step"] for f in frames)<=2 and max(f["step"] for f in frames)>=13,"Decoded fixture frame evidence not spread through resize")
        for f in frames:
            require(f["decoderEntry"]==entry and f["hwnd"]==hwnd and f["decoderInstance"]==instance and number(f["decoderTime"]) and type(f["step"]) is int and 0<=f["step"]<16,"Decoded frame identity invalid")
            require(any(s["step"]==f["step"] and abs(s["decoderTime"]-f["decoderTime"])<=.15 for s in samples),"Decoded frame not bound to a resize observation")
    return cases

# This producer revision replaced the display-name assertion with an exact
# indexed identity route. Older pins must not acquire this evidence label.
IDENTITY_ROUTE_BASE="9479eb4c544c82875b4998f44d9905d0e1f467ba"
IDENTITY_ROUTE_CHECKS=(
    "Associate imported fixture with exact game identity",
    "Identity query returns exactly the associated fixture",
    "Actual Games-to-library navigation: ",
    "Exact game facet selected rather than text search",
    "Game discovery UI detached",
    "Full library restored after Games navigation",
)

def identity_route_required(head):
    # Verify revision ancestry, not optional runner metadata. A missing Git
    # object or other Git error is not evidence of an older producer.
    result=subprocess.run(["git","merge-base","--is-ancestor",IDENTITY_ROUTE_BASE,head],
                          cwd=Path(__file__).resolve().parent,capture_output=True)
    require(result.returncode in (0,1),"Cannot determine identity route producer revision")
    return result.returncode==0

def validate_identity_route(records):
    indices=[]
    for i,label in enumerate(IDENTITY_ROUTE_CHECKS):
        if i==2:
            matches=[(j,r) for j,r in enumerate(records) if isinstance(r.get("check"),str)
                     and r["check"].startswith(label)]
        else:
            matches=[(j,r) for j,r in enumerate(records) if r.get("check")==label]
        require(len(matches)==1 and matches[0][1].get("passed") is True,
                "Missing/duplicate/failed identity route check: "+label)
        if i==2:require(bool(matches[0][1]["check"][len(label):].strip()),"Empty Games navigation outcome")
        indices.append(matches[0][0])
    require(indices==sorted(indices),"Identity route checks out of order")
    return dict(checkCount=len(indices),recordIndices=indices,
                scope="Ordered producer assertions for real fixture association, exact indexed identity query, mounted navigation, detachment and reset; no independently emitted game/clip IDs or owner visual claim.")
def validate_splitters(records):
    """Actual arranged WPF splitter samples; not physical drag or track cadence."""
    rows=[r for r in records if r.get("stage")=="moving-resize" and r.get("mode")=="Advanced"]
    require(len(rows)==1,"Missing/duplicate Advanced splitter sweep")
    row=rows[0]
    for key in ("timelineRects","inspectorRects"):
        vals=row.get(key)
        require(isinstance(vals,list) and len(vals)==6 and all(number(v) and v>0 for v in vals)
                and len(set(vals))>=2,"Invalid Advanced splitter geometry: "+key)
    checks=[r for r in records if r.get("check")=="Advanced timeline drag retains lane height and ruler"]
    require(len(checks)==6 and all(r.get("passed") is True for r in checks),"Missing/failed timeline lane/ruler retention")
    require(row.get("hides")==0 and row.get("shows")==0 and row.get("restarts")==0,
            "Advanced resize/splitter sweep interrupted decoder")
    return dict(timelineHeights=row["timelineRects"],inspectorWidths=row["inspectorRects"],
                laneRulerChecks=6,scope="Scripted offscreen drag and sampled arranged geometry; no physical drag, scroll stability or track shake/monitor cadence claim.")
def validate_gallery_hover(records):
    """Reconcile producer-observed Gallery lifecycle; not a physical or pixel oracle.

    The owned producer hashes live ImageBrush bytes and reports the decoder clock.
    These records cannot establish actual pointer dwell or independent pixel identity.
    """
    rows=[r for r in records if "hover" in r]
    require(len(rows)==2 and {r["hover"] for r in rows}=={"fixture-a","Shared replay"},
            "Ordinary and shared Gallery hover records required")
    def checks(name,count=1):
        matches=[r for r in records if r.get("check")==name]
        require(len(matches)==count and all(r.get("passed") is True for r in matches),
                "Missing or failed Gallery lifecycle check: "+name)
    checks("Hover composited below actions, input-transparent",2)
    checks("Hover stopped and decoder drained",2)
    checks("Rapid hover cancellations drain before decoder acquisition")
    checks("Ordinary hover loops within initial five seconds")
    checks("Actual decoder hover position stays within five-second interval")
    loops=[r for r in records if "hoverLoopPositions" in r]
    require(len(loops)==1,"Missing or ambiguous ordinary hover clock")
    positions=loops[0]["hoverLoopPositions"]
    require(isinstance(positions,list) and len(positions)>=2 and
            all(number(p) and 0<=p<=5.15 for p in positions),
            "Invalid or out-of-range ordinary hover clock")
    maximum=max(positions)
    require(number(loops[0].get("maximum")) and loops[0]["maximum"]==maximum and
            maximum>=4.5 and any(a>4 and b<.5 for a,b in zip(positions,positions[1:])),
            "Ordinary hover never wrapped through the five-second interval")
    for row in rows:
        name=row["hover"]
        checks("Actual decoded hover frame: "+name)
        checks("Actual changing hover video: "+name)
        require(type(row.get("frames")) is int and row["frames"]>=3 and
                number(row.get("firstMs")) and row["firstMs"]>=0,
                "Invalid hover frame count or latency")
        # A loop can return to the initial pixels, so equality between first
        # and last is not by itself evidence of a frozen decoder.
        for key in ("firstFrame","lastFrame"):
            require(isinstance(row.get(key),str) and re.fullmatch(r"[0-9A-Fa-f]{64}",row[key]),
                    "Missing producer frame digest")
    return dict(ordinaryMaximum=maximum,clockSamples=len(positions),
                hover=[dict(title=r["hover"],frames=r["frames"],firstMs=r["firstMs"],
                            firstFrame=r["firstFrame"],lastFrame=r["lastFrame"]) for r in rows],
                rapidCancellation=True,scope="Producer-observed offscreen decoder/layer lifecycle; no physical hover, independent pixel comparison or quiet performance qualification.")

def decode(ff,path,filters=None,at=None):
    args=[str(ff),"-v","error","-nostdin","-threads","1"]
    if at is not None:args+=["-ss",str(at)]
    args+=["-i",str(path),"-map","0:v:0","-frames:v","1"]
    if filters:args+=["-vf",filters]
    args+=["-threads","1","-pix_fmt","bgr24","-f","rawvideo","-"]
    return subprocess.check_output(args,stderr=subprocess.PIPE,timeout=20)
def mae(a,b):
    require(len(a)==len(b) and len(a)>0,"Decoded pixel lengths differ")
    return sum(abs(x-y) for x,y in zip(a,b))/len(a)
def frame_path(folder,name):
    require(isinstance(name,str) and re.fullmatch(r"[A-Za-z0-9_-]+\.png",name),"Invalid synthetic decoder image name")
    return pin.contained(folder/name,folder)
def region_values(region):
    require(isinstance(region,dict) and all(type(region.get(k)) is int for k in ("X","Y","W","H")),"Missing crop coordinates")
    x,y,w,h=[region[k] for k in ("X","Y","W","H")]
    require(min(x,y)>=0 and min(w,h)>=2 and not any(v%2 for v in (x,y,w,h)),"Invalid crop coordinates")
    return x,y,w,h
def verify_fixture_persistence(records,db,media,expected,region):
    """Read the final owned database, not merely producer assertions.

    An imported fixture is not a recording, and post-exit disk readback is not
    a second application launch. The retained crop media has a separate pixel oracle.
    """
    def record(key):
        rows=[r[key] for r in records if key in r]
        require(len(rows)==1 and isinstance(rows[0],dict),"Missing/duplicate fixture job: "+key)
        return rows[0]
    def checked(name):
        rows=[r for r in records if r.get("check")==name]
        require(len(rows)==1 and rows[0].get("passed") is True,"Missing/failed fixture action: "+name)
    for name in ("Actual shared SQLite draft roundtrip","Actual shared export completed",
                 "Export indexed: nine clips","Actual import completed","Imported clip indexed",
                 "Imported native edit ready","Actual indexed annotation roundtrip",
                 "Live crop draft saved","Live crop SQLite readback matches output",
                 "Undo restored exact original bytes","Restored index and retained edited version"):
        checked(name)
    imported,job,undo,raw=(record(k) for k in ("imported","job","undone","raw"))
    require(imported.get("State")==4 and imported.get("Progress")==1 and job.get("State")=="completed"
            and job.get("Progress")==1 and undo.get("State")=="completed" and raw.get("State")==4,
            "Fixture job completion differs")
    original=pin.contained(Path(imported["Output"]),media)
    require(original.parent==media and re.fullmatch(r"native-import-[0-9a-f]{32}\.mp4",original.name)
            and Path(raw["Output"])==original and pin.sha(original)==expected["fixture-a.mp4"],
            "Restored import identity/bytes differ")
    name=job["Name"]
    require(isinstance(name,str) and Path(name).name==name and name.endswith(" (edited).mp4"),
            "Unexpected shared export name")
    output=pin.contained(media/name,media)
    require(output!=original and output.is_file() and output.stat().st_size>0,"Missing shared export")
    with closing(sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=4)) as conn:
        conn.execute("PRAGMA query_only=ON")
        require(conn.execute("PRAGMA quick_check").fetchall()==[("ok",)] and
                not conn.execute("PRAGMA foreign_key_check").fetchall(),"Fixture database integrity")
        def active(path):
            rows=conn.execute("SELECT id,file_id,created_ticks,modified_ticks,bytes,title,game,favorite,duration_ticks FROM clips WHERE path=? AND availability=0 AND hidden=0",(str(path),)).fetchall()
            require(len(rows)==1,"Fixture must have exactly one active indexed row: "+path.name)
            row=rows[0]
            require(row[0] and row[1] and row[2]>0 and row[3]>0 and row[4]==path.stat().st_size,
                    "Fixture indexed stamp/size differs")
            return row
        row=active(original);export=active(output)
        require(row[5:8]==("Qualification import","Qualification",1),"Restored metadata differs")
        tags=conn.execute("SELECT t.name FROM tags t JOIN clip_tags m ON t.id=m.tag_id WHERE m.clip_id=? ORDER BY t.name",(row[0],)).fetchall()
        marks=conn.execute("SELECT offset_ticks,label FROM bookmarks WHERE clip_id=? ORDER BY offset_ticks,label",(row[0],)).fetchall()
        require(tags==[("bulk-check",),("verified",)] and marks==[(1000000,"Check"),(3750000,"Bookmark")],
                "Restored tags/bookmarks differ")
        drafts=conn.execute("SELECT version,start,end,payload FROM edit_drafts WHERE file_id=? AND created_ticks=? AND modified_ticks=? AND bytes=?",row[1:5]).fetchall()
        require(len(drafts)==1 and drafts[0][:3]==(3,0,2),"Active restored v3 draft absent or differs")
        payload=drafts[0][3];draft=json.loads(payload);parts=draft["NativeParts"]
        require(draft["Start"]==0 and draft["End"]==2 and len(parts["Parts"])==1 and
                parts["SelectedId"]==parts["Parts"][0]["Id"] and
                parts["Parts"][0]["Range"]=={"Start":0,"End":2} and parts["Parts"][0]["Crop"]==region,
                "Active restored draft selection/crop differs")
        require(export[0]!=row[0] and export[1]!=row[1] and isinstance(export[8],int) and
                abs(export[8]-20000000)<=1000000,"Shared output indexed duration/identity differs")
    return dict(importedId=row[0],importedSha256=pin.sha(original),draftVersion=3,
                draftSha256=hashlib.sha256(payload.encode("utf-8")).hexdigest().upper(),
                crop=region,bookmarks=len(marks),tags=[x[0] for x in tags],exportId=export[0],
                exportSha256=pin.sha(output),exportBytes=export[4],indexedDurationSeconds=export[8]/10000000,
                scope="Protected imported-fixture post-exit database and bytes; not live recording or application restart.")

def verify(run):
    run,info,of,one,profile,media,db,expected,count=envelope(run,1)
    result=run/"owned/result.json"
    stamp=one("offscreen_pass")
    require(stamp["resultSha"]==pin.sha(result) and stamp["physicalInput"] is False and Path(stamp["profile"])==profile and Path(stamp["media"])==media,"Offscreen result identity mismatch")
    doc=load(result)
    require(doc["passed"] is True and not doc.get("error"),"Offscreen product qualification failed")
    records=doc["records"]
    require(not any(x.get("passed") is False or x.get("stage") in ("quick-crop-failure","advanced-crop-failure") for x in records),"First failure retained; no pass")
    cases=validate_motion(records)
    hover=validate_gallery_hover(records)
    _,package,_=pin.load(run/"candidate.json")
    manifest=load(package/"manifest.json")
    ff=pin.contained(package/"bin/ffmpeg/ffmpeg.exe",package)
    require(pin.sha(ff)==next(f["sha256"] for f in manifest["files"] if f["path"].replace("\\","/")=="ffmpeg/ffmpeg.exe"),"Pinned decoder drift")
    folder=pin.contained(profile/"local/native-qualification",profile)
    source=pin.contained(media/"fixture-a.mp4",media)
    require(pin.sha(source)==expected["fixture-a.mp4"],"Source hash drift")
    fp=pin.contained(package/"bin/ffmpeg/ffprobe.exe",package)
    require(pin.sha(fp)==next(f["sha256"] for f in manifest["files"] if f["path"].replace("\\","/")=="ffmpeg/ffprobe.exe"),"Pinned ffprobe drift")
    source_size,duration,pts=source_pts(fp,source)
    require(source_size==(1280,720),"Pinned source geometry differs")
    motion=[];seen_names=set();seen_hashes={}
    for r in cases:
        require(r["source"]=="fixture-a.mp4","Unrecognized moving fixture")
        require(all(0<=s["decoderTime"]<duration for s in r["samples"]),"Resize sample outside independently probed source duration")
        errors=verify_frame_files(ff,fp,source,folder,r,expected["fixture-a.mp4"],pts,duration,seen_names,seen_hashes)
        motion.append(dict(mode=r["mode"],sampleCount=len(r["samples"]),positionAdvance=r["samples"][-1]["decoderTime"]-r["samples"][0]["decoderTime"],frames=len(errors),maxFrameMae=max(errors)))
    crops=[]
    for name in ("quick-crop","advanced-crop"):
        matches=[x for x in records if x.get("stage")=="crop-pixels" and x.get("name")==name]
        require(len(matches)==1,"Missing crop decoder evidence "+name)
        r=matches[0];x,y,w,h=decoder_crop(r,source_size)
        image=frame_path(folder,name+".png")
        require(geometry(probe(fp,image))==(w,h),"Actual decoder crop PNG geometry differs")
        actual=decode(ff,image)
        ref=decode(ff,source,f"crop={w}:{h}:{x}:{y}")
        wrong=decode(ff,source,f"crop={w}:{h}:0:0")
        require(len(actual)==w*h*3,"Actual crop dimensions differ")
        error=mae(actual,ref);wrong_error=mae(actual,wrong)
        require(error<=12 and wrong_error>error+5,"Decoder crop pixels not source-coordinate correct")
        crops.append(dict(name=name,region=r["region"],mae=error,wrongOriginMae=wrong_error))
        if name=="advanced-crop":
            exported_image=frame_path(folder,"exported-crop.png")
            require(geometry(probe(fp,exported_image))==(w,h),"Exported PNG actual geometry differs")
            exported=decode(ff,exported_image)
            require(mae(exported,ref)<=12 and mae(exported,actual)<=12,"Exported crop differs from actual decoder/source")
    require(any(x.get("check")=="Live crop SQLite readback matches output" and x.get("passed") is True for x in records),"Crop draft readback absent")
    require(any(x.get("check")=="Undo restored exact original bytes" and x.get("passed") is True for x in records),"Undo restore evidence absent")
    edited,journal=retained_output(profile,media,records,expected["fixture-a.mp4"])
    retained=verify_retained_media(ff,fp,source,edited,(x,y,w,h),source_size)
    retained["journalSha256"]=pin.sha(journal)
    report=dict(galleryHover=hover,retainedMedia=retained,sourceHead=info["head"],manifestSha256=info["manifestSha256"],resultSha256=pin.sha(result),motion=motion,crops=crops,gates=["H5-01","H5-12"],scope="Offscreen sampled decoder motion, actual HWND placement and decoded fixture pixels only; retained edited media independently probed and decoded at three PTS; exported PNG also checked; no monitor cadence, physical splitter, DPI, modal/occlusion or live hardware approval")
    version=load(run/"runner.json").get("offscreenFixtureOracle")
    if version is not None:
        require(type(version) is int and version==1,"Unknown offscreen fixture oracle version")
        report["fixturePersistence"]=verify_fixture_persistence(records,db,media,expected,dict(X=x,Y=y,W=w,H=h))
    if identity_route_required(info["head"]):
        report["identityRoute"]=validate_identity_route(records)
    splitter_version=load(run/"runner.json").get("offscreenSplitterOracle")
    if splitter_version is not None:
        require(type(splitter_version) is int and splitter_version==1,"Unknown splitter oracle version")
        report["splitters"]=validate_splitters(records)
        report["gates"].append("H5-03")
    return report


def main():
    p=argparse.ArgumentParser();p.add_argument("--run",type=Path,required=True);p.add_argument("--out",type=Path,required=True);a=p.parse_args()
    report=verify(a.run)
    with pin.contained(a.out,pin.EVIDENCE,False).open("x",encoding="utf8") as f:json.dump(report,f,indent=2)
    print(json.dumps(report))
if __name__=="__main__":main()
