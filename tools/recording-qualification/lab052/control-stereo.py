import subprocess as sp,numpy as np,re,json
from pathlib import Path as P
ff=P('deps/ffmpeg').resolve()
r={}
for name in ('steady052','early052','late052','shift052'):
 rows={}
 for k,tag in [(2,'Game'),(3,'Chat')]:
  a=np.frombuffer(sp.check_output([ff/'ffmpeg.exe','-v','error','-xerror','-i',name+'.mkv','-map',f'0:{k}','-ar','48000','-ac','2','-f','f32le','-']),dtype='<f4').reshape(-1,2)
  v=np.max(abs(a),axis=1)
  silence=v<=3.0/32768
  edges=np.flatnonzero(np.diff(np.r_[0,silence.astype(int),0]))
  g=[(round(i/48,1),round((j-i)/48,1)) for i,j in edges.reshape(-1,2) if i>0 and j<len(a) and j-i>=480]
  stats=dict(gaps=g,peak_per_channel=abs(a).max(axis=0).tolist(),leading_ms=round(int(np.flatnonzero(~silence)[0])/48,2))
  if k==2:
   off=6 if name=='shift052' else 0
   mid=abs(a[(31-off)*48000:(32-off)*48000])
   stats.update(mid_max=(mid.max(axis=0)*32768).tolist(),mid_rms=(np.sqrt(np.mean(mid**2,axis=0))*32768).tolist())
  rows[tag]=stats
 raw=P(name+'.log').read_text(encoding='utf-16')
 signals=np.asarray([[json.loads(a),json.loads(b)] for a,b in re.findall(r'signal (\[.*?\]) (\[.*?\])',raw)])
 rows['final']=signals[-1].tolist()
 rows['maxAge']=signals[:,:,5].max(axis=0).tolist()
 r[name]=rows
 start=float(re.search(r'([0-9.]+) started 1',raw).group(1))
 levels=[(float(t)-start,json.loads(a)[0],json.loads(b)[0]) for t,a,b in re.findall(r'([0-9.]+) levels (\[.*?\]) (\[.*?\])',raw)]
 inside=[x for x in levels if 31.3-off<x[0]<32.3-off]
 rows['midInput']=dict(samples=len(inside),maxGamePeak=max(x[1] for x in inside),minChatPeak=min(x[2] for x in inside))
 print(name,max(rows['Game']['gaps'],key=lambda i:i[1]),rows['Chat']['gaps'],rows['midInput'],rows['final'][0][3:5])
P('control-stereo.json').write_text(json.dumps(r,indent=2))
