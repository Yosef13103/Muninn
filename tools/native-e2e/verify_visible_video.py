"""Fixture-specific, offline visible video verification from actual foreground capture.
Not a universal perceptual test, frame-step/timing assertion, or proof of all HWND behavior.
Uses existing cv2/numpy and the pinned package ffmpeg, never executes a selected media file."""
import argparse, hashlib, json, pathlib, subprocess, sys
import cv2
import numpy as np
import verify_backend as backend

def check(condition, message):
    if not condition: raise RuntimeError(message)

def source_frame(version):
    backend.select_core(version)
    m=backend.manifest()
    ff=backend.PACKAGE/"bin/ffmpeg/ffmpeg.exe"
    src=backend.PACKAGE/"fixtures/fixture-a.mp4"
    f=next(x for x in m["files"] if x["path"].replace("\\","/")=="ffmpeg/ffmpeg.exe")
    v=next(x for x in m["fixtures"] if x["path"]=="fixture-a.mp4")
    check(backend.sha(ff)==f["sha256"] and backend.sha(src)==v["sha256"],"Reference input hash mismatch")
    data=subprocess.check_output([str(ff),"-v","error","-ss","0.033333","-i",str(src),"-frames:v","1","-f","image2pipe","-vcodec","png","-"],timeout=20)
    frame=cv2.imdecode(np.frombuffer(data,np.uint8),cv2.IMREAD_COLOR)
    check(frame is not None and frame.shape==(720,1280,3) and frame.std()>40,"Unexpected fixture frame")
    return frame

def match(img,frame):
    # Core10/11 default 1440x900 screenshot, target is the large preview, not gallery/filmstrip thumbnail.
    check(img is not None and img.shape[:2]==(900,1440),"Unqualified capture dimensions")
    reduced=cv2.resize(img,None,fx=.25,fy=.25,interpolation=cv2.INTER_AREA)
    H,W=reduced.shape[:2]
    best=(-1,None)
    for w in range(int(W*.40), W-9,2):
        h=round(w*frame.shape[0]/frame.shape[1])
        if h>H:continue
        t=cv2.resize(frame,(w,h),interpolation=cv2.INTER_AREA)
        _,score,_,xy=cv2.minMaxLoc(cv2.matchTemplate(reduced,t,cv2.TM_CCOEFF_NORMED))
        if np.isfinite(score) and score>best[0]:best=(float(score),(*xy,w,h))
    score,box=best
    check(box is not None,"No template match candidate")
    x,y,w,h=box
    t=cv2.resize(frame,(w,h),interpolation=cv2.INTER_AREA)
    roi=reduced[y:y+h,x:x+w]
    mae=float(np.mean(np.abs(t.astype(np.float32)-roi.astype(np.float32))))
    # Conservative calibrated thresholds; black/occluded/missing preview should fail.
    return {"score":round(score,6),"meanAbsoluteChannelError":round(mae,3),
        "boundsApproxPixels":[x*4,y*4,w*4,h*4],
        "pass":score>=.96 and mae<=22 and y*4<450}

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--core",type=int,choices=(10,11,13,15,16,17,18,19,20,21,22,24,25,26,29,30,31,32,33,36,37,38),required=True)
    p.add_argument("--owned",type=pathlib.Path,required=True)
    a=p.parse_args()
    frame=source_frame(a.core)
    names=("advanced","gallery","games","settings")
    result={}
    for name in names:
        path=a.owned/(name+".png")
        img=cv2.imread(str(path),cv2.IMREAD_COLOR)
        result[name]={**match(img,frame),"sha256":backend.sha(path)}
    img=cv2.imread(str(a.owned/"advanced.png"))
    blank=img.copy()
    x,y,w,h=result["advanced"]["boundsApproxPixels"]
    blank[max(0,y-12):y+h+12,max(0,x-12):x+w+12]=0
    result["syntheticBlankedPreview"]=match(blank,frame)
    ok=result["advanced"]["pass"] and not any(result[n]["pass"] for n in ("gallery","games","settings","syntheticBlankedPreview"))
    print(json.dumps({"core":a.core,"passed":ok,"scope":"fixture-a visible large preview; not exact frame identity or latency","results":result},indent=2))
    return 0 if ok else 1

if __name__=="__main__":
    try:sys.exit(main())
    except Exception as e:print(json.dumps({"error":str(e)}));sys.exit(1)
