import assert from 'node:assert/strict';
import { after, before, describe, test } from 'node:test';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createLoader } from './support.mjs';

describe('editor export bindings', () => {
  let loader, initialSelection, validSelection, parseParams, parseResult, createEditorApi, ClipActions;
  const source = { duration: 6, width: 640, height: 360, tracks: [{ index: 1, name: 'Mic', channels: 1 }, { index: 2, name: 'Game', channels: 2 }] };
  before(async () => {
    loader = await createLoader();
    ({ initialSelection, validSelection } = await loader.load('/src/components/EditorPanel.tsx'));
    ({ ClipActions } = await loader.load('/src/components/ClipView.tsx'));
    ({ parseParams, parseResult } = await loader.load('/src/bridge/schema.ts'));
    ({ createEditorApi } = await loader.load('/src/state/editor.ts'));
  });
  after(() => loader.close());
  test('initial editor state comes only from verified source metadata', () => {
    const selection = initialSelection('m_a', source);
    assert.deepEqual(selection.ranges, [{ start: 0, end: 6 }]);
    assert.deepEqual(selection.tracks, [{ index: 1, gain: 1 }, { index: 2, gain: 1 }]);
    assert.equal(validSelection(source, selection), true);
    assert.deepEqual(parseParams('editor.export', selection), selection);
    assert.throws(() => parseParams('editor.export', { ...selection, source: 'C:/private.mp4' }));
  });
  test('reject overlapping ranges, odd or out-of-bounds crop, forged tracks, invalid gain and size', () => {
    const s = initialSelection('m_a', source);
    for (const patch of [
      { ranges: [{start: 1,end: 3},{start: 2,end: 4}] },
      { ranges: [{start: 0,end: 7}] },
      { crop: {x: 1,y: 0,w: 100,h: 100} },
      { crop: {x: 0,y: 0,w: 642,h: 360} },
      { tracks: [{index: 3,gain: 1}] },
      { tracks: [{index: 1,gain: 3}] },
      { quality: 'size', sizeMB: 5000 },
    ]) assert.equal(validSelection(source, {...s,...patch}), false);
    assert.equal(validSelection(source, {...s,ranges:[{start:0,end:1},{start:3,end:4}],crop:{x:10,y:12,w:620,h:336}}), true);
  });
  test('real editor capability enables the primary action and uses the exact form', () => {
    const enabled = renderToStaticMarkup(createElement(ClipActions,{enabled:true,editing:true,ready:true}));
    assert.match(enabled, /form="muninn-edit-export"/);
    assert.match(enabled, /type="submit"/);
    const pending = renderToStaticMarkup(createElement(ClipActions,{enabled:true,editing:true,ready:false}));
    assert.match(pending, /type="submit"[^>]*disabled/);
  });
  test('submission, job status and cancellation pass through the bridge without invented success', async () => {
    const calls = [];
    const job = { id:'1234567890abcdef1234567890abcdef', name:'output.mp4', state:'queued', progress:null, message:null, share:false };
    const api = createEditorApi({ async request(method, params) {
      calls.push([method,parseParams(method,params)]);
      const value = method === 'editor.inspect' ? source : (method === 'editor.export' || method === 'editor.share') ? job : method === 'editor.jobs' ? {items:[job]} : {};
      return parseResult(method,value);
    } });
    let changed = 0;
    const off = api.subscribe(() => changed++);
    assert.deepEqual(await api.inspect('m_a'),source);
    assert.deepEqual(await api.submit(initialSelection('m_a',source)),job);
    assert.deepEqual(await api.jobs(),[job]);
    await api.cancel(job.id);
    await api.submit(initialSelection('m_a',source), true);
    await api.copyShare(job.id);
    assert.equal(changed,3);
    off();
    assert.deepEqual(calls.map(c => c[0]), ['editor.inspect','editor.export','editor.jobs','editor.cancel','editor.share','editor.copyShare']);
  });
  test('timeline range gestures preserve duration, ordering and snapping', async () => {
    const { dragRange } = await loader.load('/src/components/EditTimeline.tsx');
    const r=[{start:0,end:1},{start:2,end:3},{start:4,end:5}];
    assert.deepEqual(dragRange(r,1,'move',10,6,[],0),[{start:0,end:1},{start:3,end:4},{start:4,end:5}]);
    assert.deepEqual(dragRange(r,1,'start',-.95,6,[1],.1),[{start:0,end:1},{start:1,end:3},{start:4,end:5}]);
    assert.equal(dragRange(r,1,'end',-10,6,[],0)[1].end,2.05);
    assert.deepEqual(r,[{start:0,end:1},{start:2,end:3},{start:4,end:5}]);
  });
  test('crop gestures stay in even source coordinates', async () => {
    const {dragCrop}=await loader.load('/src/components/CropEditor.tsx');
    const c={x:10,y:20,w:100,h:80};
    assert.deepEqual(dragCrop(c,'move',900,-100,640,360),{x:540,y:0,w:100,h:80});
    assert.deepEqual(dragCrop(c,'nw',200,200,640,360),{x:108,y:98,w:2,h:2});
    assert.deepEqual(dragCrop(c,'se',5,7,640,360),{x:10,y:20,w:106,h:88});
  });
});

test('draft flush serializes optimistic writes and preserves playhead without repeated unchanged saves', async () => {
  const loader=await createLoader();
  try {
    const {createDraftWrites}=await loader.load('/src/state/draftWrites.ts');
    const calls=[];
    const writer=createDraftWrites(async(s,r,p)=>{calls.push([s,r,p]);return {revision:'r'+calls.length,selection:s,position:p};});
    const base={id:'m_a',ranges:[{start:0,end:6}],crop:null,tracks:[],format:'mp4',quality:'high',sizeMB:null};
    writer.reset(null,base,null);
    await writer.flush(base,1,true);
    assert.equal(calls.length,0);
    const a={...base,ranges:[{start:1,end:6}]},b={...base,ranges:[{start:2,end:6}]};
    await Promise.all([writer.flush(a,1),writer.flush(b,2,true)]);
    assert.deepEqual(calls.map(c=>c.slice(1)),[[null,1],['r1',2]]);
    await writer.flush(b,3,true);
    await writer.flush(b,3,true);
    assert.equal(calls.length,3);
    assert.deepEqual(calls[2].slice(1),['r2',3]);
  } finally {await loader.close();}
});

test('leave guard coalesces overlapping transitions and propagates refused save',async()=>{
  const loader=await createLoader();
  try{
    const {createEditorApi}=await loader.load('/src/state/editor.ts');
    const api=createEditorApi({});
    let count=0, release;
    const off=api.registerLeaveGuard(()=>{count++;return new Promise(r=>release=r);});
    const a=api.prepareLeave(), b=api.prepareLeave();
    await Promise.resolve();
    assert.equal(count,1);
    release(false);
    assert.equal(await a,false);assert.equal(await b,false);
    off();
    assert.equal(await api.prepareLeave(),true);
  }finally{await loader.close();}
});