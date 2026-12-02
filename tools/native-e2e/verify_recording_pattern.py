"""Independent decoded synthetic-content oracle, never a capture admission grant."""
import argparse, hashlib, json, math, re, subprocess, wave
from fractions import Fraction
from pathlib import Path
import cv2
import numpy as np
import verify_backend as backend
import candidate_pin as pin

TONES=(440,880,1320)

def need(ok,message):
    if not ok:raise ValueError(message)

def patch(frame,x,y):
    h,w=frame.shape[:2];cx,cy=int(w*x),int(h*y)
    dx,dy=max(1,w//120),max(1,h//120)
    return frame[cy-dy:cy+dy+1,cx-dx:cx+dx+1].mean(axis=(0,1))

def phase(frame):
    for x,y,color in [(.11,.11,[0,0,255]),(.89,.11,[0,255,0]),(.11,.89,[255,0,0]),(.89,.89,[0,255,255])]:
        if np.linalg.norm(patch(frame,x,y)-color)>95:return None
    if patch(frame,.075,.5).mean()<170:return None
    return bits(frame,lambda bit:(.18+(bit%8)*.09,.365+(bit//8)*.30))

def bits(frame,position):
    value=0
    for bit in range(16):
        v=patch(frame,*position(bit)).mean()
        if 65<v<190:return None
        if v>=190:value|=1<<bit
    return value

def source_code(frame):
    return bits(frame,lambda bit:(.195+bit*.04,.82))

def tone(samples,hz):
    # Historical calibration output retained.
    samples=np.asarray(samples,dtype=np.float64)
    need(samples.size>=24000,"Audio shorter than half a second")
    result=audio_window(samples[:96000],48000,(hz,))
    return dict(expectedHz=hz,peakHz=result["peakHz"],rms=result["rms"],isolationDb=result["isolationDb"])

def audio_window(samples,rate,expected):
    samples=np.asarray(samples,dtype=np.float64)
    need(samples.size>=rate//4 and np.isfinite(samples).all(),"Short/nonfinite PCM window")
    rms=float(np.sqrt(np.mean(samples**2)));peak=float(np.max(np.abs(samples)))
    win=np.hanning(samples.size)
    mag=2*np.abs(np.fft.rfft((samples-samples.mean())*win))/win.sum()
    freq=np.fft.rfftfreq(samples.size,1/rate)
    amps={hz:float(mag[np.abs(freq-hz)<=3].max(initial=0)) for hz in TONES}
    present=[amps[hz] for hz in expected];absent=[amps[hz] for hz in TONES if hz not in expected]
    leakage=max(absent,default=0)
    if expected:
        need(min(present)>=.01,"Expected tone missing/too weak: "+str(amps))
        need(leakage<=.003 and leakage<=min(present)*.1,"Unexpected or muted tone leakage: "+str(amps))
        # Strong unexplained broad/off-tone energy is not a valid synthetic mix.
        allowed=np.zeros(freq.shape,dtype=bool)
        for hz in expected:allowed|=np.abs(freq-hz)<=5
        spectral_residual=float(np.sqrt(np.sum(mag[~allowed]**2)))
        spectral_expected=float(np.sqrt(np.sum(mag[allowed]**2)))
        need(spectral_residual<=.008+.15*spectral_expected,"Unexpected non-fixture audio energy")
    else:
        need(rms<=.002 and peak<=.01,"Expected silence contains audio")
    isolation=20*math.log10(max(min(present,default=0),1e-12)/max(leakage,1e-12))
    return dict(rms=rms,peak=peak,peakHz=float(freq[np.argmax(mag)]),
                amplitudes=amps,isolationDb=isolation)

def calibration(root):
    root=pin.contained(root,pin.EVIDENCE)
    for n in [0,1,17,257,65535]:
        f=cv2.imread(str(pin.contained(root/f"phase-{n}.png",root)))
        need(f is not None and phase(f)==n,"Pattern calibration "+str(n))
    rows=[]
    for hz in TONES:
        with wave.open(str(pin.contained(root/f"tone-{hz}.wav",root)),"rb") as w:
            need(w.getframerate()==48000 and w.getsampwidth()==2 and w.getnchannels()==1,"Unexpected calibration PCM")
            samples=np.frombuffer(w.readframes(w.getnframes()),dtype="<i2")/32768
        rows.append(tone(samples,hz))
    return dict(scope="offline source/calibration only; no recording or playback",passed=True,phases=5,tones=rows)

def media_path(file,root):
    root=Path(root);file=Path(file)
    need(root.is_absolute() and file.is_absolute() and ".." not in (*file.parts,*root.parts),"Absolute non-traversing media path required")
    # Only the contract's disposable capture media or an offline generated evidence root.
    fixture=pin.ROOT/"5. Data"/"Fixtures"
    offline=root.is_relative_to(pin.EVIDENCE) and root.name=="generated"
    live=(root.parent.parent==fixture and root.name=="media" and
          re.fullmatch(r"capture-[a-f0-9]{32}",root.parent.name))
    need(offline or live,"Not a disposable recording media root")
    root=pin.contained(root,pin.ROOT)
    file=pin.contained(file,root)
    need(file.is_file() and file.stat().st_nlink==1 and file.stat().st_size>0,"Missing/linked/empty media")
    return file

def probe_json(probe,args,file):
    return json.loads(subprocess.check_output([str(probe),"-v","error",*args,"-of","json",str(file)],timeout=40))

def validate_spec(spec):
    need(isinstance(spec,dict),"Explicit recording contract required")
    for key in ("width","height","fps","codec","minimum","maximum","sourceCode","startPhase","tracks"):
        need(key in spec,"Missing contract field: "+key)
    w,h,fps,low,high=map(spec.get,("width","height","fps","minimum","maximum"))
    need(type(w) is int and type(h) is int and 16<=w<=3840 and 16<=h<=2160,"Bounded dimensions required")
    need(type(fps) in (int,float) and 1<=fps<=120 and type(low) in (int,float) and
         type(high) in (int,float) and 1<=low<=high<=30,"Bounded timing required")
    need(spec["codec"] in ("h264","hevc","av1"),"Explicit supported video codec required")
    need(type(spec["sourceCode"]) is int and 1<=spec["sourceCode"]<=65535 and
         type(spec["startPhase"]) is int and 0<=spec["startPhase"]<=65535,"Expected source/phase marker required")
    tracks=spec["tracks"]
    need(isinstance(tracks,list) and len(tracks)<=17,"Bounded explicit audio stream contract required")
    labels=[]
    for track in tracks:
        need(isinstance(track,dict) and isinstance(track.get("title"),str) and len(track["title"])<=128,"Exact stream title required")
        labels.append(track["title"])
        n=track.get("channels");layout=track.get("layout")
        need(type(n) is int and (n,layout) in ((1,"mono"),(2,"stereo")),"Exact mono/stereo layout required")
        need(track.get("rate")==48000 and type(track.get("default")) is bool,"Exact sample rate/default disposition required")
        ch=track.get("tones")
        need(isinstance(ch,list) and len(ch)==n and all(isinstance(x,list) and
            all(type(t) is int and t in TONES for t in x) and len(set(x))==len(x) for x in ch),
            "Explicit per-channel expected tones/silence required")
    need(len(set(labels))==len(labels),"Ambiguous audio labels")

def packet_timing(probe,file,index,duration):
    packets=probe_json(probe,["-select_streams",str(index),"-show_packets","-show_entries",
        "packet=pts_time,duration_time"],file).get("packets",[])
    need(bool(packets),"Missing audio packet timing")
    times=[(float(p["pts_time"]),float(p["duration_time"])) for p in packets]
    need(all(math.isfinite(t) and math.isfinite(d) and d>0 for t,d in times),"Invalid audio packet timestamps")
    need(abs(times[0][0])<=.10 and abs(times[-1][0]+times[-1][1]-duration)<=.15,"Audio packet coverage differs")
    need(all(0<b[0]-a[0] and abs(b[0]-a[0]-a[1])<=.045 for a,b in zip(times,times[1:])),"Audio packet gap/overlap")
    return dict(firstPts=times[0][0],lastEnd=times[-1][0]+times[-1][1],packets=len(times))

def verify_video_packets(packets, pts, fps):
    """Check compressed presentation/decode order, not just decoded frame count."""
    need(len(packets)==len(pts) and len(pts)>1,"Video packet/frame count differs")
    presentation=[];decode=[];started=False
    for p in packets:
        t=float(p["pts_time"])
        need(math.isfinite(t),"Nonfinite video packet PTS")
        presentation.append(t)
        if "duration_time" in p and p["duration_time"]!="N/A":
            d=float(p["duration_time"])
            need(math.isfinite(d) and 0<d<=max(.12,2.5/fps),"Invalid video packet duration")
        if p.get("dts_time") not in (None,"N/A"):
            d=float(p["dts_time"]);need(math.isfinite(d),"Nonfinite video DTS")
            decode.append(d);started=True
        else:need(not started,"Missing interior video DTS")
    ordered=sorted(presentation)
    need(all(b>a for a,b in zip(ordered,ordered[1:])),"Duplicate video packet PTS")
    need(all(abs(a-b)<=.006 for a,b in zip(ordered,pts)),"Video packet/frame PTS mismatch")
    need(len(decode)>=len(packets)-3 and all(0<b-a<=max(.12,2.5/fps) for a,b in zip(decode,decode[1:])),
         "Video decode timestamp gap/reversal")
    return dict(packets=len(packets),dtsCount=len(decode),firstPts=ordered[0],lastPts=ordered[-1],
                reordered=presentation!=ordered)


def placeholder_geometry(frame):
    """Source-derived ObsGamePlaceholder layout; does not itself identify text."""
    h,w=frame.shape[:2]
    scale=min(w*.84/768,h*.45/256)
    tw,th=max(1,int(768*scale)),max(1,int(256*scale))
    x,y=(w-tw)//2,(h-th)//2
    # sample the panel interior near its left side, away from the title.
    bx=x+int(120*tw/768);by=y+int(128*th/256)
    interior=frame[max(0,by-2):by+3,max(0,bx-2):bx+3].mean(axis=(0,1))
    outside=np.concatenate((frame[:max(1,y),:].reshape(-1,3),frame[y+th:,:].reshape(-1,3)))
    need(np.linalg.norm(interior-[47,29,27])<=30 and float((outside.max(axis=1)<=25).mean())>=.98,
         "Missing minimized panel or nonblack surround")
    # Title alone distinguishes minimized from unavailable. Compare separately
    # from the common frame, border, and "Recording continues" subtitle.
    title=frame[y+int(93*th/256):y+int(139*th/256),x+int(90*tw/768):x+int(678*tw/768)]
    need(title.size>0 and title.max()>130,"Missing placeholder title")
    return title.astype(np.float32)


def load_obs_transition(spec,root,duration):
    row=spec.get("obsTransition")
    if row is None:return None
    need(isinstance(row,dict) and set(row)=={"minimizedAt","restoredAt","restoredPhase","minimizedRef","unavailableRef"},
         "Explicit OBS transition contract required")
    a,b=row["minimizedAt"],row["restoredAt"]
    need(type(a) in (int,float) and type(b) in (int,float) and math.isfinite(a) and math.isfinite(b)
         and .8<=a and a+.8<=b<=duration-.8,"Invalid OBS transition interval")
    need(type(row["restoredPhase"]) is int and 0<=row["restoredPhase"]<=65535,"Expected independent restored phase required")
    refs=[]
    for k in ("minimizedRef","unavailableRef"):
        r=row[k]
        need(isinstance(r,dict) and set(r)=={"path","sha256"},"Pinned reference required")
        path=media_path(Path(r["path"]),root)
        need(path.suffix.lower()==".png" and backend.sha(path)==r["sha256"],"Placeholder reference pin drift")
        frame=cv2.imread(str(path))
        need(frame is not None and frame.shape[:2]==(spec["height"],spec["width"]) and phase(frame) is None,
             "Wrong placeholder reference dimensions/content")
        refs.append(placeholder_geometry(frame))
    need(float(np.abs(refs[0]-refs[1]).mean())>=4,"Indistinguishable placeholder references")
    return dict(start=a,end=b,restoredPhase=row["restoredPhase"],references=refs)


def obs_minimized(frame,transition):
    title=placeholder_geometry(frame)
    expected,unavailable=transition["references"]
    distance=float(np.abs(title-expected).mean())
    other=float(np.abs(title-unavailable).mean())
    need(distance<=10 and distance+2<other,"Wrong minimized placeholder title (or unavailable state)")
    return distance


def phase_run(phases,expected_start,fps):
    need(len(phases)>1,"Missing moving source interval")
    need(abs((phases[0][1]-expected_start+32768)%65536-32768)<=2,"Wrong start or restored phase")
    changes=[(b[1]-a[1])%65536 for a,b in zip(phases,phases[1:])]
    need(all(x<=max(2,math.ceil((b[0]-a[0])*10)+1) for x,a,b in zip(changes,phases,phases[1:])),
         "Phase reversed or jumped")
    elapsed=sum(changes)/10
    span=phases[-1][0]-phases[0][0]
    need(len(set(v for _,v in phases))>=max(2,math.floor(span*7)),"Frozen/missing visual cadence")
    need(abs(elapsed-span)<=.25,"Visual phase timing mismatch")
    return elapsed


def analyze_track(ff,probe,file,stream,track,index,duration):
    tag=stream.get("tags",{})
    title=tag.get("title",tag.get("TITLE",""))
    need(title==track["title"] and stream.get("channels")==track["channels"] and
         stream.get("channel_layout")==track["layout"] and int(stream.get("sample_rate",0))==track["rate"] and
         stream.get("disposition",{}).get("default")==int(track["default"]),"Audio stream metadata differs: "+str(index))
    timing=packet_timing(probe,file,stream["index"],duration)
    raw=subprocess.check_output([str(ff),"-v","error","-i",str(file),"-map",f"0:a:{index}",
        "-f","f32le","-acodec","pcm_f32le","-"],timeout=40)
    channels=track["channels"];rate=track["rate"]
    need(len(raw)%(4*channels)==0,"Partial PCM sample")
    samples=np.frombuffer(raw,dtype="<f4").reshape(-1,channels)
    need(abs(len(samples)/rate-duration)<=.15,"Decoded PCM duration differs")
    need(len(samples)>=rate//2,"Insufficient PCM")
    # Whole track, no first-two-second shortcut or mono fold-down. Merge a tiny tail.
    starts=list(range(0,len(samples),rate//2))
    if len(starts)>1 and len(samples)-starts[-1]<rate//4:starts.pop()
    rows=[]
    for i,start in enumerate(starts):
        end=starts[i+1] if i+1<len(starts) else len(samples)
        for channel,expected in enumerate(track["tones"]):
            rows.append(dict(start=start/rate,end=end/rate,channel=channel,expected=expected,
                             **audio_window(samples[start:end,channel],rate,expected)))
    return dict(title=title,stream=index,channels=channels,layout=track["layout"],rate=rate,
                default=track["default"],samples=len(samples),timing=timing,windows=rows)

def verify_file(file,root,ff,probe,spec):
    validate_spec(spec);file=media_path(file,root)
    digest=backend.sha(file);stamp=file.stat()
    meta=probe_json(probe,["-show_streams","-show_format"],file)
    video=[s for s in meta["streams"] if s["codec_type"]=="video"]
    audio=[s for s in meta["streams"] if s["codec_type"]=="audio"]
    need(len(video)==1 and len(audio)==len(spec["tracks"]),"Wrong stream count")
    need(len(meta["streams"])==len(video)+len(audio),"Unexpected additional streams")
    v=video[0];duration=float(meta["format"]["duration"]);fps=float(Fraction(v["avg_frame_rate"]))
    need((v["width"],v["height"])==(spec["width"],spec["height"]) and v["codec_name"]==spec["codec"],"Wrong dimensions/codec")
    need(math.isfinite(fps) and abs(fps-spec["fps"])<=max(.5,spec["fps"]*.02),"Wrong average FPS")
    need(spec["minimum"]<=duration<=spec["maximum"],"Unexpected duration")
    pts=[float(x["best_effort_timestamp_time"]) for x in probe_json(probe,["-select_streams","v:0",
         "-show_frames","-show_entries","frame=best_effort_timestamp_time"],file).get("frames",[])]
    need(len(pts)>1 and all(math.isfinite(p) for p in pts),"Missing frame PTS")
    need(abs(pts[0])<=.15 and abs(pts[-1]+1/fps-duration)<=.2,"Video PTS coverage differs")
    need(all(0<b-a<=max(.12,2.5/fps) for a,b in zip(pts,pts[1:])),"Video PTS reversed or gap")
    packets=probe_json(probe,["-select_streams","v:0","-show_packets","-show_entries",
                             "packet=pts_time,dts_time,duration_time"],file).get("packets",[])
    timing=verify_video_packets(packets,pts,fps)
    transition=load_obs_transition(spec,root,duration)
    cap=cv2.VideoCapture(str(file));count=0;phases=[];before=[];after=[];minimized=[];edges=0
    # At most two frame times (up to 120 ms) at each acknowledged edge.
    edge=min(.12,max(.05,2/fps))

    try:
        while True:
            ok,frame=cap.read()
            if not ok:break
            need(count<len(pts),"Decoded frame count exceeds PTS")
            value=phase(frame)
            if value is not None:
                need(source_code(frame)==spec["sourceCode"],"Wrong or unreadable source marker")
                phases.append((pts[count],value))
            if transition:
                t=pts[count]-pts[0]
                start,end=transition["start"],transition["end"]
                if abs(t-start)<=edge or abs(t-end)<=edge:
                    # Even transition edges may only show the exact source or the
                    # expected minimized panel, never unknown/foreign content.
                    if value is None:obs_minimized(frame,transition)
                    edges+=1
                elif start<t<end:
                    need(value is None,"Marked gameplay leaked into settled minimized span")
                    minimized.append((pts[count],obs_minimized(frame,transition)))
                else:
                    need(value is not None,"Placeholder or unknown frame outside minimized span")
                    (before if t<start else after).append((pts[count],value))
            count+=1
            need(count<=(spec["maximum"]+2)*max(fps,1)*1.1,"Excess frame count")
    finally:cap.release()
    need(count==len(pts),"Decoded frame/PTS count differs")
    obs=None
    if transition:
        need(len(minimized)>=math.floor((transition["end"]-transition["start"]-2*edge)*fps)-1,
             "Minimized interval coverage differs")
        # Expected restoredPhase is the phase at acknowledged restore, not the
        # first frame after the tolerance window. Account for the measured PTS.
        need(before and after,"Missing pre/post restore source motion")
        start=transition["start"];end=transition["end"]
        expected=(transition["restoredPhase"]+round((after[0][0]-pts[0]-end)*10))%65536
        elapsed=phase_run(before,spec["startPhase"],fps)+phase_run(after,expected,fps)
        obs=dict(minimizedAt=start,restoredAt=end,settledFrames=len(minimized),edgeFrames=edges,
                 firstMinimizedPts=minimized[0][0],lastMinimizedPts=minimized[-1][0],
                 maxTitleMae=max(x[1] for x in minimized),beforeFrames=len(before),afterFrames=len(after))
    else:
        need(len(phases)/count>=.95,"Synthetic marker/frame coverage differs")
        need(abs((phases[0][1]-spec["startPhase"]+32768)%65536-32768)<=1,"Wrong start phase/trim interval")
        elapsed=phase_run(phases,spec["startPhase"],fps)
        need(len(set(v for _,v in phases))>=max(2,math.floor(duration*7)),"Frozen/missing visual cadence")
    need(abs(count/duration-fps)<=max(1,fps*.05),"Decoded frame count/FPS mismatch")
    tracks=[analyze_track(ff,probe,file,s,t,i,duration) for i,(s,t) in enumerate(zip(audio,spec["tracks"]))]
    file=media_path(file,root)
    now=file.stat()
    need(backend.sha(file)==digest and (now.st_dev,now.st_ino,now.st_size,now.st_mtime_ns)==
        (stamp.st_dev,stamp.st_ino,stamp.st_size,stamp.st_mtime_ns),"Input changed during verification")
    return dict(scope="decoded synthetic content only; no capture provenance",passed=True,sha256=digest,
                bytes=stamp.st_size,width=v["width"],height=v["height"],codec=v["codec_name"],fps=fps,duration=duration,
                decodedFrames=count,validMarkers=len(phases),phaseSeconds=elapsed,sourceCode=spec["sourceCode"],
                firstPhase=phases[0][1],lastPhase=phases[-1][1],phasePts=phases,tracks=tracks,videoPackets=timing,obsTransition=obs)

def verify_overlap(first,second,expected_offset):
    """Content overlap, not proof of recorder epoch/session. Caller must bind receipts."""
    need(first.get("obsTransition") is None and second.get("obsTransition") is None,
         "Use clean gameplay saves for replay overlap")
    need(first["sourceCode"]==second["sourceCode"],"Different source markers")
    need(type(expected_offset) in (int,float) and math.isfinite(expected_offset) and
         0<expected_offset<first["duration"]-.5,"Expected overlapping interval required")
    need(first["sha256"]!=second["sha256"],"Duplicate output bytes are not a second save")
    delta=(second["firstPhase"]-first["firstPhase"])%65536/10
    need(abs(delta-expected_offset)<=.2,"Wrong replay overlap offset")
    def first_pts(proof):
        values={}
        for pts,marker in proof["phasePts"]:
            values.setdefault(marker,pts-proof["phasePts"][0][0])
        return values
    a,b=first_pts(first),first_pts(second)
    common=set(a)&set(b)
    need(all(abs(a[k]-b[k]-expected_offset)<=.2 for k in common),"Overlap phase/PTS alignment differs")
    expected=min(first["duration"]-expected_offset,second["duration"])
    need(len(common)>=max(3,math.floor(expected*7)),"Insufficient matching overlap phases")
    return dict(offsetSeconds=delta,commonPhases=len(common),scope="Synthetic phase overlap only; recorder session provenance separate")

def verify_trim(original,export,trim_start,trim_duration):
    need(type(trim_start) in (int,float) and type(trim_duration) in (int,float) and
         math.isfinite(trim_start) and math.isfinite(trim_duration) and trim_start>=0 and
         trim_duration>=1 and trim_start+trim_duration<=original["duration"]+.15,
         "Invalid expected trim")
    need(original["sourceCode"]==export["sourceCode"] and original["sha256"]!=export["sha256"],
         "Trim source/derivative identity differs")
    need(abs(export["duration"]-trim_duration)<=.15,"Trim duration differs")
    first=(export["firstPhase"]-original["firstPhase"])%65536/10
    last=(export["lastPhase"]-original["firstPhase"])%65536/10
    need(abs(first-trim_start)<=.2 and abs(last-(trim_start+trim_duration))<=.25,
         "Trim selected interval differs")
    if trim_start>0 and trim_start<original["duration"]-.5:
        verify_overlap(original,export,trim_start)
    return dict(startSeconds=first,lastPhaseSeconds=last,duration=export["duration"],
                scope="Decoded trim interval; not production Editor provenance")
def decode_retained_video(file, root, ff, probe, *, sha, codec, width, height, fps, count):
    """Actual retained silent recording or derivative, not necessarily marked motion."""
    file=pin.contained(file,root)
    need(file.is_file() and file.stat().st_nlink==1 and backend.sha(file)==sha,"Retained media pin differs")
    before=file.stat()
    need(16<=width<=1920 and 16<=height<=1080 and 1<=fps<=120 and 1<=count<=300 and
         width*height*count<=120_000_000,"Bounded retained video decode required")
    meta=probe_json(probe,["-show_streams","-show_format"],file)
    need(len(meta["streams"])==1,"Expected exactly one silent video stream")
    v=meta["streams"][0]
    need(v["codec_type"]=="video" and v["codec_name"]==codec and
         (v["width"],v["height"])==(width,height) and abs(float(Fraction(v["avg_frame_rate"]))-fps)<=.05,
         "Retained video metadata differs")
    duration=float(meta["format"]["duration"])
    pts=[float(x["best_effort_timestamp_time"]) for x in probe_json(probe,["-select_streams","v:0",
        "-show_frames","-show_entries","frame=best_effort_timestamp_time"],file)["frames"]]
    need(len(pts)==count and abs(pts[0])<=.005 and abs(duration-count/fps)<=.006 and
         all(abs(t-i/fps)<=.006 for i,t in enumerate(pts)),"Retained frame cadence or interval differs")
    timing=verify_video_packets(probe_json(probe,["-select_streams","v:0","-show_packets","-show_entries",
          "packet=pts_time,dts_time,duration_time"],file)["packets"],pts,fps)
    raw=subprocess.check_output([str(ff),"-nostdin","-v","error","-xerror","-i",str(file),
         "-map","0:v:0","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=40)
    need(len(raw)==count*width*height*3,"Retained decoded byte count differs")
    frames=np.frombuffer(raw,dtype=np.uint8).reshape(count,height,width,3)
    now=file.stat()
    need(backend.sha(file)==sha and (before.st_dev,before.st_ino,before.st_size,before.st_mtime_ns)==
         (now.st_dev,now.st_ino,now.st_size,now.st_mtime_ns),"Retained media changed during decode")
    return frames,dict(sha256=sha,bytes=before.st_size,codec=codec,width=width,height=height,fps=fps,
         duration=duration,frames=count,audioStreams=0,videoPackets=timing,
         distinctDecodedFrames=len({hashlib.sha256(x.tobytes()).hexdigest() for x in frames}))


def compare_crop_interval(original, derivative, *, start, x, y, width, height, alternatives=True):
    """Every frame and tile compared to independently selected source pixels.
    Uniform input may not distinguish time/position. Report ambiguity, never
    turn a passing content match into proof of exact trim or crop coordinates.
    """
    need(original.ndim==derivative.ndim==4 and original.shape[-1]==derivative.shape[-1]==3 and
         derivative.shape[1:]==(height,width,3) and
         0<=start<=len(original)-len(derivative) and 0<=x<=original.shape[2]-width and
         0<=y<=original.shape[1]-height,"Invalid selected crop interval")
    def score(reference):
        diff=np.abs(reference.astype(np.int16)-derivative.astype(np.int16))
        frames=diff.mean(axis=(1,2,3))
        tiles=[float(diff[:,i:min(i+32,height),j:min(j+32,width)].mean(axis=(1,2,3)).max())
               for i in range(0,height,32) for j in range(0,width,32)]
        max_frame=float(frames.max());max_tile=max(tiles)
        return dict(mean=float(diff.mean()),maxFrameMae=max_frame,maxTileMae=max_tile,
                    compatible=max_frame<=8 and max_tile<=20)
    expected=original[start:start+len(derivative),y:y+height,x:x+width]
    result=score(expected)
    need(result["compatible"],"Decoded crop/trim pixels differ")
    controls={}
    if alternatives:
        for name,xx in (("leftCrop",0),("rightCrop",original.shape[2]-width)):
            if xx!=x:controls[name]=score(original[start:start+len(derivative),y:y+height,xx:xx+width])
        for name,offset in (("earlierTrim",0),("laterTrim",len(original)-len(derivative))):
            if offset!=start:controls[name]=score(original[offset:offset+len(derivative),y:y+height,x:x+width])
        controls["frozenRepeat"]=score(np.broadcast_to(expected[0],expected.shape))
        controls["fullFrameResize"]=score(np.stack([cv2.resize(f,(width,height),interpolation=cv2.INTER_AREA)
                                   for f in original[start:start+len(derivative)]]))
        controls["wrongColor"]=score(np.zeros_like(expected))
    return dict(expected=result,alternatives=controls,
                cropDistinguishable=bool(controls) and all(not controls[k]["compatible"] for k in ("leftCrop","rightCrop","fullFrameResize") if k in controls),
                trimDistinguishable=bool(controls) and all(not controls[k]["compatible"] for k in ("earlierTrim","laterTrim","frozenRepeat") if k in controls),
                tolerance=dict(maxFrameMae=8,maxTileMae=20),scope="Decoded content compatibility; alternatives test identifiability, not UI provenance")


def verify_owned_window_journey(directory, candidate, strict_log, expected_head):
    """Existing Main hardware + captured-clip UI evidence only. No capture launch.
    Never infer production activation/notification from an imported native file.
    """
    import sqlite3
    import reviewed_candidate
    directory=pin.contained(directory,pin.EVIDENCE)
    _,package,info=pin.load(candidate)
    reviewed=reviewed_candidate.verify_review(expected_head,info,package,strict_log)
    manifest=json.loads((package/"manifest.json").read_text(encoding="utf-8-sig"))
    def binary(name):
        rel="ffmpeg/"+name
        file=pin.contained(package/"bin"/rel,package)
        row=next(r for r in manifest["files"] if r["path"].replace(chr(92),"/")==rel)
        need(backend.sha(file)==row["sha256"],"Decoder pin differs")
        return file
    ff,probe=binary("ffmpeg.exe"),binary("ffprobe.exe")
    def read(rel):return json.loads(pin.contained(directory/rel,directory).read_text(encoding="utf-8-sig"))
    owner=read("owner-status.json");hw=read("owned-window-hardware/owned-window-result.json")
    edit=read("captured-editor-independent-result.json");ui=read("captured-editor-candidate.json")
    need(owner["sharedHead"]==hw["base"]==ui["appHead"]==expected_head and hw["exit"]==0 and
         hw["nativeMatchesCombined"] is True and owner["actualCapture"]["passed"] is True and
         owner["actualCapture"]["testHead"]==hw["head"] and owner["ui"]["runnerHead"]==ui["runnerHead"],
         "Hardware/editor candidate lineage differs")
    # Explicit reviewed test-only donor ancestry and changed paths, no inference
    # that the raw engine diagnostic is the normal Recorder.SaveClip.
    def git(*args):return subprocess.check_output(["git","-C",str(Path(__file__).resolve().parents[2]),*args],text=True).strip()
    need(git("merge-base",expected_head,hw["head"])==expected_head and
         git("diff","--name-only",expected_head,hw["head"])=="tests/QuickClip.Tests/CaptureEngineTests.cs",
         "Hardware diagnostic donor differs")
    need(git("merge-base",expected_head,ui["runnerHead"])==expected_head and
         set(git("diff","--name-only",expected_head,ui["runnerHead"]).splitlines())==
         {"tools/native-e2e/AcceptanceScenarios.cs","tools/native-e2e/CapturedClipProbe.cs","tools/native-e2e/SettingsAcceptance.cs"},
         "Editor test-only donor differs")
    native=next(r for r in manifest["files"] if r["path"]=="QuickClipCapture.dll")
    need(native["sha256"]==hw["nativeSha256"]==backend.sha(pin.contained(package/"bin/QuickClipCapture.dll",package)),
         "Native capture binary pin differs")
    source=pin.contained(Path(hw["media"]["file"]),directory/"owned-window-hardware/owned-window-media")
    need(source.name=="owned-window.mp4" and source.stat().st_size==hw["media"]["bytes"],"Hardware original differs")
    fixture=read("captured-editor/owned/fixture.json")
    profile,media,settings,db=backend.profile_paths(fixture["Profile"])
    need(Path(fixture["Media"])==media and backend.sha(settings)==fixture["SettingsHash"] and
         backend.verify_seeds(media,fixture["SeedHashes"])==8,"Disposable editor profile drift")
    log=pin.contained(directory/"captured-editor/ui.jsonl",directory)
    records=[json.loads(line) for line in log.read_text(encoding="utf-8-sig").splitlines()]
    def only(kind):
        matches=[r["data"] for r in records if r["kind"]==kind]
        need(len(matches)==1,"Expected one editor record: "+kind);return matches[0]
    identity=only("owned_identity");runner=read("captured-editor/runner.json")
    need(identity["Head"]==expected_head and identity["ManifestSha"]==info["manifestSha256"] and
         identity["RunnerSha"]==runner["binarySha256"] and identity["RunnerDllSha"]==runner["dllSha256"] and
         runner["head"]==ui["runnerHead"] and Path(identity["Profile"])==profile and
         Path(identity["Media"])==media and Path(identity["Database"])==db and
         only("runtime_lease")["mode"]=="exclusive" and only("owned_quit")["pid"]==identity["Pid"] and
         only("owned_quit")["graceful"] is True,"Owned editor runtime identity differs")
    need(only("suite_pass")["physicalInput"] is False and only("case_result")["id"]=="editor.captured-window" and
         only("case_result")["status"]=="passed","Captured editor case did not pass")
    expected=[("invoke","ModeWatch",None),("invoke","ModeAdvanced",None),("range","NativeTimeline",.7),
        ("set","RangeStart","0:00.300"),("set","RangeEnd","0:01.800"),("select","CropAspect:sq",None),
        ("select","CropPosition:center",None),("invoke","ExportClip",None)]
    pos=0
    for row in records:
        if pos==len(expected):break
        k,i,value=expected[pos];data=row["data"]
        if row["kind"]==k and data.get("id")==i and (value is None or data.get("value")==value):
            need(data.get("pid")==identity["Pid"],"Foreign UI action")
            pos+=1
    need(pos==len(expected),"Trim/crop/Watch action sequence missing")
    exported=only("captured_clip_export")
    copy=pin.contained(Path(exported["copy"]),media);output=pin.contained(Path(exported["output"]),media)
    need(copy.name=="native-e2e-real-capture.mp4" and not source.samefile(copy) and not copy.samefile(output) and
         exported["sourceSha256"]==hw["media"]["sha256"]==backend.sha(copy) and
         exported["outputSha256"]==edit["sha256"] and edit["decodeExit"]==0,"Captured media pin differs")
    a,original=decode_retained_video(source,source.parent,ff,probe,sha=hw["media"]["sha256"],
                                    codec="hevc",width=320,height=240,fps=30,count=67)
    b,derivative=decode_retained_video(output,media,ff,probe,sha=edit["sha256"],
                                    codec="h264",width=240,height=240,fps=30,count=45)
    crop=compare_crop_interval(a,b,start=9,x=40,y=0,width=240,height=240)
    need(backend.sha(copy)==original["sha256"] and backend.sha(source)==original["sha256"],
         "Original or Gallery copy changed")
    # Existing UI fixture uses a retained WAL database. Read-only query, exact
    # owned profile, no owner data. UI Clipm key is not SQLite clip ID.
    with sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3) as conn:
        conn.execute("PRAGMA query_only=ON")
        need(conn.execute("PRAGMA quick_check").fetchall()==[("ok",)],"Index integrity differs")
        roots=conn.execute("SELECT path FROM roots").fetchall()
        need(len(roots)==1 and Path(roots[0][0])==media,"Unexpected index root")
        rows=conn.execute("SELECT id,path,bytes,duration_ticks,availability,session_id,original_id FROM clips").fetchall()
    need(len(rows)==edit["indexRows"]==10 and all(Path(r[1]).is_relative_to(media) for r in rows),"Index inventory differs")
    indexed=[]
    for file,proof in ((copy,original),(output,derivative)):
        hits=[r for r in rows if Path(r[1])==file]
        need(len(hits)==1 and hits[0][2]==file.stat().st_size and hits[0][4]==0 and
             abs(hits[0][3]/10_000_000-proof["duration"])<=.02,"Exact retained index row differs")
        r=hits[0];need(re.fullmatch(r"[a-f0-9]{32}",r[0]),"Index ID differs")
        indexed.append(dict(id=r[0],path=str(file),bytes=r[2],durationTicks=r[3],sessionId=r[5],originalId=r[6]))
    need(indexed[0]["id"]!=indexed[1]["id"],"Original and derivative index identity reused")
    return dict(scope="Actual retained native WGC diagnostic and imported captured-clip UI edit; NOT production Save Clip or restart",
         candidate=reviewed,hardwareDonor=hw["head"],editorDonor=ui["runnerHead"],source=original,derivative=derivative,
         crop=crop,indexRows=indexed,settingsPreserved=True,seedHashes=8,productionActivation=False,
         notificationObserved=False,restartObserved=False)


def recording(a):
    backend.select_core(a.core);m=backend.manifest()
    def binary(name):
        path=pin.contained(backend.PACKAGE/"bin/ffmpeg"/name,backend.PACKAGE)
        row=next(x for x in m["files"] if x["path"].replace(chr(92),"/")=="ffmpeg/"+name)
        need(backend.sha(path)==row["sha256"],"Unpinned "+name);return path
    spec=json.loads(pin.contained(a.contract,pin.EVIDENCE).read_text(encoding="utf-8-sig"))
    return verify_file(a.input,a.media_root,binary("ffmpeg.exe"),binary("ffprobe.exe"),spec)

if __name__=="__main__":
    p=argparse.ArgumentParser();g=p.add_mutually_exclusive_group(required=True)
    g.add_argument("--calibration",type=Path);g.add_argument("--input",type=Path);g.add_argument("--owned-journey",type=Path)
    p.add_argument("--core",type=int,default=38);p.add_argument("--media-root",type=Path);p.add_argument("--contract",type=Path)
    p.add_argument("--candidate",type=Path);p.add_argument("--strict-log",type=Path);p.add_argument("--head")
    a=p.parse_args()
    try:
        if a.input:need(a.media_root is not None and a.contract is not None,"Explicit contained media root and stream/source contract required")
        if a.owned_journey:
            need(a.candidate and a.strict_log and a.head,"Exact reviewed candidate inputs required")
            result=verify_owned_window_journey(a.owned_journey,a.candidate,a.strict_log,a.head)
        else:result=calibration(a.calibration) if a.calibration else recording(a)
        print(json.dumps(result,indent=2))
    except Exception as ex:print(json.dumps(dict(passed=False,error=str(ex))));raise SystemExit(1)
