"""Read-only backend checks for Muninn native E2E. Never writes profile/media/SQLite."""
import argparse, hashlib, json, pathlib, re, sqlite3, subprocess, sys, time

import candidate_pin
ROOT=candidate_pin.ROOT
PROFILE_ROOT=ROOT/"5. Data/Fixtures"
PACKAGE=None
MANIFEST_SHA=None
def select_core(version):
    global PACKAGE,MANIFEST_SHA
    if version!=38: raise ValueError("Historical cores are not runnable with the contained runner")
    _,PACKAGE,pin=candidate_pin.load()
    MANIFEST_SHA=pin["manifestSha256"]
def require(condition,message):
    if not condition: raise RuntimeError(message)
def sha(path):
    with path.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest().upper()
def ordinary(path):
    require(not path.is_symlink() and not path.is_junction(),"Reparse path: "+str(path))
    return path
def profile_paths(profile):
    profile=pathlib.Path(profile).absolute()
    require(profile.parent==PROFILE_ROOT and re.fullmatch(r"native-core-preview-[a-f0-9]{32}",profile.name),"Invalid profile path")
    media=PROFILE_ROOT/"Media"/profile.name
    for path in (*PROFILE_ROOT.parents,PROFILE_ROOT,profile,media.parent,media,profile/"settings",profile/"local",profile/"local/library"):
        ordinary(path)
    require(ordinary(profile/"native-preview.marker").read_text()=="muninn-native-disposable-v1","Marker mismatch")
    settings=ordinary(profile/"settings/settings.json")
    data=json.loads(settings.read_text(encoding="utf-8-sig"))
    require(data["RecordingEnabled"] is False and data["CheckForUpdates"] is False and data.get("AdditionalClipSources",[])==[] and pathlib.Path(data["ClipsFolder"])==media,"Unsafe profile")
    db=ordinary(profile/"local/library/clips.sqlite3")
    require(db.is_file(),"No library database")
    return profile,media,settings,db
def manifest():
    path=PACKAGE/"manifest.json"
    require(sha(path)==MANIFEST_SHA,"Manifest mismatch")
    m=json.loads(path.read_text(encoding="utf-8-sig"))
    require(len(m["fixtures"])==8,"Seed count mismatch")
    return m
def verify_seeds(media,expected):
    for rel,digest in expected.items():
        f=(media/rel).absolute()
        require(f.is_relative_to(media),"Seed escapes root")
        for parent in f.parents:
            if parent==media:break
            ordinary(parent)
        require(ordinary(f).is_file() and sha(f)==digest,"Seed changed: "+rel)
    return len(expected)
def inspect_db(db,media,output=None):
    with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3) as conn:
        conn.execute("PRAGMA query_only=ON")
        require(conn.execute("PRAGMA quick_check").fetchall()==[("ok",)],"SQLite quick_check failed")
        roots=conn.execute("SELECT path FROM roots").fetchall()
        require(any(pathlib.Path(x[0])==media for x in roots),"Expected library root absent")
        rows=conn.execute("SELECT path,bytes,duration_ticks,availability FROM clips").fetchall()
        for path,size,duration,available in rows:
            require(pathlib.Path(path).is_relative_to(media),"Indexed path outside disposable media")
        if output:
            matching=[r for r in rows if pathlib.Path(r[0])==output]
            require(len(matching)==1,"Output is not indexed exactly once")
            row=matching[0]
            require(row[1]==output.stat().st_size and row[3]==0,"Indexed size/availability differs")
            return len(rows),row[2]
        return len(rows),None
def main():
    p=argparse.ArgumentParser()
    g=p.add_mutually_exclusive_group(required=True)
    g.add_argument("--baseline-profile")
    g.add_argument("--owned-result")
    p.add_argument("--core",type=int,choices=(10,11,13,15,16,17,18,19,20,21,22,24,25,26,29,30,31,32,33,36,37,38),default=38)
    p.add_argument("--watcher-probe")
    a=p.parse_args();select_core(a.core);m=manifest()
    if a.watcher_probe:
        import re
        require(a.owned_result is not None and a.core>=24 and re.fullmatch(r"native-e2e-watch-[0-9a-f]{32}",a.watcher_probe) is not None,"Invalid watcher probe")
    expected={f["path"]:f["sha256"] for f in m["fixtures"]}
    if a.baseline_profile:
        profile,media,settings,db=profile_paths(a.baseline_profile)
        count=verify_seeds(media,expected)
        rows,_=inspect_db(db,media)
        require(rows==8,"Expected initial eight indexed clips")
        return dict(mode="baseline",seedHashes=count,indexedRows=rows,sqliteQuickCheck="ok",settingsHash=sha(settings))
    result=pathlib.Path(a.owned_result).absolute()
    fixture=json.loads((result/"fixture.json").read_text(encoding="utf-8-sig"))
    profile,media,settings,db=profile_paths(fixture["Profile"])
    require(pathlib.Path(fixture["Media"])==media and fixture["SeedHashes"]==expected,"Fixture evidence mismatch")
    require(sha(settings)==fixture["SettingsHash"],"Settings changed")
    count=verify_seeds(media,expected)
    output=pathlib.Path((result/"export-path.txt").read_text(encoding="utf-8-sig").strip()).absolute()
    require(output.is_relative_to(media) and output.suffix.lower()==".mp4" and output.stem.endswith(" (edited)") and ordinary(output).is_file(),"Unexpected export path")
    probe_path=PACKAGE/"bin/ffmpeg/ffprobe.exe"
    expected_probe=next(x for x in m["files"] if x["path"].replace("\\","/")=="ffmpeg/ffprobe.exe")
    require(sha(probe_path)==expected_probe["sha256"],"ffprobe package changed")
    probe=json.loads(subprocess.check_output([str(probe_path),"-v","error","-show_format","-show_streams","-of","json",str(output)],timeout=20))
    duration=float(probe["format"]["duration"])
    require(abs(duration-4)<.15 and any(x["codec_type"]=="video" for x in probe["streams"]) and any(x["codec_type"]=="audio" for x in probe["streams"]),"Unexpected media output")
    rows,ticks=inspect_db(db,media,output)
    # Additional watcher probe intentionally creates, renames, then deletes one
    # disposable clip. Missing metadata is retained by the library index.
    # Do not relax the original nine-row export-only gate.
    if a.watcher_probe:
        extra=1 if a.core>=36 else 0
        require(rows==10+extra,"Unexpected indexed count after watcher + export + recovery probe")
        events=[json.loads(l) for l in (result.parent/"ui.jsonl").read_text(encoding="utf8").splitlines()]
        passed=[x for x in events if x.get("kind")=="pass" and x.get("data",{}).get("test")=="GalleryWatcher"]
        require(len(passed)==1 and passed[0]["data"]["searchPreserved"] and not passed[0]["data"]["manualRefresh"],"Missing watcher proof")
        with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3) as conn:
            indexed=conn.execute("SELECT path,availability FROM clips").fetchall()
        missing=[(path,availability) for path,availability in indexed if availability!=0]
        require(len(missing)==1 and missing[0][1]==1,"Expected exactly one Missing row")
        missing_path=pathlib.Path(missing[0][0]);require(missing_path.parent==media and missing_path.name==a.watcher_probe+"-b.mp4" and not missing_path.exists(),"Unexpected missing row")
        require(not (media/(a.watcher_probe+"-a.mp4")).exists(),"Old watcher probe survived")
        require(sum(availability==0 for _,availability in indexed)==9+extra,"Unexpected available clip count")
        if extra:
            restored=[x["data"] for x in events if x.get("kind")=="pass" and x.get("data",{}).get("test")=="TrashRestore"]
            require(len(restored)==1,"Missing independent recovery proof")
            name=restored[0]["name"]
            require(re.fullmatch(r"native-e2e-trash-[0-9a-f]{32}",name) is not None,"Invalid recovery probe")
            path=media/(name+".mp4")
            source_hash=expected["fixture-a.mp4"]
            require(ordinary(path).is_file() and sha(path)==source_hash==restored[0]["sha256"],"Restored media differs from original")
            require([(p,v) for p,v in indexed if pathlib.Path(p)==path]==[(str(path),0)],"Restored media missing or duplicate index record")
    else:require(rows==9,"Unexpected indexed count after export")
    require(ticks is not None and abs(ticks/10_000_000-duration)<.2,"Indexed duration mismatch")
    # This runs AFTER the UI runner exits and cleans up its owned preview.
    # Workflow success alone must never mask a dispatcher exception on Close.
    errors=profile/"local/quickclip-errors.log"
    if errors.exists():
        ordinary(errors)
        require(errors.stat().st_size==0,"Owned preview emitted application errors (including possible shutdown failure): "+str(errors))
    return dict(mode="owned-export",seedHashes=count,indexedRows=rows,sqliteQuickCheck="ok",settingsUnchanged=True,outputSha256=sha(output),duration=duration,bytes=output.stat().st_size)
if __name__=="__main__":
    try:print(json.dumps(main(),sort_keys=True));sys.exit(0)
    except Exception as e:print(json.dumps(dict(error=str(e))));sys.exit(1)
