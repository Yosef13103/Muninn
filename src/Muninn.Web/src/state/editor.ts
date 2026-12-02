import type { BridgeClient } from '../bridge/client';
import type { EditSelection, EditSource, ExportJob, EditDraft } from '../bridge/types';

export interface EditorApi {
  importClip(): Promise<boolean>;
  inspect(id: string, signal?: AbortSignal): Promise<EditSource>;
  readDraft(id:string, signal?:AbortSignal):Promise<EditDraft>;
  waveform(id:string,index:number,signal?:AbortSignal):Promise<number[]>;
  preview(id:string,selection:EditSelection|null):Promise<void>;
  resetViewport(id:string):Promise<void>;
  fullscreen(enabled:boolean):Promise<boolean>;
  saveDraft(selection:EditSelection, revision:string|null, position:number):Promise<EditDraft>;
  submit(selection: EditSelection, share?: boolean): Promise<ExportJob>;
  replace(selection: EditSelection): Promise<ExportJob>;
  replacements(signal?: AbortSignal): Promise<import("../bridge/types").ReplacementItem[]>;
  undoReplacement(id: string): Promise<ExportJob>;
  copyShare(id: string): Promise<void>;
  jobs(signal?: AbortSignal): Promise<ExportJob[]>;
  cancel(id: string): Promise<void>;
  subscribe(listener: () => void): () => void;
  registerLeaveGuard(guard:()=>Promise<boolean>):()=>void;
  prepareLeave():Promise<boolean>;
}

export function createEditorApi(client: BridgeClient): EditorApi {
  const listeners = new Set<() => void>();
  const notify = () => { for (const listener of listeners) listener(); };
  let leaveGuard:(()=>Promise<boolean>)|null=null;
  let leaving:Promise<boolean>|null=null;
  return {
    registerLeaveGuard(guard){leaveGuard=guard;return()=>{if(leaveGuard===guard)leaveGuard=null;};},
    prepareLeave(){
      if(leaving)return leaving;
      if(!leaveGuard)return Promise.resolve(true);
      const attempt=Promise.resolve().then(leaveGuard).catch(()=>false);
      leaving=attempt;
      void attempt.finally(()=>{if(leaving===attempt)leaving=null;});
      return attempt;
    },
    async importClip() { const result = await client.request('library.import', {}); notify(); return result.queued; },
    inspect: (id, signal) => client.request('editor.inspect', { id }, signal ? { signal } : {}),
    preview:async(id,selection)=>{await client.request('playback.edit',{id,selection})},
    fullscreen:async enabled=>(await client.request('window.fullscreen',{enabled})).enabled,
    resetViewport:async id=>{await client.request('playback.resetViewport',{id})},
    waveform:async(id,index,signal)=>(await client.request('editor.waveform',{id,index},signal?{signal,timeoutMs:50000}:{timeoutMs:50000})).peaks,
    readDraft:(id,signal)=>client.request('editor.readDraft',{id},signal?{signal}:{}),
    saveDraft:(selection,revision,position)=>client.request('editor.saveDraft',{selection,revision,position}),
    async submit(selection, share = false) {
      const result = await client.request(share ? 'editor.share' : 'editor.export', selection);
      notify();
      return result;
    },
    async replace(selection) { const job = await client.request('editor.replace',selection); notify(); return job; },
    async replacements(signal) { return (await client.request('editor.replacements',{},signal?{signal}:{})).items; },
    async undoReplacement(id) { const job = await client.request('editor.undoReplacement',{id}); notify(); return job; },
    async copyShare(id) { await client.request('editor.copyShare', { id }); },
    async jobs(signal) {
      return (await client.request('editor.jobs', {}, signal ? { signal } : {})).items;
    },
    async cancel(id) {
      await client.request('editor.cancel', { id });
      notify();
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => { listeners.delete(listener); };
    },
  };
}
