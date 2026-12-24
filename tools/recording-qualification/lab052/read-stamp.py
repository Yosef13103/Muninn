from pathlib import Path as P
import sys,json,subprocess as sp
R=P(__file__).parent
ff=R/'deps/ffmpeg'
for tag in sys.argv[1:]:
 o=R/'runs'/tag
 ev=[int(a.split()[0]) for a in (o/'game/windows.log').read_text().splitlines() if a.endswith('show')]
 paints=set(map(int,(o/'game/paints.log').read_text().splitlines()))
 results=[]
 for f in sorted((o/'data/clips').rglob('*.mkv')):
  d=sp.check_output([ff/'ffmpeg.exe','-v','error','-xerror','-i',f,'-vf','crop=600:20:18:184,scale=20:1:flags=area,format=gray','-fps_mode','passthrough','-enc_time_base','1:1000','-f','rawvideo','-'])
  ts=[sum((x>127)<<j for j,x in enumerate(d[i:i+20])) for i in range(0,len(d),20)]
  out=dict(clip=f.name,frames=len(ts),valid=sum(t in paints for t in ts),first=ts[0],last=ts[-1],returns=[])
  for t in ev:
   if ts[0]>t or ts[-1]<t:continue
   i=next(i for i,k in enumerate(ts) if k>=t and k in paints)
   paint=min(x for x in paints if x>=t)
   out['returns'].append(dict(show=t,firstPaintMs=paint-t,firstCapturedPaintMs=ts[i]-t,firstFrame=i,previous=ts[i-1]))
  results.append(out)
 print(tag,results)
 (o/'paint-times.json').write_text(json.dumps(results,indent=2))
