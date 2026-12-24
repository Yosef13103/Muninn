from pathlib import Path
import json,statistics
root=Path(__file__).resolve().parents[1]
def read(tag,name):
 return json.loads((root/'runs'/tag/name).read_text())
summary={}
for tag in ['wbefore','wafter','wfinal','avfinal','timefinal']:
 d=root/'runs'/tag
 events=(d/'data/local/diagnostics/development.log').read_text(encoding='utf-8-sig').splitlines()
 saves=[json.loads(l[l.index('{'):]) for l in events if 'diagnostic-save {"stage":"timing"' in l]
 clips=read(tag,'analysis.json')
 assert len(saves)==len(clips) and all(c['black']==0 and c['monotonic'] and c['maxStep']<=17 for c in clips)
 assert any('Windows Graphics Capture started for a window' in l for l in events)
 result=dict(files=len(clips),frames=sum(c['frames'] for c in clips),sessions=[s['nativeSession'] for s in saves],refusals=sum('request-rejected' in l for l in events))
 if tag.startswith('w'):
  rows=read(tag,'paint-times.json')
  assert all(row['valid']==row['frames'] for row in rows)
  returns=rows[-1]['returns']
  assert len(returns)==3
  result.update(paintMs=[a['firstPaintMs'] for a in returns],recordedPaintMs=[a['firstCapturedPaintMs'] for a in returns])
  if tag!='wbefore':
   assert result['sessions']==[1,1,1] and result['refusals']==0
   assert max(result['recordedPaintMs'])<250
 if tag=='timefinal':
  assert result['sessions']==[1,1,2] and result['refusals']==1
 if tag=='avfinal':
  audio=read(tag,'audio-levels.json')
  assert len(audio)==3 and audio[-1]['decoded']['below70']==0
  assert all(abs(row['deltaEndMs'])<=22 for row in audio)
 summary[tag]=result
print(summary)
(root/'qa/wgc-summary.json').write_text(json.dumps(summary,indent=2)+'\n')
