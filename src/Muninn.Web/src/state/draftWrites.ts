// Single editor session: serialize optimistic writes and flush the latest
// selection before leaving. No periodic writes for the playback clock alone.
import type { EditSelection, EditDraft } from '../bridge/types';
export const draftKey=(s:EditSelection)=>JSON.stringify([s.ranges,s.crop,s.tracks]);
export function createDraftWrites(save:(s:EditSelection,r:string|null,p:number)=>Promise<EditDraft>){
  let revision:string|null=null, baseline:string|null=null, position:number|null=null;
  let tail:Promise<void>=Promise.resolve();
  return {
    reset(r:string|null,s:EditSelection,p:number|null){revision=r;baseline=draftKey(s);position=p;},
    flush(s:EditSelection,p:number,includePosition=false){
      const operation=tail.then(async()=>{
        if(baseline===null)throw new Error('Draft unavailable. Reload before saving.');
        const key=draftKey(s);
        if(key===baseline&&(!includePosition||revision===null||position===p))return {revision,key,position};
        const result=await save(s,revision,p);
        revision=result.revision;baseline=key;position=result.position;
        return {revision,key,position};
      });
      tail=operation.then(()=>{},()=>{});
      return operation;
    }
  };
}
