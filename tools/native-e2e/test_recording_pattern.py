"""Focused recording oracle checks; explicit generated-file exercise, no live capture."""
import argparse, copy, json, math, subprocess, unittest
from pathlib import Path
import numpy as np
import verify_recording_pattern as v
import candidate_pin as pin

class RecordingPatternContracts(unittest.TestCase):
    def test_mix_stem_silence_and_late_leak(self):
        t=np.arange(24000)/48000
        a=.15*np.sin(2*np.pi*440*t);b=.13*np.sin(2*np.pi*880*t)
        self.assertGreater(v.audio_window(a+b,48000,[440,880])["amplitudes"][880],.1)
        v.audio_window(a,48000,[440]);v.audio_window(np.zeros_like(a),48000,[])
        for samples,expected in ((a,[440,880]),(a+b,[440]),(a,[]),(.05*np.sin(2*np.pi*997*t),[]),
                                 (a+.09*np.sin(2*np.pi*997*t),[440])):
            with self.subTest(expected=expected),self.assertRaises(ValueError):
                v.audio_window(samples,48000,expected)

    def test_overlap_checks(self):
        def row(start,digest):
            return dict(sourceCode=1707,sha256=digest,duration=4,firstPhase=start,
                        phasePts=[(i/10,(start+i)%65536) for i in range(40)])
        a=row(65520,"A");b=row(4,"B")
        self.assertEqual(v.verify_overlap(a,b,2)["commonPhases"],20)
        for bad in ({**b,"sourceCode":3},{**b,"sha256":"A"},{**b,"firstPhase":8},
                    {**b,"phasePts":[(0,4)]}):
            with self.assertRaises(ValueError):v.verify_overlap(a,bad,2)

    def test_video_packets_reordered_and_negative(self):
        pts=[0,.033,.067,.1]
        rows=[dict(pts_time=str(pts[i]),dts_time=str(d),duration_time=".033")
              for i,d in ((0,-.067),(3,-.033),(1,0),(2,.033))]
        self.assertTrue(v.verify_video_packets(rows,pts,30)["reordered"])
        for mutation in ([*rows[:-1]], [*rows[:3],{**rows[3],"pts_time":".033"}],
                         [*rows[:3],{**rows[3],"pts_time":".25"}],
                         [*rows[:3],{**rows[3],"dts_time":"0"}],
                         [*rows[:3],{**rows[3],"dts_time":"N/A"}]):
            with self.subTest(mutation=mutation),self.assertRaises(ValueError):
                v.verify_video_packets(mutation,pts,30)


    def test_retained_crop_temporal_and_spatial_discrimination(self):
        # Inert arrays with asymmetric moving landmarks, not actual capture.
        x=np.arange(320)[None,:];y=np.arange(240)[:,None]
        frames=np.stack([np.stack((np.broadcast_to((x*3+i*29)%256,(240,320)),
                          np.broadcast_to((y*5+i*31)%256,(240,320)),(x+y+i*41)%256),axis=-1)
                         for i in range(12)]).astype(np.uint8)
        cropped=frames[3:9,:,40:280].copy()
        proof=v.compare_crop_interval(frames,cropped,start=3,x=40,y=0,width=240,height=240)
        self.assertTrue(proof["cropDistinguishable"]);self.assertTrue(proof["trimDistinguishable"])
        for bad in (frames[3:9,:,:240],frames[0:6,:,40:280],np.zeros_like(cropped)):
            with self.assertRaisesRegex(ValueError,"pixels differ"):
                v.compare_crop_interval(frames,bad,start=3,x=40,y=0,width=240,height=240)
        uniform=np.full_like(frames,128)
        result=v.compare_crop_interval(uniform,uniform[3:9,:,40:280],start=3,x=40,y=0,width=240,height=240)
        self.assertFalse(result["cropDistinguishable"]);self.assertFalse(result["trimDistinguishable"])


def track(title,tones,default=False,channels=2):
    return dict(title=title,channels=channels,layout="stereo" if channels==2 else "mono",
                rate=48000,default=default,tones=[list(tones) for _ in range(channels)])

def generated(root,calibration,candidate):
    root=pin.contained(root,pin.EVIDENCE,False)
    v.need(root.name=="generated" and not root.exists(),"Fresh generated evidence required")
    calibration=pin.contained(calibration,pin.EVIDENCE)
    _,package,info=pin.load(candidate)
    manifest=json.loads((package/"manifest.json").read_text(encoding="utf-8-sig"))
    def binary(name):
        p=pin.contained(package/"bin/ffmpeg"/name,package)
        v.need(pin.sha(p)==next(f["sha256"] for f in manifest["files"]
              if f["path"].replace(chr(92),"/")=="ffmpeg/"+name),"Pinned binary drift")
        return p
    ff,probe=binary("ffmpeg.exe"),binary("ffprobe.exe")
    root.mkdir()
    frames=[]
    for n in range(40):
        path=pin.contained(calibration/f"moving-{n:03}.png",calibration)
        image=v.cv2.imread(str(path))
        v.need(image is not None and v.phase(image)==n and v.source_code(image)==1707,"WPF source frame marker mismatch")
        frames.append(dict(path=str(path),sha256=pin.sha(path)))
    a="0.15*sin(2*PI*440*t)";b="0.13*sin(2*PI*880*t)"
    silence="0";mix=a+"+"+b
    std_tracks=[track("QuickClip Full Mix",[440,880],True),track("Game",[440]),
                track("Chat",[880]),track("Inactive",[])]
    std_expr=[(mix,mix),(a,a),(b,b),(silence,silence)]
    cases=[]
    def encode(name,start,seconds,expr,tracks,codec="h264",width=640,height=360,fps=30,wrong_label=False):
        path=root/(name+".mkv")
        args=[str(ff),"-nostdin","-v","error","-n","-framerate","10","-start_number",str(start),
              "-i",str(calibration/"moving-%03d.png")]
        for channels in expr:
            args+=["-f","lavfi","-i","aevalsrc="+ "|".join(channels)+f":s=48000:d={seconds}:c="+
                   ("stereo" if len(channels)==2 else "mono")]
        args+=["-map","0:v:0"]
        for i in range(len(expr)):args+=["-map",f"{i+1}:a:0"]
        args+=["-vf",f"scale={width}:{height},fps={fps}","-c:v","libx264" if codec=="h264" else "libx265",
               "-threads","2","-preset","ultrafast","-pix_fmt","yuv420p"]
        if codec=="hevc":args+=["-x265-params","pools=1:frame-threads=1:log-level=error"]
        if expr:args+=["-c:a","aac","-b:a","192k"]
        for i,t in enumerate(tracks):
            args+=["-metadata:s:a:"+str(i),"title="+("Wrong" if wrong_label and i==0 else t["title"]),
                   "-disposition:a:"+str(i),"default" if t["default"] else "0"]
        args+=["-t",str(seconds),str(path)]
        subprocess.run(args,check=True,timeout=60,capture_output=True)
        spec=dict(width=width,height=height,fps=fps,codec=codec,minimum=seconds-.15,maximum=seconds+.15,
                  sourceCode=1707,startPhase=start,tracks=tracks)
        return path,spec
    def check(name,path,spec,error=None):
        try:result=v.verify_file(path,root,ff,probe,spec)
        except ValueError as ex:
            if error is None or error not in str(ex):raise
            cases.append(dict(case=name,passed=True,rejected=True,expected=error,actual=str(ex),sha256=pin.sha(path)))
            return None
        v.need(error is None,"Negative media unexpectedly passed: "+name)
        cases.append(dict(case=name,passed=True,rejected=False,proof=result))
        return result
    p,s=encode("full-mix-stems",0,4,std_expr,std_tracks)
    full=check("full-mix-stems",p,s)
    p2,s2=encode("overlap-muted-export",10,3,[(a,a)],[track("QuickClip Full Mix",[440],True)],
                 codec="hevc",width=320,height=180,fps=60)
    trim=check("overlap-muted-export",p2,s2)
    overlap=v.verify_overlap(full,trim,1)
    # Real derived file from the first encoded original, not a second generation
    # of the same source frames. FFmpeg is an offline independent tool, not Editor.
    derived=root/"actual-offline-trim.mkv"
    subprocess.run([str(ff),"-nostdin","-v","error","-n","-ss","1","-i",str(p),
        "-map","0:v:0","-map","0:a:1","-vf","scale=320:180,fps=60","-c:v","libx265",
        "-threads","2","-preset","ultrafast","-x265-params","pools=1:frame-threads=1:log-level=error",
        "-pix_fmt","yuv420p","-c:a","aac","-metadata:s:a:0","title=QuickClip Full Mix",
        "-disposition:a:0","default","-t","2",str(derived)],check=True,timeout=60,capture_output=True)
    derived_spec={**s2,"minimum":1.85,"maximum":2.15}
    derived_proof=check("actual-offline-trim",derived,derived_spec)
    trim_proof=v.verify_trim(full,derived_proof,1,2)
    # Independent negative file constructions (not just altered expectations).
    p3,s3=encode("missing-mix-tone",0,4,[(a,a),*std_expr[1:]],std_tracks)
    check("missing-mix-tone",p3,s3,"Expected tone missing")
    p4,s4=encode("late-right-channel-leak",0,4,[std_expr[0],(a,a+"+if(gte(t\\,2)\\,"+b+"\\,0)"),*std_expr[2:]],std_tracks)
    check("late-right-channel-leak",p4,s4,"Unexpected or muted tone leakage")
    p5,s5=encode("inactive-off-tone",0,4,[*std_expr[:3],("0.05*sin(2*PI*997*t)","0")],std_tracks)
    check("inactive-off-tone",p5,s5,"Expected silence contains audio")
    p6,s6=encode("wrong-title",0,4,std_expr,std_tracks,wrong_label=True)
    check("wrong-title",p6,s6,"Audio stream metadata differs")
    check("wrong-source-code",p,{**s,"sourceCode":1708},"Wrong or unreadable source marker")
    check("equal-duration-wrong-trim",p2,{**s2,"startPhase":0},"Wrong start phase")
    p7,s7=encode("wrong-layout",0,4,[(a,)], [track("Game",[440],True,channels=1)])
    check("wrong-layout",p7,{**s7,"tracks":[track("Game",[440],True)]},"Audio stream metadata differs")
    p8,s8=encode("video-only",0,4,[],[])
    check("video-only",p8,s8)
    gap=root/"video-pts-gap.mkv"
    subprocess.run([str(ff),"-nostdin","-v","error","-n","-i",str(p8),"-map","0:v:0",
        "-vf",r"setpts=PTS+if(gte(N\,60)\,0.4/TB\,0)","-fps_mode","vfr",
        "-c:v","libx264","-threads","2","-preset","ultrafast",str(gap)],check=True,timeout=60,capture_output=True)
    # Use actual probed average rate for this isolated negative test so the
    # timestamp-gap oracle is reached; never derive live expected FPS this way.
    gap_meta=v.probe_json(probe,["-show_streams","-show_format"],gap)
    gap_duration=float(gap_meta["format"]["duration"])
    gap_fps=float(v.Fraction(gap_meta["streams"][0]["avg_frame_rate"]))
    check("video-pts-gap",gap,{**s8,"minimum":gap_duration-.1,"maximum":gap_duration+.1,"fps":gap_fps},"Video PTS reversed or gap")
    import os
    linked=root/"linked-alias.mkv"
    os.link(p8,linked)
    try:check("hardlinked-media",linked,s8,"Missing/linked/empty media")
    finally:linked.unlink() # only the owned alias, preserve original
    # Path guard: do not decode outside this exact evidence directory.
    try:v.verify_file(calibration/"moving-000.png",root,ff,probe,s)
    except ValueError as ex:cases.append(dict(case="out-of-root",passed=True,rejected=True,actual=str(ex)))
    else:raise AssertionError("Outside path accepted")
    return dict(scope="Actual generated encoded media from WPF offscreen source; NOT recorder/capture acceptance",
                candidateHead=info["head"],manifestSha256=info["manifestSha256"],ffmpegSha256=pin.sha(ff),
                ffprobeSha256=pin.sha(probe),sourceFrames=frames,overlap=overlap,trim=trim_proof,cases=cases)

def obs_generated(root,calibration,package,expected_head,manifest_sha,strict_receipt,strict_log):
    """Independently synthesized placeholder transition, never real OBS capture."""
    import sys
    sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"recording-qualification"))
    from capture_session_contract import verify_staged_obs_package
    reviewed=verify_staged_obs_package(package,expected_head,manifest_sha,strict_receipt,strict_log)
    root=pin.contained(root,pin.EVIDENCE,False)
    v.need(root.name=="generated" and not root.exists(),"Fresh generated evidence required")
    calibration=pin.contained(calibration,pin.EVIDENCE)
    ff=pin.contained(package/"bin/ffmpeg/ffmpeg.exe",package)
    probe=pin.contained(package/"bin/ffmpeg/ffprobe.exe",package)
    v.need(pin.sha(ff)==reviewed["ffmpegSha256"] and pin.sha(probe)==reviewed["ffprobeSha256"],
           "Decoder pins differ")
    root.mkdir()
    # Independent test artwork drawn from the original source coordinates;
    # neither frame is derived from the encoded test clip or live screen.
    # OpenCV lettering is deliberately synthetic; not actual OBS GDI output.
    def reference(label):
        canvas=np.zeros((256,768,3),np.uint8)
        v.cv2.rectangle(canvas,(85,54),(683,202),(112,73,70),-1)
        v.cv2.rectangle(canvas,(88,57),(680,199),(47,29,27),-1)
        v.cv2.rectangle(canvas,(346,78),(422,84),(255,150,144),-1)
        def text(line,y,size):
            font=v.cv2.FONT_HERSHEY_SIMPLEX
            (w,_),_=v.cv2.getTextSize(line,font,size,2)
            v.cv2.putText(canvas,line,((768-w)//2,y),font,size,(255,243,242),2,v.cv2.LINE_AA)
        text(label,125,.94);text("Recording continues",168,.65)
        frame=np.zeros((360,640,3),np.uint8)
        scale=min(640*.84/768,360*.45/256)
        w,h=int(768*scale),int(256*scale)
        x,y=(640-w)//2,(360-h)//2
        frame[y:y+h,x:x+w]=v.cv2.resize(canvas,(w,h),interpolation=v.cv2.INTER_AREA)
        return frame
    refs=[]
    for name,label in (("minimized-ref","Game is minimized"),("unavailable-ref","Game video temporarily unavailable")):
        path=root/(name+".png")
        image=reference(label)
        v.need(v.cv2.imwrite(str(path),image),"Reference write failed")
        refs.append(dict(path=str(path),sha256=pin.sha(path)))
    inputs=[]
    for n in range(40):
        p=pin.contained(calibration/f"moving-{n:03}.png",calibration)
        frame=v.cv2.imread(str(p))
        v.need(frame is not None and v.phase(frame)==n and v.source_code(frame)==1707,"Exact generated source marker missing")
        inputs.append(frame)
    ref_min=v.cv2.imread(refs[0]["path"]);ref_bad=v.cv2.imread(refs[1]["path"])
    spec=dict(width=640,height=360,fps=30,codec="h264",minimum=3.85,maximum=4.15,sourceCode=1707,startPhase=0,tracks=[],
              obsTransition=dict(minimizedAt=1.0,restoredAt=2.5,restoredPhase=25,
                                 minimizedRef=refs[0],unavailableRef=refs[1]))
    cases=[]
    def encode(name,frames):
        directory=root/name;directory.mkdir()
        for i,frame in enumerate(frames):
            v.need(v.cv2.imwrite(str(directory/f"frame-{i:03}.png"),frame),"Frame write failed")
        path=root/(name+".mkv")
        subprocess.run([str(ff),"-nostdin","-v","error","-n","-framerate","10","-i",str(directory/"frame-%03d.png"),
                        "-vf","fps=30","-c:v","libx264","-threads","2","-preset","fast","-bf","2",
                        "-pix_fmt","yuv420p",str(path)],check=True,timeout=60,capture_output=True)
        return path
    def check(name,path,expected,error=None):
        try:proof=v.verify_file(path,root,ff,probe,expected)
        except ValueError as ex:
            if error is None or error not in str(ex):raise
            cases.append(dict(case=name,rejected=True,actual=str(ex),sha256=pin.sha(path)))
            return None
        v.need(error is None,"Negative media unexpectedly passed: "+name)
        cases.append(dict(case=name,rejected=False,proof=proof))
        return proof
    good=[inputs[n] if n<10 or n>=25 else ref_min for n in range(40)]
    path=encode("obs-transition",good)
    check("obs-transition",path,spec)
    check("wrong-restore-phase",path,{**spec,"obsTransition":{**spec["obsTransition"],"restoredPhase":5}},"Wrong start or restored phase")
    check("wrong-target-marker",path,{**spec,"sourceCode":1708},"Wrong or unreadable source marker")
    check("wrong-reference-pin",path,{**spec,"obsTransition":{**spec["obsTransition"],
          "minimizedRef":{**refs[0],"sha256":"0"*64}}},"Placeholder reference pin drift")
    for name,frames,error in (
        ("black-placeholder",[inputs[n] if n<10 or n>=25 else np.zeros_like(ref_min) for n in range(40)],"Missing minimized panel"),
        ("unavailable-placeholder",[inputs[n] if n<10 or n>=25 else ref_bad for n in range(40)],"Wrong minimized placeholder title"),
        ("stale-gameplay",[inputs[n] if n<10 else inputs[9] if n<25 else inputs[n] for n in range(40)],"Marked gameplay leaked"),
        ("early-placeholder",[inputs[n] if n<7 or n>=25 else ref_min for n in range(40)],"outside minimized span"),
        ("frozen-restored",[inputs[n] if n<10 else ref_min if n<25 else inputs[25] for n in range(40)],"Frozen/missing visual cadence")):
        check(name,encode(name,frames),spec,error)
    # Real two saved-like encoded files share exactly the independently known
    # gameplay interval. Do not compare across the minimized span.
    clean1=encode("clean-first",inputs[:30]);clean2=encode("clean-second",inputs[10:40])
    clean_spec={k:v for k,v in spec.items() if k!="obsTransition"}
    clean_spec.update(minimum=2.85,maximum=3.15)
    first=check("clean-first",clean1,clean_spec)
    second=check("clean-second",clean2,{**clean_spec,"startPhase":10})
    overlap=v.verify_overlap(first,second,1.0)
    try:v.verify_overlap(first,second,.5)
    except ValueError as ex:cases.append(dict(case="wrong-overlap-offset",rejected=True,actual=str(ex)))
    else:raise ValueError("Wrong overlap accepted")
    # B-frame encode + real discontinuity; keep decoded PTS gap test isolated.
    gap=root/"packet-gap.mkv"
    subprocess.run([str(ff),"-nostdin","-v","error","-n","-i",str(clean1),"-map","0:v:0",
        "-vf",r"setpts=PTS+if(gte(N\,45)\,0.4/TB\,0)","-fps_mode","vfr","-c:v","libx264",
        "-threads","2","-preset","fast",str(gap)],check=True,timeout=60,capture_output=True)
    meta=v.probe_json(probe,["-show_streams","-show_format"],gap)
    d=float(meta["format"]["duration"])
    fps=float(v.Fraction(meta["streams"][0]["avg_frame_rate"]))
    check("packet-gap",gap,{**clean_spec,"minimum":d-.1,"maximum":d+.1,"fps":fps},"Video PTS reversed or gap")
    return dict(scope="Actual generated OBS-like placeholder/replay files; NOT actual OBS hook, recorder, or GDI artwork",
                reviewedPackage=reviewed,referencePins=refs,overlap=overlap,cases=cases)


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--generated",type=Path,required=True)
    parser.add_argument("--calibration",type=Path,required=True)
    parser.add_argument("--candidate",type=Path,required=True)
    parser.add_argument("--out",type=Path,required=True)
    parser.add_argument("--obs-head")
    parser.add_argument("--obs-manifest-sha")
    parser.add_argument("--obs-strict-receipt",type=Path)
    parser.add_argument("--obs-strict-log",type=Path)
    a=parser.parse_args()
    if any((a.obs_head,a.obs_manifest_sha,a.obs_strict_receipt,a.obs_strict_log)):
        v.need(all((a.obs_head,a.obs_manifest_sha,a.obs_strict_receipt,a.obs_strict_log)),"Exact staged OBS review inputs required")
        result=obs_generated(a.generated,a.calibration,a.candidate,a.obs_head,a.obs_manifest_sha,a.obs_strict_receipt,a.obs_strict_log)
    else:result=generated(a.generated,a.calibration,a.candidate)
    with pin.contained(a.out,pin.EVIDENCE,False).open("x",encoding="utf-8") as f:json.dump(result,f,indent=2)
    print(json.dumps(dict(cases=len(result["cases"]),passed=len(result["cases"]),
                          rejected=sum(x["rejected"] for x in result["cases"]),overlap=result["overlap"])))
