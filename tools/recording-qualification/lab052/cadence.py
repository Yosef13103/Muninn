from pathlib import Path as P
import sys,json,subprocess as sp
w=P(__file__).parent
ff=w/'deps/ffmpeg'
for tag in sys.argv[1:]:
 o=w/'runs'/tag
 log=(o/'data/local/diagnostics/development.log').read_text(encoding='utf-8-sig').splitlines()
 timing=[json.loads(l[l.index('{'):]) for l in log if 'diagnostic-save {"stage":"timing"' in l]
 gaps=set()
 clips=[]
 for i,f in enumerate(sorted((o/'data/clips').rglob('*.mkv'))):
  r=json.loads(sp.check_output([ff/'ffprobe.exe','-v','error','-show_entries','packet=pts_time','-select_streams','v:0','-of','json',f]))
  pts=[round(float(t['pts_time'])*1000) for t in r['packets']]
  bad=[(j,pts[j],t-pts[j]) for j,t in enumerate(pts[1:]) if t-pts[j]>20]
  gaps.update((round((timing[i]['firstUs']/1000+t)*.06),round(s*.06)-1) for j,t,s in bad)
  clips.append(dict(number=i+1,frames=len(pts),gaps=bad))
 obs=[json.loads(l[l.index('{'):])['recording'] for l in log if 'stopping-after-revocation' in l]
 print(tag,len(clips),'session gaps',sorted(gaps)[:20],'misses',sum(x[1] for x in gaps))
 for state in obs:
  print('reported dropped',state['Stats']['DroppedFrames'],[x for x in state['VideoTiming'].splitlines() if 'consumer pacing' in x or 'content health' in x][:2])
 (o/'cadence.json').write_text(json.dumps(dict(gaps=sorted(gaps),clips=clips),indent=2))
