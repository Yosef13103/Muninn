// Explicit two-language gate: consume the exact native WebBridgeSession output.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createLoader, fakePort } from './tests/support.mjs';
const fixture=JSON.parse(await readFile(process.argv[2],'utf8'));
const fixed=JSON.parse(fixture.fixedWire);
const legacy=JSON.parse(fixture.legacyWire);
const loader=await createLoader();
try {
  const {createBridgeClient}=await loader.load('/src/bridge/client.ts');
  const {parseResponse,parseResult}=await loader.load('/src/bridge/schema.ts');
  assert.throws(()=>parseResponse(legacy),{message:'response.result: expected object'});
  const actual=parseResult('editor.waveform',parseResponse(fixed).result);
  assert.deepEqual(actual.peaks,legacy.result);
  assert.ok(actual.peaks.some(p=>p>.05));
  const port=fakePort(), client=createBridgeClient(port);
  const errors=[];
  client.onProtocolError(detail=>errors.push(detail));
  const bad=client.request('editor.waveform',{id:'m_fixture',index:1});
  port.emit({...legacy,id:port.posted.at(-1).id});
  await assert.rejects(bad,e=>e.code==='invalid_response');
  assert.deepEqual(errors,['editor.waveform: response.result: expected object']);
  const good=client.request('editor.waveform',{id:'m_fixture',index:1});
  port.emit({...fixed,id:port.posted.at(-1).id});
  assert.deepEqual(await good,actual);
  assert.equal(errors.length,1);
  const malformed=client.request('editor.waveform',{id:'m_fixture',index:1});
  port.reply(port.posted.at(-1).id,{peaks:[1.1]});
  await assert.rejects(malformed,e=>e.code==='invalid_response');
  assert.equal(errors.at(-1),'editor.waveform: editor.waveform.peaks[0]: expected 0..1');
  client.dispose();
  console.log('Native-to-TypeScript waveform wire contract: PASS; legacy envelope rejection reproduced; malformed peaks still rejected.');
} finally {await loader.close();}
