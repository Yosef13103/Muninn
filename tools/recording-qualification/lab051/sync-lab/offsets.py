import array,json,math,pathlib,subprocess as sp
from statistics import median
P=pathlib.Path
def stats(data):return [round(f(data),3) for f in (min,median,max)]
def lines(case): return [line.split() for line in P(case+'.log').read_text().splitlines()]
for case in ['test1','test2','test3']:
 f='cue-'+case+'.mkv'
 l=lines(case)
 e=lines(case+'-engine')
 origin=int(next(r[-1] for r in e if 'origin' in r))
 raw=[int(r[1]) for r in e if r[0]=='RAW']
 if raw:
  origin=int(next(r[5] for r in e if r[0]=='RAW'))+int(next(r[1][1:-1] for r in e if r[0]=='span'))
 p=json.loads(sp.check_output(['ffprobe','-v','error','-show_packets','-of','json',f]))['packets']
 video=[origin+int(1e6*float(q['pts_time'])) for q in p if q['stream_index']==0]
 audio=origin+next(int(1e6*float(q['pts_time'])) for q in p if q['stream_index']==1)
 pic=sp.check_output(['ffmpeg','-v','error','-xerror','-i',f,'-an','-vf','crop=80:80,scale=1:1,format=gray','-fps_mode','passthrough','-enc_time_base','1:1000','-f','rawvideo','-'])
 assert len(video)==len(pic)
 pcm=array.array('h',sp.check_output(['ffmpeg','-v','error','-i',f,'-ac','1','-ar','48000','-f','s16le','-']))
 firsts=[]; last=-999999
 for j,x in enumerate(pcm):
  if abs(x)>0.002*32768:
   if j-last>14400:firsts.append(audio+round(j*1e6/48000))
   last=j
 shots=[video[i] for i in range(1,len(pic)) if pic[i-1]<100<=pic[i]]
 print(case,'QPC origin',origin,'ms min median max')
 def report(name,x,y):
  ds=[(a-b)/1000 for a in x for b in y if abs(a-b)<150000]
  if ds:print(name,len(ds),stats(ds))
 flash=[int(r[1]) for r in l if r[0]=='flash']
 late=[int(r[1]) for r in l if r[0]=='late']
 early=[int(r[1]) for r in l if r[0]=='tone']
 report('AAC - recorded flash',firsts,shots)
 report('recorded flash - GDI submit',shots,flash)
 report('AAC - avfix raw WASAPI',firsts,raw)
 report('avfix raw WASAPI - GDI submit',raw,flash)
 report('early WASAPI - avfix raw WASAPI',early,raw)
 report('late WASAPI - avfix raw WASAPI',late,raw)
 report('late WASAPI - early WASAPI',late,early)
