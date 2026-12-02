import { useEffect, useRef, useState } from 'react';
import type { PointerEvent } from 'react';
import type { MediaRange } from '../bridge/types';

const MIN = .05;
const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v));
export type DragPart = 'start' | 'end' | 'move';
export function dragRange(ranges: MediaRange[], index: number, part: DragPart, delta: number,
  duration: number, snap: number[], tolerance: number): MediaRange[] {
  const r = ranges[index]!;
  const lo = ranges[index - 1]?.end ?? 0;
  const hi = ranges[index + 1]?.start ?? duration;
  const nearest = (v: number) => {
    const match = snap.reduce((best, x) => Math.abs(x - v) < Math.abs(best - v) ? x : best, Infinity);
    return Math.abs(match - v) <= tolerance ? match : v;
  };
  let start = r.start, end = r.end;
  if (part === 'start') start = clamp(nearest(start + delta), lo, end - MIN);
  else if (part === 'end') end = clamp(nearest(end + delta), start + MIN, hi);
  else {
    const a = nearest(start + delta) - start;
    const b = nearest(end + delta) - end;
    const d = clamp(Math.abs(a - delta) >= Math.abs(b - delta) ? a : b, lo - start, hi - end);
    start += d; end += d;
  }
  return ranges.map((value, i) => i === index ? { start, end } : value);
}
type Props = { duration: number; ranges: MediaRange[]; position: number | null; disabled: boolean;
  filmstripId?: string; seek: (s: number) => void; change: (ranges: MediaRange[]) => void; commit: (previous: MediaRange[]) => void };
type Gesture = { pointer: number; part: DragPart | 'scrub' | 'pan'; index: number; x: number; origin: number; width: number; ranges: MediaRange[]; moved: boolean };
export function EditTimeline({duration, ranges, position, disabled, filmstripId, seek, change, commit}: Props) {
  const track = useRef<HTMLDivElement>(null);
  const drag = useRef<Gesture | null>(null);
  const [zoom, setZoom] = useState(1);
  const [origin, setOrigin] = useState(0);
  const [snapping, setSnapping] = useState(true);
  const [cursor, setCursor] = useState<number | null>(null);
  const visible = duration / zoom;
  const pct = (t: number) => (t - origin) / visible * 100;
  const zoomTo = (value: number, anchor = .5) => {
    const z = clamp(value, 1, Math.max(1, Math.min(64, duration / MIN)));
    setOrigin(clamp(origin + visible * anchor - duration / z * anchor, 0, duration - duration / z));
    setZoom(z);
  };
  useEffect(() => {
    const element = track.current;
    if (!element) return;
    const wheel = (e: WheelEvent) => {
      if (!e.ctrlKey || drag.current) return;
      e.preventDefault();
      const rect = element.getBoundingClientRect();
      zoomTo(zoom * (e.deltaY < 0 ? 1.25 : .8), clamp((e.clientX-rect.left)/rect.width,0,1));
    };
    element.addEventListener('wheel', wheel, {passive:false});
    return () => element.removeEventListener('wheel',wheel);
  }, [zoom, origin, duration]);
  const begin = (e: PointerEvent, part: Gesture['part'], index = -1) => {
    if (disabled || e.button !== 0 || !track.current || drag.current) return;
    e.preventDefault(); e.stopPropagation();
    const rect = track.current.getBoundingClientRect();
    const selected = e.ctrlKey ? 'pan' : part;
    drag.current = { pointer:e.pointerId, part:selected, index, x:e.clientX, origin, width:rect.width, ranges, moved:false };
    track.current.setPointerCapture(e.pointerId);
    if (selected === 'scrub') setCursor(clamp(origin + (e.clientX - rect.left) / rect.width * visible, 0, duration));
  };
  const move = (e: PointerEvent) => {
    const d = drag.current;
    if (!d || d.pointer !== e.pointerId || !track.current) return;
    const delta = (e.clientX - d.x) / d.width * visible;
    if (d.part === 'pan') setOrigin(clamp(d.origin - delta, 0, duration - visible));
    else if (d.part === 'scrub') setCursor(clamp(origin + (e.clientX - track.current.getBoundingClientRect().left) / d.width * visible, 0, duration));
    else {
      const points = snapping ? [0, duration, ...(position === null ? [] : [position]), ...d.ranges.filter((_,i)=>i!==d.index).flatMap(r=>[r.start,r.end])] : [];
      change(dragRange(d.ranges,d.index,d.part,delta,duration,points,6 / d.width * visible));
    }
    d.moved = true;
  };
  const finish = (e: PointerEvent, cancel = false) => {
    const d = drag.current;
    if (!d || d.pointer !== e.pointerId) return;
    drag.current = null;
    if (d.part === 'scrub') {
      if (!cancel && track.current) seek(clamp(origin + (e.clientX - track.current.getBoundingClientRect().left) / d.width * visible, 0, duration));
      setCursor(null);
    } else if (d.part !== 'pan') {
      if (cancel) change(d.ranges);
      else if (d.moved) commit(d.ranges);
    }
    if (track.current?.hasPointerCapture(e.pointerId)) track.current.releasePointerCapture(e.pointerId);
  };
  const key = (e: React.KeyboardEvent, i: number, part: DragPart) => {
    if (disabled || !['ArrowLeft','ArrowRight'].includes(e.key)) return;
    e.preventDefault(); const delta = (e.key === 'ArrowLeft' ? -1 : 1) * (e.shiftKey ? 1 : .1);
    change(dragRange(ranges,i,part,delta,duration,[],0)); commit(ranges);
  };
  return <div className="edit-timeline">
    <div className="edit-timeline-tools">
      <button type="button" className="btn sm" onClick={()=>zoomTo(zoom/1.5)} disabled={zoom<=1}>−</button>
      <button type="button" className="btn sm" onClick={()=>zoomTo(zoom*1.5)}>+</button>
      <button type="button" className="btn sm" onClick={()=>{setZoom(1);setOrigin(0)}}>{zoom.toFixed(1)}× · Fit</button>
      <button type="button" className={'btn sm '+(snapping?'on':'')} aria-pressed={snapping} onClick={()=>setSnapping(v=>!v)}>Snap</button>
      <span className="sub">Ctrl+drag pan · drag edges to trim</span>
    </div>
    <div ref={track} className="edit-track" onPointerDown={e=>begin(e,'scrub')} onPointerMove={move}
      onPointerUp={e=>finish(e)} onPointerCancel={e=>finish(e,true)} onLostPointerCapture={e=>finish(e,true)}
      onKeyDown={e=>{if(e.ctrlKey && e.key==='0'){e.preventDefault();setZoom(1);setOrigin(0);}}}>
      <div className="edit-ruler">{Array.from({length:9},(_,i)=><span key={i} style={{left:i*12.5+'%'}}>{(origin+visible*i/8).toFixed(1)}s</span>)}</div>
      {filmstripId && <div className="edit-filmstrip" style={{left:pct(0)+'%',width:zoom*100+'%'}}>
        {Array.from({length:8},(_,i)=><img key={i} src={'https://muninn-media.invalid/media/filmstrip/'+filmstripId+'/'+i+'.jpg'} alt="" draggable={false}/>)}
      </div>}
      <div className="edit-ranges">
        {ranges.map((r,i)=><div className="edit-range" key={i} style={{left:pct(r.start)+'%',width:(r.end-r.start)/visible*100+'%'}}>
          <button type="button" disabled={disabled} className="edit-range-body" aria-label={'Move range '+(i+1)} onPointerDown={e=>begin(e,'move',i)} onKeyDown={e=>key(e,i,'move')}>{i+1}</button>
          <button type="button" disabled={disabled} className="edit-handle in" aria-label={'Trim start of range '+(i+1)} onPointerDown={e=>begin(e,'start',i)} onKeyDown={e=>key(e,i,'start')}/>
          <button type="button" disabled={disabled} className="edit-handle out" aria-label={'Trim end of range '+(i+1)} onPointerDown={e=>begin(e,'end',i)} onKeyDown={e=>key(e,i,'end')}/>
        </div>)}
      </div>
      {(cursor ?? position) !== null && <div className="edit-playhead" style={{left:pct((cursor ?? position)!)+'%'}}/>}
    </div>
    <input aria-label="Timeline pan" type="range" min={0} max={Math.max(0,duration-visible)} step="any" value={origin} disabled={zoom===1} onChange={e=>setOrigin(Number(e.target.value))}/>
  </div>;
}
