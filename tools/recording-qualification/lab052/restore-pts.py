from pathlib import Path as P
import subprocess as sp,json
w=P(__file__).parent
ff=w/'deps/ffmpeg'
for tag in ['restoreets','restoreats']:
 o=w/'runs'/tag
 for idx,f in enumerate(sorted((o/'data/clips').rglob('*.mkv')),1):
  r=json.loads(sp.check_output([ff/'ffprobe.exe','-v','error','-show_entries','packet=pts_time','-select_streams','v:0','-of','json',f]))
  pts=[round(float(t['pts_time'])*1000) for t in r['packets']]
  gaps=[(i,pts[i],t-pts[i]) for i,t in enumerate(pts[1:]) if t-pts[i]>20]
  print(tag,idx,len(pts),gaps[:12])
  if idx not in (3,5):continue
  p=o/f'transitions{idx}.json'
  data=json.loads(p.read_text())
  assert len(pts)==data[-1]['endExclusive']
  for section in data:
   start=pts[section['first']]
   end=section['endExclusive']
   section.update(startS=start/1000,durationMs=(pts[end] if end<len(pts) else pts[-1]+17)-start)
  print([(s['state'],s['startS'],s['durationMs']) for s in data])
  p.write_text(json.dumps(data,indent=2))
