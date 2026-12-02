import { useRef, useState } from 'react';
import type { PointerEvent } from 'react';
import type { EditCrop } from '../bridge/types';

type Part = 'move' | 'nw' | 'ne' | 'sw' | 'se';
const even = (n:number) => Math.round(n/2)*2;
const clamp = (v:number,a:number,b:number)=>Math.max(a,Math.min(b,v));
export function dragCrop(c:EditCrop, part:Part, dx:number, dy:number, width:number,height:number):EditCrop {
  const W=width-width%2,H=height-height%2;
  dx=even(dx);dy=even(dy);
  if(part==='move') return {...c,x:clamp(c.x+dx,0,W-c.w),y:clamp(c.y+dy,0,H-c.h)};
  let x=c.x,y=c.y,r=c.x+c.w,b=c.y+c.h;
  if(part.includes('w')) x=clamp(x+dx,0,r-2); else r=clamp(r+dx,x+2,W);
  if(part.includes('n')) y=clamp(y+dy,0,b-2); else b=clamp(b+dy,y+2,H);
  return {x,y,w:r-x,h:b-y};
}
type Props={crop:EditCrop;width:number;height:number;thumbnail:string|null;disabled:boolean;onChange:(crop:EditCrop)=>void};
export function CropEditor({crop,width,height,thumbnail,disabled,onChange}:Props) {
  const box=useRef<HTMLDivElement>(null);
  const drag=useRef<{id:number;x:number;y:number;part:Part;crop:EditCrop}|null>(null);
  const [draft,setDraft]=useState<EditCrop|null>(null);
  const shown=draft??crop;
  const begin=(e:PointerEvent,part:Part)=>{
    if(disabled||e.button!==0||!box.current)return;
    e.preventDefault();e.stopPropagation();
    drag.current={id:e.pointerId,x:e.clientX,y:e.clientY,part,crop};
    box.current.setPointerCapture(e.pointerId);
  };
  const move=(e:PointerEvent)=>{
    const d=drag.current;if(!d||d.id!==e.pointerId||!box.current)return;
    const r=box.current.getBoundingClientRect();
    setDraft(dragCrop(d.crop,d.part,(e.clientX-d.x)/r.width*width,(e.clientY-d.y)/r.height*height,width,height));
  };
  const finish=(e:PointerEvent,cancel=false)=>{
    const d=drag.current;if(!d||d.id!==e.pointerId)return;
    drag.current=null;
    if(!cancel&&draft)onChange(draft);
    setDraft(null);
    if(box.current?.hasPointerCapture(e.pointerId))box.current.releasePointerCapture(e.pointerId);
  };
  return <div className="edit-crop" ref={box} style={{aspectRatio:width/height,width:Math.min(280,160*width/height)}}
    onPointerMove={move} onPointerUp={e=>finish(e)} onPointerCancel={e=>finish(e,true)} onLostPointerCapture={e=>finish(e,true)}>
    {thumbnail&&<img src={thumbnail} alt="" draggable={false}/>}
    <div className="edit-crop-rect" style={{left:shown.x/width*100+'%',top:shown.y/height*100+'%',width:shown.w/width*100+'%',height:shown.h/height*100+'%'}}>
      <button className="edit-crop-body" type="button" disabled={disabled} aria-label="Move crop" onPointerDown={e=>begin(e,'move')}/>
      {(['nw','ne','sw','se'] as const).map(part=><button key={part} type="button" disabled={disabled} className={'edit-crop-handle '+part}
        aria-label={'Resize crop '+part} onPointerDown={e=>begin(e,part)}/>)}
    </div>
  </div>;
}
