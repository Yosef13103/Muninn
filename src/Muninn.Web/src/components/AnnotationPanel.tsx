import {useEffect,useState} from 'react';
import type {Clip,ClipAnnotation} from '../bridge/types';
import {toErrorInfo} from '../bridge/errors';
import type {Commands} from './common';

export function AnnotationPanel({clip,commands,position}:{clip:Clip;commands:Commands;position:number|null}){
  const [draft,setDraft]=useState<ClipAnnotation|null>(null);
  const [tag,setTag]=useState('');
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState<string|null>(null);
  const [message,setMessage]=useState('');
  const [open,setOpen]=useState(false);
  const [generation,setGeneration]=useState(0);
  useEffect(()=>{
    if(!open||!commands.readAnnotation)return;
    let active=true;setBusy(true);setError(null);setDraft(null);setMessage('');
    void commands.readAnnotation(clip.id).then(value=>{if(active)setDraft(value)},e=>{if(active)setError(toErrorInfo(e).message)}).finally(()=>{if(active)setBusy(false)});
    return()=>{active=false};
  },[open,clip.id,generation,commands]);
  if(!commands.readAnnotation||!commands.saveAnnotation)return null;
  if(!open)return <button type="button" className="btn sm" onClick={()=>setOpen(true)}>Edit clip details</button>;
  const patch=(value:Partial<ClipAnnotation>)=>{setDraft(old=>old?{...old,...value}:old);setMessage('')};
  const addTag=()=>{
    const value=tag.trim();
    if(!draft||!value||value.length>32||draft.tags.length>=16||draft.tags.some(t=>t.toLowerCase()===value.toLowerCase()))return;
    patch({tags:[...draft.tags,value]});setTag('');
  };
  return <form className="annotation-form" aria-label="Clip annotations" onSubmit={e=>{
    e.preventDefault();if(!draft||busy)return;
    setBusy(true);setError(null);
    void commands.saveAnnotation!(clip.id,draft).then(saved=>{setDraft(saved);setMessage('Details saved')},reason=>setError(toErrorInfo(reason).message)).finally(()=>setBusy(false));
  }}>
    {draft&&<>
      <label>Title<input type="text" value={draft.title??''} maxLength={256} disabled={busy} placeholder={clip.title} onChange={e=>patch({title:e.target.value})}/></label>
      <label>Game<input type="text" value={draft.game} required maxLength={256} disabled={busy} onChange={e=>patch({game:e.target.value})}/></label>
      <label className="annotation-check"><input type="checkbox" checked={draft.favorite} disabled={busy} onChange={e=>patch({favorite:e.target.checked})}/> Favorite</label>
      <div className="panel-h">Tags</div>
      <div className="annotation-tags">{draft.tags.map(t=><button key={t} type="button" className="chip" disabled={busy} aria-label={'Remove tag '+t} onClick={()=>patch({tags:draft.tags.filter(v=>v!==t)})}>#{t} ×</button>)}</div>
      <div className="annotation-add"><input type="text" aria-label="New tag" maxLength={32} value={tag} disabled={busy} onChange={e=>setTag(e.target.value)} onKeyDown={e=>{if(e.key==='Enter'){e.preventDefault();addTag()}}}/><button type="button" className="btn sm" disabled={busy||draft.tags.length>=16} onClick={addTag}>Add</button></div>
      <div className="panel-h">Bookmarks</div>
      {draft.bookmarks.map((b,i)=><div className="annotation-bookmark" key={b.id??i}>
        <input type="number" aria-label={'Bookmark '+(i+1)+' seconds'} value={b.seconds} min={0} step="any" required disabled={busy} onChange={e=>patch({bookmarks:draft.bookmarks.map((v,j)=>i===j?{...v,seconds:Number(e.target.value)}:v)})}/>
        <input type="text" aria-label={'Bookmark '+(i+1)+' label'} value={b.label} maxLength={128} required disabled={busy} onChange={e=>patch({bookmarks:draft.bookmarks.map((v,j)=>i===j?{...v,label:e.target.value}:v)})}/>
        <button type="button" className="btn sm" aria-label={'Remove bookmark '+(i+1)} disabled={busy} onClick={()=>patch({bookmarks:draft.bookmarks.filter((_,j)=>i!==j)})}>×</button>
      </div>)}
      <button type="button" className="btn sm" disabled={busy||draft.bookmarks.length>=32||position===null||draft.bookmarks.some(b=>b.seconds===position)} onClick={()=>patch({bookmarks:[...draft.bookmarks,{id:null,seconds:position!,label:'Bookmark'}]})}>Add at playhead</button>
      <button type="submit" className="btn pri sm" disabled={busy}>Save details</button>
    </>}
    {busy&&<span role="status">Working…</span>}
    {error&&<span role="alert">{error}</span>}
    {message&&<span role="status">{message}</span>}
    <div className="annotation-add">
      <button type="button" className="btn sm" disabled={busy} onClick={()=>setGeneration(g=>g+1)}>Reload details</button>
      <button type="button" className="btn sm" disabled={busy} onClick={()=>setOpen(false)}>Close</button>
    </div>
  </form>;
}
