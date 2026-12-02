"""Independent read-only v3 draft, source-frame and mixed-audio oracle."""
import array, json, math, re, sqlite3, subprocess
from pathlib import Path
import candidate_pin as pin
import verify_backend as backend

def require(ok,msg):
    if not ok: raise ValueError(msg)

def verify_editor(package,manifest,media,db,seeds,details):
    require(details["source"]=="fixture-a.mp4" and details["sourceSha256"]==seeds["fixture-a.mp4"],"Wrong v3 source")
    require(details["scopeRestored"] is False and details["loopOff"] is True,"Scope proof absent")
    src=pin.contained(media/"fixture-a.mp4",media)
    ff=package/"bin/ffmpeg/ffmpeg.exe"; fp=ff.with_name("ffprobe.exe")
    for exe in (ff,fp):
        expected=next(x["sha256"] for x in manifest["files"] if x["path"].replace("\\","/")=="ffmpeg/"+exe.name)
        require(backend.sha(exe)==expected,"Decoder identity changed")
    def call(exe,*args):
        return subprocess.check_output([str(exe),*map(str,args)],timeout=25,stderr=subprocess.PIPE)
    def probe(path):
        return json.loads(call(fp,"-v","error","-show_format","-show_streams","-of","json",path))
    source=probe(src); v=next(s for s in source["streams"] if s["codec_type"]=="video")
    require((v["width"],v["height"])==(1280,720),"Unexpected controlled source dimensions")
    crops=[dict(X=0,Y=0,W=720,H=720),dict(X=876,Y=0,W=404,H=720)]
    ranges=[dict(Start=2,End=5),dict(Start=1,End=4)]
    with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=5) as conn:
        conn.execute("PRAGMA query_only=ON")
        cols={x[1] for x in conn.execute("PRAGMA table_info(clips)")}
        require({"file_id","created_ticks","modified_ticks","bytes"}<=cols,"Missing source identity columns")
        drafts=conn.execute("""SELECT d.version,d.start,d.end,d.payload FROM edit_drafts d JOIN clips c
          ON d.file_id=c.file_id AND d.created_ticks=c.created_ticks AND d.modified_ticks=c.modified_ticks AND d.bytes=c.bytes WHERE c.path=?""",(str(src),)).fetchall()
        require(len(drafts)==1,"Missing or ambiguous exact source draft")
        version,start,end,raw=drafts[0]; draft=json.loads(raw)
        require((version,start,end)==(3,1,5) and draft.get("Ranges") is None and draft.get("Crop") is None,"Incorrect v3 storage shape")
        parts=draft["NativeParts"]["Parts"]
        require(len(parts)==2 and [p["Range"] for p in parts]==ranges and [p["Crop"] for p in parts]==crops,"Draft changed order, crop or bounds")
        require(len({p["Id"] for p in parts})==2 and len({p["Color"] for p in parts})==2 and draft["NativeParts"]["SelectedId"]==parts[1]["Id"],"Part identity/selection mismatch")
        require(draft["Loop"] is False and len(draft["Tracks"])==2 and all(t["Include"] and t["Volume"]==1 for t in draft["Tracks"]),"Draft audio/loop mismatch")
        require(conn.execute("PRAGMA quick_check").fetchall()==[("ok",)],"Draft database corruption")
    def frame(path,t,filters=""):
        f=(filters+"," if filters else "")+"scale=64:64:flags=area,format=rgb24"
        raw=call(ff,"-v","error","-ss",str(t),"-i",path,"-map","0:v:0","-frames:v","1","-vf",f,"-f","rawvideo","-")
        require(len(raw)==64*64*3,"Decoded frame missing")
        return raw
    def distance(a,b):return sum(abs(x-y) for x,y in zip(a,b))/len(a)
    def pcm(path,t,track):
        raw=call(ff,"-v","error","-ss",str(t),"-i",path,"-map",f"0:a:{track}","-t","0.4","-ac","1","-ar","8000","-f","s16le","-")
        data=array.array("h",raw);require(len(data)>=3000,"Decoded audio missing");return data
    def rms(a):return math.sqrt(sum(x*x for x in a)/len(a))
    def spectrum(a):
        # No dependency on scipy/numpy. Windowed Goertzel bands identify both
        # independent fixture stems without requiring AAC phase alignment.
        n=min(len(a),3200); window=[a[i]*(.5-.5*math.cos(2*math.pi*i/(n-1))) for i in range(n)]
        out=[]
        for hz in range(100,2001,10):
            coeff=2*math.cos(2*math.pi*hz/8000); s=t=0.
            for x in window: s,t=x+coeff*s-t,s
            out.append(max(0,s*s+t*t-coeff*s*t))
        return out
    # Inspect source tones, then require each independent dominant frequency
    # in exported audio, with no silent/empty output.
    stems=[spectrum(pcm(src,2.25,i)) for i in (0,1)]
    peaks=[max(range(len(s)),key=s.__getitem__) for s in stems]
    require(abs(peaks[0]-peaks[1])>2,"Fixture tones not independently distinguishable")
    outputs=details["exports"]
    require(len(outputs)==4 and [(x["mode"],x["ordinal"]) for x in outputs]==[("separate",1),("separate",1),("combined",1),("combined",2)],"Wrong export sequence")
    seen=set(); result=[]
    for item in outputs:
        path=pin.contained(Path(item["path"]),media)
        require(path not in seen and path!=src and backend.sha(path)==item["sha256"],"Export path/hash mismatch");seen.add(path)
        separate=item["mode"]=="separate"
        if separate:
            m=re.search(r"edited part (0[12])",path.stem)
            require(m is not None,"Part ordinal missing from output name");indices=[int(m[1])-1]
        else:indices=[0,1]
        dimensions=(crops[indices[0]]["W"],720) if separate else (720,720)
        info=probe(path);video=next(s for s in info["streams"] if s["codec_type"]=="video")
        require((video["width"],video["height"])==dimensions,"Wrong output crop/canvas")
        require(abs(float(info["format"]["duration"])-3*len(indices))<.15,"Wrong repeated overlap duration")
        require(len([s for s in info["streams"] if s["codec_type"]=="audio"])==1,"Expected single compatible mix")
        _,ticks=backend.inspect_db(db,media,path)
        checks=[]
        for j,i in enumerate(indices):
            c=crops[i]; filters=f"crop={c['W']}:{c['H']}:{c['X']}:{c['Y']}"
            if not separate and i==1:filters+=",pad=720:720:158:0:black"
            for t in (.4,1.4,2.4):
                actual=frame(path,3*j+t); ref=frame(src,ranges[i]["Start"]+t,filters)
                mae=distance(actual,ref)
                # Compressed output need not be byte-identical. Compare both
                # expected and deliberately reversed temporal reference.
                wrong=frame(src,ranges[1-i]["Start"]+t,filters)
                wrong_mae=distance(actual,wrong)
                require(mae<15,"Decoded output does not match selected source crop")
                checks.append(dict(part=i+1,offset=t,mae=mae,wrongTimeMae=wrong_mae))
            pcmdata=pcm(path,3*j+.6,0);power=spectrum(pcmdata); maximum=max(power)
            require(rms(pcmdata)>100 and maximum>0,"Silent output")
            require(all(max(power[max(0,p-1):p+2])>=maximum*.015 for p in peaks),"Independent source stem missing from mix")
        # A still or nearly static source cannot prove chronological ordering.
        require(any(x["wrongTimeMae"]>x["mae"]+1 for x in checks),"No discriminating temporal source sample")
        result.append(dict(path=str(path),sha256=item["sha256"],mode=item["mode"],ordinal=item["ordinal"],parts=indices,dimensions=list(dimensions),seconds=float(info["format"]["duration"]),indexedTicks=ticks,frames=checks,sourceToneHz=[100+10*p for p in peaks]))
    require({x["parts"][0] for x in result if x["mode"]=="separate"}=={0,1},"Missing independent part")
    require(backend.sha(src)==seeds["fixture-a.mp4"],"Original changed")
    return dict(version=version,selectedId=draft["NativeParts"]["SelectedId"],parts=parts,outputs=result,scope="decoded RGB crop/order samples, two source tone peaks, SQLite exact source and output identities; no hardware or physical playback assertion")
