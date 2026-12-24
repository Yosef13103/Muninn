from pathlib import Path as P
import array,math,statistics
import subprocess as sp,json,re,sys
w=P(__file__).resolve().parent
ff=w/'deps/ffmpeg'
for tag in sys.argv[1:]:
 o=w/'runs'/tag
 out=[]
 for f in sorted((o/'data/clips').rglob('*.mkv')):
  r=json.loads(sp.check_output([ff/'ffprobe.exe','-v','error','-show_streams','-show_packets','-of','json',f]))
  spans=[]
  for s in r['streams']:
   pk=[x for x in r['packets'] if x['stream_index']==s['index']]
   stamps=[float(x['pts_time']) for x in pk]
   steps=[round(1000*(j-i),2) for i,j in zip(stamps,stamps[1:])]
   spans.append(dict(codec=s['codec_name'],start=stamps[0],end=round(stamps[-1]+float(pk[-1]['duration_time']),4),packets=len(pk),minStepMs=min(steps),maxStepMs=max(steps)))
  msg=sp.run([ff/'ffmpeg.exe','-v','info','-xerror','-i',f,'-map','0:a:0','-af','silencedetect=noise=-70dB:d=0.03,volumedetect','-f','null','-'],check=True,capture_output=True).stderr.decode(errors='replace')
  data=dict(streams=spans,deltaEndMs=round(1000*(spans[1]['end']-spans[0]['end']),2),audio=[line.split('] ')[-1] for line in msg.splitlines() if 'silence_' in line or '_volume:' in line])
  def signal(src):
   a=array.array('f',sp.check_output([ff/'ffmpeg.exe','-v','error','-xerror','-i',src,'-map','0:a:0','-ac','1','-ar','48000','-f','f32le','-']))
   rms=[10*math.log10(max(1e-14, sum(x*x for x in a[i:i+480])/480)) for i in range(0,len(a)-479,480)]
   return dict(windows10ms=len(rms),minDB=round(min(rms),3),medianDB=round(statistics.median(rms),3),maxDB=round(max(rms),3),below70=sum(db<-70 for db in rms))
  data.update(source=signal(o/'game/tone.wav'),decoded=signal(f))
  out.append(data); print(data)
 (o/'audio-levels.json').write_text(json.dumps(out,indent=2))
