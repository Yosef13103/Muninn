from pathlib import Path as P
import subprocess as sp,numpy as np,json
w=P(__file__).parent
ff=w/'deps/ffmpeg'
for tag in __import__('sys').argv[1:]:
 o=w/'runs'/tag
 for idx,f in enumerate(sorted((o/'data/clips').rglob('*.mkv')),1):
  if idx not in (3,5):continue
  raw=sp.check_output([ff/'ffmpeg.exe','-v','error','-xerror','-i',f,'-map','0:0','-vf','scale=160:72,format=gray','-fps_mode','passthrough','-enc_time_base','1:1000','-f','rawvideo','-'])
  a=np.frombuffer(raw,np.uint8).reshape(-1,160*72)
  v=a.mean(axis=1)
  state=np.where((a<=25).mean(axis=1)>=.98,'black',np.where(v<9,'card','game'))
  ix=np.r_[0,np.flatnonzero(state[1:]!=state[:-1])+1,len(a)]
  regions=[dict(first=int(i),endExclusive=int(j),startS=round(i/60,3),durationMs=round((j-i)*1000/60,1),state=str(state[i]),minY=round(float(v[i:j].min()),2),maxY=round(float(v[i:j].max()),2)) for i,j in zip(ix,ix[1:])]
  print(tag,idx,[(r['state'],r['first'],r['endExclusive']) for r in regions][:18],flush=True)
  (o/f'transitions{idx}.json').write_text(json.dumps(regions,indent=2))
