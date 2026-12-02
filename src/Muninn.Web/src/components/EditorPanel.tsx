import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import type { Clip, EditSelection, EditSource, ExportJob, MediaRange, EditCrop } from '../bridge/types';
import { toErrorInfo } from '../bridge/errors';
import type { EditorApi } from '../state/editor';
import { Icon } from './common';
import { EditTimeline } from './EditTimeline';
import { CropEditor } from './CropEditor';
import { createDraftWrites, draftKey } from '../state/draftWrites';

export const EDIT_EXPORT_FORM = 'muninn-edit-export';
const round = (value: number) => Math.round(value * 1000) / 1000;

export function initialSelection(id: string, source: EditSource): EditSelection {
  return { id, ranges: [{ start: 0, end: source.duration }], crop: null,
    tracks: source.tracks.map(t => ({ index: t.index, gain: 1 })),
    format: 'mp4', quality: 'high', sizeMB: null };
}

export function validSelection(source: EditSource, selection: EditSelection): boolean {
  if (!selection.ranges.length || selection.ranges.length > 64) return false;
  let previous = 0;
  for (const r of selection.ranges) {
    if (!Number.isFinite(r.start) || !Number.isFinite(r.end) || r.start < previous ||
        r.end > source.duration + 0.001 || r.end - r.start < 0.05 - 0.000001) return false;
    previous = r.end;
  }
  const c = selection.crop;
  if (c && (![c.x, c.y, c.w, c.h].every(n => Number.isSafeInteger(n) && n >= 0 && n % 2 === 0) ||
      c.w < 2 || c.h < 2 || c.x + c.w > source.width || c.y + c.h > source.height)) return false;
  if (new Set(selection.tracks.map(t => t.index)).size !== selection.tracks.length ||
      selection.tracks.some(t => !source.tracks.some(s => s.index === t.index) || !Number.isFinite(t.gain) || t.gain < 0 || t.gain > 2)) return false;
  return selection.quality === 'size' ? selection.sizeMB !== null && selection.sizeMB >= .5 && selection.sizeMB <= 4000 : selection.sizeMB === null;
}

interface Props {
  clip: Clip;
  api: EditorApi;
  advanced: boolean;
  position: number | null;
  seek: (seconds: number) => void;
  onReady: (ready: boolean) => void; onReplaced?: () => void;
  drafts?: boolean;
  filmstrip?: boolean;
  waveforms?: boolean;
  preview?: boolean;
  blocked?: boolean;
}

export function EditorPanel({ clip, api, advanced, position, seek, onReady, onReplaced, drafts = false, filmstrip = false, waveforms = false, preview = false, blocked = false }: Props) {
  const [source, setSource] = useState<EditSource | null>(null);
  const [previewStatus,setPreviewStatus]=useState('');
  const [peaks,setPeaks]=useState<Record<number,number[]|null>>({});
  const [selection, setSelection] = useState<EditSelection | null>(null);
  const [history, setHistory] = useState<EditSelection[]>([]);
  const [busy, setBusy] = useState(false); const [confirmReplace,setConfirmReplace]=useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [draftRevision,setDraftRevision]=useState<string|null>(null);
  const [draftBaseline,setDraftBaseline]=useState<string|null>(null);
  const [draftStatus,setDraftStatus]=useState('');
  const [savingDraft,setSavingDraft]=useState(false);
  const [reloadConfirm,setReloadConfirm]=useState(false);
  const [restorePosition,setRestorePosition]=useState<number|null>(null);
  const alive=useRef(true);
  const draftWrite=useRef(false);
  const writer=useRef(createDraftWrites((s,r,p)=>api.saveDraft(s,r,p)));
  const leave=useRef<()=>Promise<boolean>>(async()=>true);
  const replacementSubmitted=useRef(false);
  const dirty=selection!==null && source!==null && draftKey(selection)!==(draftBaseline??draftKey(initialSelection(clip.id,source)));
  useEffect(()=>{alive.current=true;return()=>{alive.current=false}},[]);
  useEffect(()=>{
    if(restorePosition!==null&&position!==null){seek(restorePosition);setRestorePosition(null)}
  },[restorePosition,position,seek]);

  useEffect(() => {
    const abort = new AbortController();
    setSource(null); setSelection(null); setHistory([]); setError(null); setMessage(null);
    setDraftRevision(null);setDraftBaseline(null);setDraftStatus('');
    api.inspect(clip.id, abort.signal).then(async info => {
      let selected=initialSelection(clip.id,info);
      if(drafts){
        try{
          const saved=await api.readDraft(clip.id,abort.signal);
          if(abort.signal.aborted)return;
          if(saved.selection) selected={...selected,...saved.selection};
          writer.current.reset(saved.revision,selected,saved.position);
          setDraftRevision(saved.revision);
          setDraftBaseline(draftKey(selected));
          setRestorePosition(saved.position);
          setDraftStatus(saved.selection?'Saved edits restored':'');
        }catch(reason){
          if(!abort.signal.aborted)setDraftStatus(toErrorInfo(reason).message);
        }
      }
      if (abort.signal.aborted) return;
      setSource(info);
      setSelection(selected);
    }, reason => { if (!abort.signal.aborted) setError(toErrorInfo(reason).message); });
    return () => abort.abort();
  }, [api, clip.id, attempt, drafts]);

  useEffect(()=>{
    if(!advanced||!waveforms||!source)return;
    const abort=new AbortController();
    setPeaks({});
    void (async()=>{
      for(const track of source.tracks){
        if(abort.signal.aborted)return;
        try{
          const values=await api.waveform(clip.id,track.index,abort.signal);
          if(!abort.signal.aborted)setPeaks(old=>({...old,[track.index]:values}));
        }catch{if(!abort.signal.aborted)setPeaks(old=>({...old,[track.index]:null}));}
      }
    })();
    return()=>abort.abort();
  },[advanced,waveforms,source,api,clip.id]);
  const valid = source !== null && selection !== null && validSelection(source, selection);
  useEffect(()=>{
    if(!preview||!selection||!valid)return;
    let active=true;
    const timeout=setTimeout(()=>void api.preview(clip.id,selection).then(()=>{
      if(active)setPreviewStatus('Edited preview active');
    },reason=>{if(active)setPreviewStatus(toErrorInfo(reason).message)}),150);
    return()=>{active=false;clearTimeout(timeout)};
  },[preview,selection,valid,api,clip.id]);
  const persist=async(includePosition=false):Promise<boolean>=>{
    if(!drafts||!selection||!source)return true;
    if(!valid||draftBaseline===null){setDraftStatus('Cannot save these edits. Correct the selection or reload the saved draft.');return false;}
    draftWrite.current=true;setSavingDraft(true);setDraftStatus('Saving edits…');
    try{
      const result=await writer.current.flush(selection,Math.min(source.duration,Math.max(0,position??0)),includePosition);
      if(alive.current){setDraftRevision(result.revision);setDraftBaseline(result.key);setDraftStatus('Edits saved');}
      return true;
    }catch(reason){if(alive.current)setDraftStatus(toErrorInfo(reason).message);return false;}
    finally{draftWrite.current=false;if(alive.current)setSavingDraft(false);}
  };
  leave.current=async()=>{
    if(replacementSubmitted.current)return true;
    if(!selection||!source||!drafts)return true;
    if(busy)return false;
    if(!dirty&&draftRevision===null)return true;
    return persist(true);
  };
  useEffect(()=>api.registerLeaveGuard(()=>leave.current()),[api]);
  useEffect(()=>{
    if(!dirty||!valid||!drafts||savingDraft||draftStatus==='Saving editsâ€¦'||(draftStatus!==''&&draftStatus!=='Edits saved'&&draftStatus!=='Saved edits restored'))return;
    const timer=setTimeout(()=>void persist(),1200);
    return()=>clearTimeout(timer);
  },[selection,draftRevision,dirty,valid,drafts,savingDraft,draftStatus]);
  useEffect(() => {
    onReady(valid && !busy && !blocked);
    return () => onReady(false);
  }, [valid, busy, blocked, onReady]);

  if (!source || !selection) return <div className="qe-bottom" role="status">
    {error ? <><span>{error}</span> <button className="btn sm" onClick={() => setAttempt(a => a + 1)}>Retry source</button></> : 'Reading source metadata…'}
  </div>;

  const change = (next: EditSelection) => {
    setHistory(old => [...old.slice(-49), selection]);
    setSelection(next);
    setMessage(null);
  };
  const range = (index: number, patch: Partial<MediaRange>) => change({ ...selection,
    ranges: selection.ranges.map((r, i) => i === index ? { ...r, ...patch } : r) });
  const last = selection.ranges.at(-1)!;
  const addStart = round(last.end + .001);
  const cropField = (key: keyof EditCrop, value: number) => {
    if (selection.crop) change({ ...selection, crop: { ...selection.crop, [key]: value } });
  };
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!valid || busy || blocked) return;
    const replacing = (event.nativeEvent as SubmitEvent).submitter?.getAttribute('data-replace') === 'true';
    if (replacing && !confirmReplace) { setConfirmReplace(true); return; }
    setConfirmReplace(false);
    setBusy(true); setError(null); setMessage(null);
    try {
      if(drafts && (dirty||draftWrite.current) && !await persist(true))return;
      const share = (event.nativeEvent as SubmitEvent).submitter?.getAttribute('data-share') === 'true';
      const job = replacing ? await api.replace(selection) : await api.submit(selection, share);
      if (replacing) { replacementSubmitted.current=true; onReplaced?.(); return; }
      setMessage((share ? 'Share queued: ' : 'Export queued: ') + job.name);
    } catch (reason) { setError(toErrorInfo(reason).message); }
    finally { setBusy(false); }
  };
  const length = selection.ranges.reduce((sum, r) => sum + Math.max(0, r.end - r.start), 0);
  return <form id={EDIT_EXPORT_FORM} className={'qe-bottom live-editor '+(advanced?'live-advanced':'live-quick')} onSubmit={submit}>
    <div className="row" style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
      {drafts && <button type="button" className="btn sm" disabled={!dirty||!valid||savingDraft||busy} onClick={()=>void persist()}>Save edits</button>}
      {drafts && dirty && !savingDraft && <button type="button" className="btn sm" disabled={busy} onClick={()=>setReloadConfirm(true)}>Reload saved edits</button>}
      {reloadConfirm && <div className="callout info"><span>Discard unsaved changes and reload the saved draft?</span><button type="button" className="btn danger" onClick={()=>{setReloadConfirm(false);setAttempt(a=>a+1);}}>Discard unsaved changes</button><button type="button" className="btn" onClick={()=>setReloadConfirm(false)}>Cancel</button></div>}
      {drafts && <span role="status" className="sub">{savingDraft?'Savingâ€¦':dirty?'Unsaved edits':draftStatus}</span>}
      <strong>Keep ranges</strong><span className="sub">{length.toFixed(2)} s / {source.duration.toFixed(2)} s</span>
      <button type="button" className="btn sm" disabled={busy || !history.length} onClick={() => {
        const prior = history.at(-1); if (prior) setSelection(prior); setHistory(history.slice(0, -1));
      }}>Undo edit</button>
      <button type="button" className="btn sm" disabled={busy} onClick={() => change(initialSelection(clip.id, source))}>Reset</button>
      <button type="button" className="btn sm" disabled={busy || selection.ranges.length >= 64 || source.duration - addStart < .05}
        onClick={() => change({ ...selection, ranges: [...selection.ranges, { start: addStart, end: source.duration }] })}>Add range</button>
    </div>
    <EditTimeline duration={source.duration} ranges={selection.ranges} position={position} disabled={busy || !valid} seek={seek} {...(filmstrip?{filmstripId:clip.id}:{})}
      change={ranges => setSelection(s => s ? {...s, ranges} : s)}
      commit={ranges => setHistory(old => [...old.slice(-49), {...selection,ranges}])} />
    {selection.ranges.map((r, i) => <div key={i} style={{ display: 'flex', gap: 6, alignItems: 'center', flexWrap: 'wrap' }}>
      <span className="sub">Range {i + 1}</span>
      <label>In <input aria-label={'Range ' + (i + 1) + ' start'} type="number" min={0} max={source.duration} step="any" required value={r.start}
        disabled={busy} onChange={e => range(i, { start: Number(e.target.value) })} style={{ width: 76 }} /></label>
      <button type="button" className="btn ghost sm" disabled={busy || position === null} onClick={() => range(i, { start: round(position!) })}>Set in</button>
      <label>Out <input aria-label={'Range ' + (i + 1) + ' end'} type="number" min={0} max={source.duration} step="any" required value={r.end}
        disabled={busy} onChange={e => range(i, { end: Number(e.target.value) })} style={{ width: 76 }} /></label>
      <button type="button" className="btn ghost sm" disabled={busy || position === null} onClick={() => range(i, { end: Math.min(source.duration, round(position!)) })}>Set out</button>
      <button type="button" className="btn ghost sm" disabled={busy || selection.ranges.length === 1}
        onClick={() => change({ ...selection, ranges: selection.ranges.filter((_, j) => i !== j) })}>Remove</button>
    </div>)}
    {advanced && <>
      <div className="panel-h">Crop · {source.width} × {source.height}</div>
      <label><input type="checkbox" checked={selection.crop !== null} disabled={busy} onChange={e => change({ ...selection,
        crop: e.target.checked ? { x: 0, y: 0, w: source.width - source.width % 2, h: source.height - source.height % 2 } : null })} /> Crop output</label>
      {selection.crop && <CropEditor crop={selection.crop} width={source.width} height={source.height} thumbnail={clip.thumbnailUrl} disabled={busy} onChange={crop => change({...selection,crop})} />}
      {selection.crop && <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
        {(['x', 'y', 'w', 'h'] as const).map(key => <label key={key}>{key.toUpperCase()} <input type="number" min={0} step={2}
          aria-label={'Crop ' + key} required disabled={busy} value={selection.crop![key]} style={{ width: 76 }}
          onChange={e => cropField(key, Number(e.target.value))} /></label>)}
      </div>}
      <div className="panel-h">Audio tracks</div>
      {source.tracks.length === 0 && <span className="sub">No audio tracks</span>}
      {source.tracks.map(track => {
        const current = selection.tracks.find(t => t.index === track.index);
        return <div key={track.index} style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
          <label><input type="checkbox" checked={!!current} disabled={busy} onChange={e => change({ ...selection,
            tracks: e.target.checked ? [...selection.tracks, { index: track.index, gain: 1 }] : selection.tracks.filter(t => t.index !== track.index) })} /> {track.name}</label>
          <input aria-label={track.name + ' gain'} type="range" min={0} max={2} step={.05} value={current?.gain ?? 0} disabled={busy || !current}
            onChange={e => change({ ...selection, tracks: selection.tracks.map(t => t.index === track.index ? { ...t, gain: Number(e.target.value) } : t) })} />
          <span className="sub">{Math.round((current?.gain ?? 0) * 100)}%</span>
          {waveforms && (peaks[track.index] ? <svg className="edit-waveform" viewBox="0 0 768 36" preserveAspectRatio="none" aria-label={track.name+' waveform'} role="img"
            onClick={e=>{const r=e.currentTarget.getBoundingClientRect();seek(Math.min(source.duration,Math.max(0,(e.clientX-r.left)/r.width*source.duration)));}}>
            {peaks[track.index]!.map((p,i,a)=><line key={i} x1={i/a.length*768} x2={i/a.length*768} y1={18-p*18} y2={18+p*18} stroke="currentColor" strokeWidth={768/a.length}/>)}
          </svg> : <span className="sub">{peaks[track.index]===null?'Waveform unavailable':'Loading waveformâ€¦'}</span>)}
        </div>;
      })}
    </>}
    <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
      <label>Format <select value={selection.format} disabled={busy} onChange={e => change({ ...selection, format: e.target.value as EditSelection['format'] })}><option value="mp4">MP4</option><option value="mkv">MKV</option></select></label>
      <label>Quality <select value={selection.quality} disabled={busy} onChange={e => {
        const quality = e.target.value as EditSelection['quality'];
        change({ ...selection, quality, sizeMB: quality === 'size' ? 25 : null });
      }}><option value="best">Best</option><option value="high">High</option><option value="good">Good</option><option value="small">Small</option><option value="size">Target size</option></select></label>
      {selection.quality === 'size' && <label>MB <input type="number" min={.5} max={4000} step="any" value={selection.sizeMB ?? 25} required disabled={busy} onChange={e => change({ ...selection, sizeMB: Number(e.target.value) })} style={{ width: 76 }} /></label>}
      <span className="sub">H.264 · original preserved · mixed audio</span>
    </div>
    {drafts && draftStatus && draftStatus!=='Edits saved' && draftStatus!=='Saved edits restored' && draftStatus!=='Saving editsâ€¦' && <span role="status">{draftStatus}</span>}
    <span className="sub" role="status">{preview ? (previewStatus||'Applying edited previewâ€¦'):'Playback currently shows the original source; edit selections affect the exported file.'}</span>
    {confirmReplace && <div className="callout info" role="group" aria-label="Confirm original replacement">
      <span>Replace this clip with the current edit? The original will be retained for Undo. Shared replays are materialized; their source recordings are retained.</span>
      <button type="submit" data-replace="true" className="btn danger" disabled={busy||!valid||blocked}>Confirm replacement</button>
      <button type="button" className="btn" onClick={()=>setConfirmReplace(false)}>Cancel</button>
    </div>}
    {!valid && <span role="alert">Check the range order, duration, crop and audio settings.</span>}
    {error && <span role="alert">{error}</span>}
    {message && <span role="status">{message}</span>}
    <button type="submit" className="btn pri sm live-export" disabled={!valid || busy || blocked}><Icon name="export" /> {busy ? 'Submitting…' : 'Export as new'}</button>
  </form>;
}

const active = (j: ExportJob) => ['queued', 'running', 'retrying', 'validating'].includes(j.state);

export function EditorJobs({ api, replacements = false }: { api: EditorApi; replacements?: boolean }) {
  const [undoItems,setUndoItems]=useState<import("../bridge/types").ReplacementItem[]>([]);
  const [undoConfirm,setUndoConfirm]=useState<string|null>(null);
  const [jobs, setJobs] = useState<ExportJob[]>([]);
  const [expanded, setExpanded] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    let abort: AbortController | null = null;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const refresh = () => {
      if (timer !== undefined) clearTimeout(timer);
      abort?.abort();
      const request = new AbortController(); abort = request;
      void api.jobs(request.signal).then(items => {
        if (!alive || request.signal.aborted) return;
        setJobs(items); setError(null);
        if(replacements && !items.some(active)) void api.replacements(request.signal).then(list=>{
          if(alive&&!request.signal.aborted)setUndoItems(list);
        },()=>{});
        if (items.some(active)) timer = setTimeout(refresh, 750);
      }, reason => {
        if (alive && !request.signal.aborted) setError(toErrorInfo(reason).message);
      });
    };
    const stop = api.subscribe(refresh);
    refresh();
    return () => { alive = false; abort?.abort(); if (timer !== undefined) clearTimeout(timer); stop(); };
  }, [api,replacements]);
  if (!jobs.length && !error && !undoItems.length) return null;
  const count = jobs.filter(active).length;
  return <div className="panel-c" style={{ margin: '0 8px 6px', padding: 6 }}>
    <button className="btn ghost sm" type="button" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>Media jobs · {count} active · {jobs.length} total</button>
    {error && <span role="alert">{error}</span>}
    {(expanded || count > 0) && <div style={{ maxHeight: 120, overflow: 'auto' }}>
      {expanded && undoItems.length>0 && <div className="sub">Backups are kept until you explicitly manage them; no automatic deletion.</div>}
      {expanded && undoItems.map(r=><div key={r.id} className="row">
        <span>{r.name} · {r.state==="needsAttention"?"Recovery needs attention":r.state==="indexPending"?"Index refresh pending":r.state==="restored"?"Restored":"Original retained"} · {(r.retainedBytes/1048576).toFixed(1)} MiB retained</span>
        {r.canUndo && (undoConfirm===r.id ? <><button type="button" className="btn danger sm" onClick={()=>{setUndoConfirm(null);void api.undoReplacement(r.id).catch(e=>setError(toErrorInfo(e).message));}}>Restore original</button><button type="button" className="btn sm" onClick={()=>setUndoConfirm(null)}>Cancel</button></> :
        <button type="button" className="btn sm" onClick={()=>setUndoConfirm(r.id)}>Undo replacement</button>)}
      </div>)}
      {jobs.filter(j => expanded || active(j)).map(j => <div key={j.id} style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
        <span>{j.name}</span><span className="sub">{j.state}</span>{j.progress !== null && <progress max={1} value={j.progress} />}
        {j.message && <span role="status">{j.message}</span>}
        {j.share && j.state === 'completed' && <button type="button" className="btn sm" onClick={() => void api.copyShare(j.id).then(() => setError(null)).catch(reason => setError(toErrorInfo(reason).message))}>Copy to clipboard</button>}
        {active(j) && <button type="button" className="btn sm" onClick={() => void api.cancel(j.id).catch(reason => setError(toErrorInfo(reason).message))}>Cancel</button>}
      </div>)}
    </div>}
  </div>;
}
