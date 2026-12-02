"""Independent fixture media checks. No product process, desktop or capture operations."""
import hashlib,json,math,re,subprocess
from pathlib import Path
import candidate_pin as pin
from verify_library_h5 import require,load

def number(v):return type(v) in (int,float) and math.isfinite(v)
def valid_sha(v):return isinstance(v,str) and re.fullmatch(r"[A-F0-9]{64}",v) is not None
def probe(fp,path,frames=False):
    args=[str(fp),"-v","error","-select_streams","v:0","-show_streams","-show_format"]
    if frames:args+=["-show_frames","-show_entries","frame=best_effort_timestamp_time,width,height:stream=width,height,start_time,duration:format=duration"]
    return json.loads(subprocess.check_output(args+["-of","json",str(path)],stderr=subprocess.PIPE,timeout=30))
def geometry(doc):
    streams=doc["streams"]
    require(len(streams)==1,"Expected exactly one selected video stream")
    w,h=streams[0]["width"],streams[0]["height"]
    require(type(w) is int and type(h) is int and w>0 and h>0,"Invalid probed dimensions")
    return w,h
def source_pts(fp,source):
    d=probe(fp,source,True);size=geometry(d);duration=float(d["format"]["duration"])
    frames=d["frames"];pts=[float(f["best_effort_timestamp_time"]) for f in frames]
    require(len(pts)>1 and all(number(t) and 0<=t<duration for t in pts) and all(b>a for a,b in zip(pts,pts[1:])),"Source PTS not finite, strictly ordered and in range")
    require(all((f["width"],f["height"])==size for f in frames),"Source frame geometry changes")
    return size,duration,pts
def validate_frame_records(case,source_sha,pts,duration):
    require(valid_sha(source_sha),"Invalid pinned source digest")
    frames=case.get("frames")
    require(isinstance(frames,list) and len(frames)>=3,"Missing spread decoder frame records")
    names=set();digests=set();matched=[];previous_ms=-1;previous_pts=-1;previous_step=-1
    for f in frames:
        require(isinstance(f,dict),"Malformed decoder frame record")
        step=f.get("step");ms=f.get("ms");t=f.get("decoderTime");p=f.get("decoderPts")
        name=f.get("file");digest=f.get("sha256")
        require(type(step) is int and 0<=step<16 and step>previous_step,"Frame steps must be distinct and ordered")
        require(number(ms) and ms>=0 and ms>previous_ms and number(t) and number(p) and 0<=t<duration and 0<=p<duration,"Missing, stale or out-of-range frame clock")
        require(abs(p-t)<=.05 and p>previous_pts,"Frame PTS stale or inconsistent with decoder time")
        require(isinstance(name,str) and re.fullmatch(r"[A-Za-z0-9_-]+\.png",name) and name.lower() not in names,"Missing or duplicate decoder frame path")
        require(valid_sha(digest) and digest not in digests,"Missing or duplicate decoder frame hash")
        require(f.get("sourceSha256")==source_sha,"Frame source hash differs from pinned fixture")
        require(type(f.get("width")) is int and type(f.get("height")) is int and (f["width"],f["height"])==(1280,720),"Claimed decoder frame geometry differs")
        require(all(f.get(k)==case[k] for k in ("decoderEntry","decoderInstance","hwnd")),"Frame identity mismatch")
        candidates=[i for i,v in enumerate(pts) if abs(v-p)<=.001]
        require(len(candidates)==1,"Frame PTS absent or ambiguous in independently probed source")
        require(any(s["step"]==step and abs(s["decoderTime"]-t)<=.15 and abs(s["ms"]-ms)<=150 for s in case["samples"]),"Frame time not bound to actual resize sample")
        names.add(name.lower());digests.add(digest);matched.append(candidates[0])
        previous_ms,previous_pts,previous_step=ms,p,step
    require(frames[0]["step"]<=2 and frames[-1]["step"]>=13,"Frame samples do not span resize")
    return matched

def decode_frame(ff,path,index=0,crop=None,scaled=False):
    filters=[f"select=eq(n\\,{index})"]
    if crop:
        x,y,w,h=crop;filters.append(f"crop={w}:{h}:{x}:{y}")
    if scaled:filters.append("scale=64:64:flags=area")
    args=[str(ff),"-v","error","-nostdin","-threads","1","-i",str(path),"-map","0:v:0","-vf",",".join(filters),"-frames:v","1","-threads","1","-pix_fmt","bgr24","-f","rawvideo","-"]
    data=subprocess.check_output(args,stderr=subprocess.PIPE,timeout=30)
    require(bool(data),"No decoded pixels")
    return data
def mae(a,b):
    require(len(a)==len(b) and len(a)>0,"Decoded pixel lengths differ")
    return sum(abs(x-y) for x,y in zip(a,b))/len(a)
def verify_frame_files(ff,fp,source,folder,case,source_sha,pts,duration,seen_names,seen_hashes):
    indices=validate_frame_records(case,source_sha,pts,duration)
    images=[];refs=[];errors=[]
    for f,i in zip(case["frames"],indices):
        path=pin.contained(folder/f["file"],folder)
        require(path.name.lower() not in seen_names,"Decoder frame filename reused across modes")
        # Same real source position can occur in another mode; duplicate byte hashes
        # within a mode are forbidden; cross-mode reuse at different PTS is forbidden.
        require(f["sha256"] not in seen_hashes or seen_hashes[f["sha256"]]==i,"Decoder frame hash reused at a different source PTS")
        require(pin.sha(path)==f["sha256"],"Decoder frame byte hash mismatch")
        require(geometry(probe(fp,path))==(1280,720),"Actual decoded PNG geometry differs")
        a=decode_frame(ff,path,scaled=True);b=decode_frame(ff,source,i,scaled=True)
        error=mae(a,b);require(error<=15,"Decoder frame differs from independently selected source PTS")
        seen_names.add(path.name.lower());seen_hashes[f["sha256"]]=i
        images.append(a);refs.append(b);errors.append(error)
    require(len({hashlib.sha256(a).hexdigest() for a in images})>=3,"Decoded fixture pixels are not changing")
    # Require temporal discrimination on at least the first/last spread frames;
    # nearby frames may be nearly identical, so don't claim all PTS are unique visually.
    for i,j in ((0,len(images)-1),(len(images)-1,0)):
        require(mae(images[i],refs[j])>errors[i]+.25,"Spread frames cannot discriminate stale temporal content")
    return errors

def decoder_crop(record,source_size):
    region=record.get("region");require(isinstance(region,dict) and all(type(region.get(k)) is int for k in ("X","Y","W","H")),"Missing crop coordinates")
    x,y,w,h=(region[k] for k in ("X","Y","W","H"))
    require(x>=0 and y>=0 and (x or y) and min(w,h)>=2 and not any(v%2 for v in (x,y,w,h)) and x+w<=source_size[0] and y+h<=source_size[1],"Invalid or nondiscriminating crop region")
    d=record.get("decoder",{})
    require(d.get("requested")==region and d.get("output")==f"({w}, {h})" and str(d.get("status","")).lower() in ("ready","ended") and d.get("pause")=="yes" and d.get("seeking")=="no","Actual decoder crop state differs")
    require(re.search(rf"crop={w}:{h}:{x}:{y}(?![0-9])",str(d.get("vf",""))) is not None,"Actual decoder crop filter differs")
    try:
        src=json.loads(d["source"]) if isinstance(d["source"],str) else d["source"]
        out=json.loads(d["outputParams"]) if isinstance(d["outputParams"],str) else d["outputParams"]
        pos=float(d["position"])
    except (KeyError,ValueError,TypeError) as ex:raise ValueError("Missing actual decoder geometry/time parameters") from ex
    require(number(pos) and abs(pos)<.04 and (src.get("w"),src.get("h"))==source_size,"Unexpected source geometry or crop position")
    # mpv hardware output can retain coded w/h while exposing cropped dw/dh and crop coordinates.
    require((out.get("crop-x"),out.get("crop-y"),out.get("crop-w"),out.get("crop-h"))==(x,y,w,h) and (out.get("dw"),out.get("dh"))==(w,h),"Actual decoder output region differs")
    return x,y,w,h

def retained_output(profile,media,records,source_sha):
    undo=[r for r in records if r.get("undone",{}).get("State")=="completed" and r.get("raw",{}).get("Output")]
    require(len(undo)==1,"Missing/ambiguous completed replacement undo")
    original=pin.contained(Path(undo[0]["raw"]["Output"]),media)
    require(pin.sha(original)==source_sha,"Restored original byte hash differs")
    folder=pin.contained(profile/"local/editor-replacements",profile)
    matches=[]
    for j in folder.glob("*.json"):
        j=pin.contained(j,folder);d=load(j)
        if Path(d.get("Original",""))==original and Path(d.get("Output",""))==original:matches.append((j,d))
    require(len(matches)==1,"Missing/ambiguous matching replacement journal")
    journal,d=matches[0];ident=d.get("Id","").replace("-","")
    require(re.fullmatch(r"[0-9a-f]{32}",ident) and journal.stem==ident,"Replacement receipt ID differs")
    for suffix in (".done",".undo",".restored-indexed"):
        require(pin.contained(folder/(ident+suffix),folder).is_file(),"Replacement completion marker absent: "+suffix)
    edited=pin.contained(media/(".muninn-edited-"+ident+".bak"),media)
    require(original.stat().st_size==d["Before"]["Bytes"] and edited.stat().st_size==d["After"]["Bytes"],"Replacement receipt byte sizes differ")
    require(pin.sha(edited)!=source_sha,"Retained edited bytes equal original")
    return edited,journal

def verify_retained_media(ff,fp,source,edited,crop,source_size,expected_duration=2.0):
    _,_,src_pts=source_pts(fp,source)
    size,duration,pts=source_pts(fp,edited)
    x,y,w,h=crop
    require(size==(w,h) and abs(duration-expected_duration)<=.12,"Retained edited media geometry or duration differs")
    require(len(pts)>=3 and abs(pts[0])<=.001,"Retained edited media lacks zero-based video PTS")
    errors=[]
    for i in (0,len(pts)//2,len(pts)-1):
        nearest=min(range(len(src_pts)),key=lambda j:abs(src_pts[j]-pts[i]))
        require(abs(src_pts[nearest]-pts[i])<=.04,"Retained edited PTS not aligned to source")
        actual=decode_frame(ff,edited,i);expected=decode_frame(ff,source,nearest,crop)
        require(len(actual)==w*h*3,"Retained media actual decoded frame size differs")
        e=mae(actual,expected);require(e<=12,"Retained media decoded pixels differ from source crop")
        errors.append(dict(pts=pts[i],sourcePts=src_pts[nearest],mae=e))
    return dict(sha256=pin.sha(edited),duration=duration,dimensions=list(size),videoFrames=len(pts),samples=errors)
