import json,sys,pathlib,subprocess as sp,array,re,statistics
def run(*args):
 return sp.check_output(args)
def audit(file):
 pk=json.loads(run('ffprobe','-v','error','-show_packets','-of','json',str(file)))['packets']
 tracks=[]
 for idx in sorted(set(p['stream_index'] for p in pk)):
  rows=[p for p in pk if p['stream_index']==idx]
  ts=[round(1000*float(p['pts_time'])) for p in rows]
  gaps=[b-a for a,b in zip(ts,ts[1:])]
  assert min(gaps)>0
  end=ts[-1]+round(1000*float(rows[-1]['duration_time']))
  tr={'n':len(rows),'end':end,'max':max(gaps)}
  dec=['ffmpeg','-v','error','-xerror','-i',str(file),'-map',f'0:{idx}']
  if idx==0:
   buf=run(*dec,'-vf','scale=16:9,format=gray','-fps_mode','passthrough','-enc_time_base','1:1000','-f','rawvideo','-')
   assert len(buf)==len(ts)*144
   tr['tail_levels']=len(set(buf[-60*144::144]))
   tr['over_34ms']=sum(x>34 for x in gaps)
  else:
   pcm=array.array('h',run(*dec,'-ac','1','-ar','48000','-f','s16le','-'))
   tr['quiet']=[(round(m.start()/48),round(len(m.group())/48)) for m in re.finditer(b'1{480,}',bytes(49 if abs(x)<=3 else 48 for x in pcm))]
   tr['skips']=sum(int(d.get('skip_samples',0)) for x in rows for d in x.get('side_data_list',[]))
  tracks.append(tr)
 return tracks
for name in sys.argv[1:]:
 raw=pathlib.Path(name+'.log').read_bytes()
 log=[json.loads(x)['value'] for x in raw.decode('utf-16' if raw.startswith(b'\xff\xfe') else 'utf-8-sig').splitlines() if x.startswith('{')]
 d=pathlib.Path(log[0]['work'])
 ticks=[v for v in log if 'stats' in v]
 counts=[v['stats']['DroppedFrames'] for v in ticks]
 assert all(v['alive'] and v['held'] and v['loss']=='None' for v in ticks)
 print(name,'cycles',sum(v.get('mode')=='min' for v in log),'dropped',counts[-1], 'largest tick',max([0]+[b-a for a,b in zip(counts,counts[1:])]))
 for x in ['before','resumed','after']:
  print(x,audit(d/(x+'.mkv')))
