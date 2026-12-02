import assert from 'node:assert/strict';
import { after, before, describe, test } from 'node:test';
import { clip, createLoader, fakePort, page, recording, snapshot } from './support.mjs';

describe('bridge client', () => {
  let loader;
  let createBridgeClient;
  let hostPort;

  before(async () => {
    loader = await createLoader();
    ({ createBridgeClient, hostPort } = await loader.load('/src/bridge/client.ts'));
  });
  after(() => loader.close());

  const query = (over = {}) => ({ offset: 0, limit: 10, query: '', sort: 'newest', favorite: false, filter: 'all', filterValue: '', ...over });
  const rejectsWith = (promise, code) => assert.rejects(promise, (error) => error.code === code);

  test('correlates replies by id, in any order, with bounded unique ids', async () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    const first = client.request('app.snapshot', {});
    const second = client.request('library.page', query());
    const [a, b] = port.posted;
    assert.match(a.id, /^[A-Za-z0-9_-]{1,80}$/);
    assert.notEqual(a.id, b.id);
    assert.deepEqual(Object.keys(a).sort(), ['id', 'method', 'params', 'v']);
    port.reply(b.id, page());
    port.reply(a.id, snapshot({ revision: 7 }));
    assert.equal((await first).revision, 7);
    assert.equal((await second).items.length, 1);
    assert.equal(client.pendingCount(), 0);
    client.dispose();
  });

  test('surfaces structured host errors', async () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    const request = client.request('app.snapshot', {});
    port.fail(port.posted[0].id, 'unavailable', 'Synthetic failure');
    await assert.rejects(request, (error) => error.code === 'unavailable' && error.origin === 'host');
    client.dispose();
  });

  test('rejects replies that break the schema', async () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    const unknownProperty = client.request('app.snapshot', {});
    port.reply(port.posted[0].id, { ...snapshot(), extra: true });
    await rejectsWith(unknownProperty, 'invalid_response');
    const badClip = client.request('library.page', query());
    port.reply(port.posted[1].id, page({ items: [clip({ capturedAt: 'yesterday' })] }));
    await rejectsWith(badClip, 'invalid_response');
    client.dispose();
  });

  test('drops thumbnail URLs outside the scoped host', async () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    const urls = [
      'https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/480.jpg',
      'file:///C:/private.png',
      'https://muninn.local.example.com/a',
      'https://user@muninn.local/a',
      'data:image/png;base64,AAAA',
    ];
    const request = client.request('library.page', query());
    port.reply(
      port.posted[0].id,
      page({ total: urls.length, items: urls.map((thumbnailUrl, i) => clip({ id: `c${i}`, thumbnailUrl })) }),
    );
    const result = await request;
    assert.deepEqual(
      result.items.map((item) => item.thumbnailUrl),
      ['https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/480.jpg', null, null, null, null],
    );
    client.dispose();
  });

  test('validates parameters before sending', async () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    await rejectsWith(client.request('library.page', query({ limit: 101 })), 'invalid_request');
    await rejectsWith(client.request('library.page', query({ offset: -1 })), 'invalid_request');
    await rejectsWith(client.request('library.page', query({ query: 'x'.repeat(129) })), 'invalid_request');
    await rejectsWith(client.request('app.snapshot', { extra: 1 }), 'invalid_request');
    await rejectsWith(client.request('playback.start', {}), 'invalid_request');
    assert.equal(port.posted.length, 0);
    client.dispose();
  });

  test('cancels only its own pending request and ignores the late reply', async () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    const abort = new AbortController();
    const request = client.request('app.snapshot', {}, { signal: abort.signal });
    const target = port.posted[0].id;
    abort.abort();
    await rejectsWith(request, 'cancelled');
    const [cancel] = port.calls('request.cancel');
    assert.deepEqual(cancel.params, { id: target });
    assert.notEqual(cancel.id, target);
    port.reply(target, snapshot());
    assert.equal(client.pendingCount(), 0);
    client.dispose();
  });

  test('times out and bounds outstanding requests', async () => {
    const port = fakePort();
    const client = createBridgeClient(port, { maxPending: 1, timeoutMs: 5 });
    const slow = client.request('app.snapshot', {});
    await rejectsWith(client.request('app.snapshot', {}), 'too_many_requests');
    await rejectsWith(slow, 'timeout');
    assert.equal(port.calls('request.cancel').length, 1);
    client.dispose();
  });

  test('delivers only valid, increasing events', () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    const seen = [];
    const problems = [];
    client.subscribe((event) => seen.push(event.revision));
    client.onProtocolError((detail) => problems.push(detail));
    const changed = (revision) => ({ v: 1, event: 'recording.changed', revision, data: { recording: recording() } });
    port.emit(changed(4));
    port.emit(changed(4));
    port.emit(changed(3));
    port.emit({ v: 1, event: 'unknown.event', revision: 8, data: {} });
    port.emit('not an object');
    port.emit({ v: 1, event: 'library.invalidated', revision: 5, data: {} });
    assert.deepEqual(seen, [4, 5]);
    assert.equal(problems.length, 2);
    client.dispose();
  });

  test('dispose rejects pending work and removes the listener', async () => {
    const port = fakePort();
    const client = createBridgeClient(port);
    const request = client.request('app.snapshot', {});
    client.dispose();
    await rejectsWith(request, 'disposed');
    assert.equal(port.listeners.size, 0);
    assert.equal(port.calls('request.cancel').length, 1);
    await rejectsWith(client.request('app.snapshot', {}), 'disposed');
  });

  test('never invents a transport', async () => {
    assert.equal(hostPort({}), null);
    const client = createBridgeClient(null);
    assert.equal(client.available, false);
    await rejectsWith(client.request('app.snapshot', {}), 'transport_unavailable');
  });
});
