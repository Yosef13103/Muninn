from pathlib import Path as P
import sys, subprocess as sp,json,statistics, itertools
w=P(__file__).parent
ff=w/'deps/ffmpeg'
def analyze(f):
 r=json.loads(sp.check_output([ff/'ffprobe.exe','-v','error','-show_streams','-show_packets','-of','json',f]))
 streams=r['streams'];s=streams[0]
 stamps=[int(row['pts']) for row in r['packets'] if row['stream_index']==0]
 assert s['time_base']=='1/1000'
 raw=sp.check_output([ff/'ffmpeg.exe','-v','error','-xerror','-i',f,'-map','0:0','-vf','scale=96:54,format=gray','-fps_mode','passthrough','-enc_time_base','1:1000','-f','rawvideo','-'])
 n=96*54
 frames=[raw[i:i+n] for i in range(0,len(raw),n)]
 assert len(stamps)==len(frames)
 def diff(a,b):return sum(abs(x-y) for x,y in zip(a,b))/n
 delta=[diff(a,b) for a,b in zip(frames,frames[1:])]
 step=[b-a for a,b in zip(stamps,stamps[1:])]
 still=[]
 i=0
 for match,seq in itertools.groupby(delta,key=lambda d:d<.09):
  j=i+len(list(seq))
  if match and stamps[j]-stamps[i]>500:still.append([stamps[i],stamps[j]])
  i=j
 black=sum(sum(x<=25 for x in a)>=.98*n for a in frames)
 result=dict(file=f.name,codec=s['codec_name'],size=[s['width'],s['height']],fps=s['r_frame_rate'],streams=len(streams),frames=len(frames),endMs=stamps[-1],maxStep=max(step),minStep=min(step),monotonic=min(step)>0,black=black,tailDiff=round(diff(frames[-60],frames[-1]),3),movingPairs=sum(d>.09 for d in delta),stillMs=still)
 print(result,flush=True)
 return result
for tag in sys.argv[1:]:
 o=w/'runs'/tag
 data=[analyze(f) for f in sorted((o/'data/clips').rglob('*.mkv'))]
 (o/'analysis.json').write_text(json.dumps(data,indent=2))
