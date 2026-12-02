import assert from 'node:assert/strict';
import { after, before, describe, test } from 'node:test';
import {
  autoRespond,
  clip,
  createLoader,
  fakePort,
  flush,
  page,
  recording,
  snapshot,
} from './support.mjs';

describe('application store', () => {
  let loader;
  let createBridgeClient;
  let createAppStore;

  before(async () => {
    loader = await createLoader();
    ({ createBridgeClient } = await loader.load('/src/bridge/client.ts'));
    ({ createAppStore } = await loader.load('/src/state/store.ts'));
  });
  after(() => loader.close());

  async function start(handlers) {
    const port = fakePort();
    autoRespond(port, handlers);
    const store = createAppStore(createBridgeClient(port), { searchDelayMs: 0 });
    store.start();
    await flush();
    return { port, store };
  }

  test('reports unavailable without a host and shows no data', () => {
    const store = createAppStore(createBridgeClient(null));
    store.start();
    const state = store.getState();
    assert.equal(state.connection, 'unavailable');
    assert.equal(state.recording, null);
    assert.deepEqual(state.page.items, []);
    store.dispose();
  });

  test('announces readiness, takes a snapshot and loads the first page', async () => {
    const { port, store } = await start();
    assert.equal(port.calls('ui.ready').length, 1);
    assert.equal(port.calls('app.snapshot').length, 1);
    assert.deepEqual(port.calls('library.page')[0].params, {
      offset: 0,
      limit: 60,
      query: '',
      sort: 'newest',
      favorite: false,
      filter: 'all',
      filterValue: '',
    });
    assert.equal(store.getState().connection, 'ready');
    assert.equal(store.getState().page.items.length, 1);
    store.dispose();
  });

  test('does not call methods the host does not advertise', async () => {
    const { port, store } = await start({
      'app.snapshot': (m, p) => p.reply(m.id, snapshot({ capabilities: ['app.snapshot'] })),
    });
    store.windowCommand('window.close');
    assert.equal(port.calls('library.page').length, 0);
    assert.equal(port.calls('window.close').length, 0);
    assert.equal(store.getState().page.status, 'unsupported');
    store.dispose();
  });

  test('keeps a newer event over an older snapshot', async () => {
    const { store } = await start({
      'app.snapshot': (m, p) => {
        p.emit({
          v: 1,
          event: 'recording.changed',
          revision: 9,
          data: { recording: recording({ mode: 'gameTriggered', running: true }) },
        });
        p.reply(m.id, snapshot({ revision: 2 }));
      },
    });
    assert.equal(store.getState().recording.mode, 'gameTriggered');
    store.dispose();
  });

  test('cancels a superseded search and ignores its reply', async () => {
    const held = [];
    const { port, store } = await start({
      'library.page': (m, p) => {
        if (m.params.query === 'old') held.push(m);
        else p.reply(m.id, page({ items: [clip({ title: `result:${m.params.query}` })] }));
      },
    });
    store.setQuery('old');
    await flush();
    store.setQuery('new');
    await flush();
    assert.equal(port.calls('request.cancel')[0].params.id, held[0].id);
    port.reply(held[0].id, page({ items: [clip({ title: 'result:old' })] }));
    await flush();
    assert.equal(store.getState().page.items[0].title, 'result:new');
    store.dispose();
  });

  test('changes exact library filter and resets pagination', async () => {
    const { port, store } = await start();
    store.setOffset(60);
    store.setLibraryFilter('tag', 'Boss');
    await flush();
    const request = port.calls('library.page').at(-1);
    assert.equal(request.params.offset, 0);
    assert.equal(request.params.filter, 'tag');
    assert.equal(request.params.filterValue, 'Boss');
    store.setLibraryFilter('combined');
    await flush();
    assert.equal(port.calls('library.page').at(-1).params.filterValue, '');
    store.setQuery('previous');
    store.setFavorite(true);
    await flush();
    const before = port.calls('library.page').length;
    store.setLibraryFilter('folder', '00000000-0000-0000-0000-000000000001', {favorite: false});
    await flush();
    assert.equal(port.calls('library.page').length, before + 1);
    const next = port.calls('library.page').at(-1).params;
    assert.equal(next.filter, 'folder');
    assert.equal(next.query, '');
    assert.equal(next.favorite, false);
    store.dispose();
  });

  test('clears results when a load fails', async () => {
    const { store } = await start({
      'library.page': (m, p) => {
        if (m.params.favorite) p.fail(m.id, 'unavailable', 'Synthetic failure');
        else p.reply(m.id, page());
      },
    });
    store.setFavorite(true);
    await flush();
    const state = store.getState().page;
    assert.equal(state.status, 'error');
    assert.equal(state.error.code, 'unavailable');
    assert.deepEqual(state.items, []);
    store.dispose();
  });

  test('refetches after invalidation and flags persistently stale data', async () => {
    const { port, store } = await start();
    port.emit({ v: 1, event: 'library.invalidated', revision: 50, data: {} });
    await flush(10);
    assert.equal(port.calls('app.snapshot').length, 2);
    // Initial load, then one load plus one bounded retry for the stale revision.
    assert.equal(port.calls('library.page').length, 3);
    assert.equal(store.getState().page.stale, true);
    store.dispose();
  });

  test('strips thumbnails unless the capability is advertised', async () => {
    const { store } = await start({
      'library.page': (m, p) =>
        p.reply(m.id, page({ items: [clip({ thumbnailUrl: 'https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/480.jpg' })] })),
    });
    assert.equal(store.getState().page.items[0].thumbnailUrl, null);
    store.dispose();
  });

  test('disposal stops listening and settles requests', () => {
    const port = fakePort();
    const store = createAppStore(createBridgeClient(port));
    store.start();
    store.dispose();
    assert.equal(port.listeners.size, 0);
  });
  test('protocol recovery keeps occlusion until a verified refresh succeeds', async () => {
    let fail = false;
    const {port,store}=await start({'app.snapshot':(m,p)=>fail?p.fail(m.id,'unavailable','Fixture failure'):p.reply(m.id,snapshot())});
    port.emit('bad wire');
    assert.ok(store.getState().protocolIssue);
    fail=true; store.refresh(); await flush();
    assert.ok(store.getState().protocolIssue);
    fail=false; store.refresh(); await flush();
    assert.equal(store.getState().protocolIssue,null);
    store.dispose();
  });
});
