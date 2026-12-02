// Playback regression checks. Needs only installed dependencies (Vite transpiles the sources).
// Run from src/Muninn.Web:  node --test tests/playback.check.mjs
import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createServer } from 'vite';

const server = await createServer({
  root: fileURLToPath(new URL('..', import.meta.url)),
  appType: 'custom',
  logLevel: 'silent',
  server: { middlewareMode: true, hmr: false },
  optimizeDeps: { noDiscovery: true, include: [] },
  esbuild: { jsx: 'automatic' },
});
const load = (path) => server.ssrLoadModule(path);
const { parseParams, parseResult } = await load('/src/bridge/schema.ts');
const { createPlaybackController } = await load('/src/state/playback.ts');
const { computeLayout, hiddenLayout } = await load('/src/lib/geometry.ts');
const { bindSurface } = await load('/src/lib/surface.ts');
const { ClipView } = await load('/src/components/ClipView.tsx');
const { initialState } = await load('/src/state/store.ts');
const { initialUi } = await load('/src/state/ui.ts');
after(() => server.close());

const SESSION = ['playback.open', 'playback.state', 'playback.layout', 'playback.close'];

const media = (id, extra = {}) => ({
  id,
  status: 'ready',
  paused: true,
  positionSeconds: 0,
  durationSeconds: 60,
  volume: 80,
  muted: false,
  error: null,
  ...extra,
});
const visible = (x = 10) => ({
  x,
  y: 20,
  width: 640,
  height: 360,
  viewportWidth: 1280,
  viewportHeight: 720,
  hidden: false,
});
const hidden = { x: 0, y: 0, width: 0, height: 0, viewportWidth: 1280, viewportHeight: 720, hidden: true };
const settle = () => new Promise((resolve) => setImmediate(resolve));

function harness(can = () => true, options = {}) {
  const calls = [];
  const client = {
    request(method, params) {
      let resolve;
      let reject;
      const promise = new Promise((yes, no) => {
        resolve = yes;
        reject = no;
      });
      calls.push({ method, params, resolve, reject });
      return promise;
    },
  };
  const pending = new Map();
  const delays = [];
  let handle = 0;
  const timers = {
    set(run, delay) {
      delays.push(delay);
      pending.set(++handle, run);
      return handle;
    },
    clear: (id) => pending.delete(id),
  };
  const controller = createPlaybackController(client, can, { timers, ...options });
  return {
    controller,
    delays,
    pending,
    of: (method) => calls.filter((call) => call.method === `playback.${method}`),
    calls,
    fire() {
      const runs = [...pending.values()];
      pending.clear();
      for (const run of runs) run();
    },
    async openReady(id = 'a', extra = {}) {
      controller.open(id);
      this.of('open').at(-1).resolve(media(id, extra));
      await settle();
    },
  };
}

test('playback state schema is exact and bounded', () => {
  assert.deepEqual(parseResult('playback.state', media('a')), media('a'));
  for (const bad of [
    { extra: 1 },
    { volume: 101 },
    { volume: -1 },
    { positionSeconds: -1 },
    { durationSeconds: Number.POSITIVE_INFINITY },
    { status: 'playing' },
    { paused: 1 },
    { id: '' },
  ]) {
    assert.throws(() => parseResult('playback.open', { ...media('a'), ...bad }), { name: 'SchemaError' });
  }
  const { muted: _muted, ...missing } = media('a');
  assert.throws(() => parseResult('playback.command', missing), { name: 'SchemaError' });
  assert.throws(() => parseResult('playback.close', { id: 'a' }), { name: 'SchemaError' });
});

test('playback params reject invalid geometry, actions, values and extras', () => {
  const layout = (extra) => () => parseParams('playback.layout', { id: 'a', ...visible(), ...extra });
  assert.doesNotThrow(layout({}));
  assert.doesNotThrow(() => parseParams('playback.layout', { id: 'a', ...hidden }));
  for (const bad of [{ width: 0 }, { x: -1 }, { x: 1.5 }, { x: 700 }, { height: 701 }, { path: 'x' }]) {
    assert.throws(layout(bad), { name: 'SchemaError' });
  }
  const command = (action, value, extra = {}) => () =>
    parseParams('playback.command', { id: 'a', action, value, ...extra });
  assert.doesNotThrow(command('seek', 1.5));
  assert.doesNotThrow(command('volume', 100));
  assert.doesNotThrow(command('stepForward', null));
  for (const bad of [
    command('seek', null),
    command('seek', Number.NaN),
    command('volume', 101),
    command('play', 1),
    command('eject', null),
    command('play', null, { path: 'x' }),
  ]) {
    assert.throws(bad, { name: 'SchemaError' });
  }
  assert.throws(() => parseParams('playback.open', { id: 'a', path: 'x' }), { name: 'SchemaError' });
});

test('geometry rounds inward and hides anything cut off', () => {
  const viewport = { width: 1280, height: 720, offsetLeft: 0, offsetTop: 0, scale: 1 };
  const box = { left: 10.4, top: 20.6, right: 650.9, bottom: 380.2 };
  assert.deepEqual(computeLayout(box, viewport), { ...visible(11), y: 21, width: 639, height: 359 });
  assert.equal(computeLayout({ ...box, top: -10 }, viewport).hidden, true);
  assert.equal(computeLayout({ ...box, right: 1300 }, viewport).hidden, true);
  assert.equal(computeLayout(box, viewport, [{ left: 0, top: 0, right: 600, bottom: 720 }]).hidden, true);
  assert.equal(computeLayout({ ...box, right: box.left }, viewport).hidden, true);
  const zoomed = computeLayout(
    { left: 110, top: 60, right: 210, bottom: 110 },
    { ...viewport, offsetLeft: 100, offsetTop: 50, scale: 2 },
  );
  assert.deepEqual([zoomed.x, zoomed.y, zoomed.width, zoomed.height], [20, 20, 200, 100]);
  const gone = hiddenLayout({ ...viewport, width: 0, height: 0 });
  assert.deepEqual([gone.viewportWidth, gone.viewportHeight, gone.hidden], [1, 1, true]);
});

test('nothing opens unless every session capability is advertised', () => {
  for (const missing of SESSION) {
    const h = harness((capability) => capability !== missing);
    h.controller.open('a');
    assert.equal(h.calls.length, 0, missing);
  }
});

test('a replaced open is ignored and late old-id calls cannot touch new media', async () => {
  const h = harness();
  h.controller.open('a');
  h.controller.open('b');
  h.of('open')[0].resolve(media('a'));
  await settle();
  assert.deepEqual(h.of('close').map((call) => call.params.id), ['a', 'a']);
  assert.equal(h.controller.getState().id, 'b');
  assert.equal(h.controller.getState().phase, 'opening');
  h.of('open')[1].resolve(media('b'));
  await settle();
  h.controller.layout('a', visible());
  h.controller.command('a', 'play');
  h.controller.close('a');
  assert.equal(h.of('layout').length + h.of('command').length, 0);
  assert.equal(h.controller.getState().media.id, 'b');
});

test('reopening the same clip is not closed by its stale first reply', async () => {
  const h = harness();
  h.controller.open('a');
  h.controller.close('a');
  h.controller.open('a');
  h.of('open')[0].resolve(media('a', { positionSeconds: 9 }));
  await settle();
  assert.equal(h.of('close').length, 1);
  assert.equal(h.controller.getState().media, null);
  h.of('open')[1].resolve(media('a'));
  await settle();
  assert.equal(h.controller.getState().phase, 'active');
});

test('layouts coalesce, hiding is immediate, rejected geometry stays hidden', async () => {
  const h = harness();
  h.controller.open('a');
  h.controller.layout('a', visible(10));
  assert.equal(h.of('layout').length, 0);
  h.of('open')[0].resolve(media('a'));
  await settle();
  for (const x of [11, 12, 13]) h.controller.layout('a', visible(x));
  assert.equal(h.of('layout').length, 1);
  h.of('layout')[0].resolve({});
  await settle();
  assert.equal(h.of('layout').length, 2);
  assert.equal(h.of('layout')[1].params.x, 13);
  h.controller.layout('a', hidden);
  h.controller.layout('a', hidden);
  assert.equal(h.of('layout').length, 3);
  assert.equal(h.of('layout')[2].params.hidden, true);
  h.of('layout')[1].resolve({});
  await settle();
  h.controller.layout('a', visible(13));
  assert.equal(h.of('layout').length, 4);
  h.of('layout')[3].reject(new Error('rejected'));
  await settle();
  assert.equal(h.of('layout').length, 5);
  assert.equal(h.of('layout')[4].params.hidden, true);
  h.controller.layout('a', visible(13));
  assert.equal(h.of('layout').length, 5);
  h.controller.layout('a', visible(14));
  assert.equal(h.of('layout').length, 6);
});

test('polling runs only while visible, one at a time, never faster than 4 Hz', async () => {
  const h = harness(() => true, { pollMs: 1 });
  await h.openReady('a', { paused: false });
  assert.equal(h.pending.size, 0);
  h.controller.layout('a', visible());
  assert.equal(h.pending.size, 1);
  h.fire();
  h.controller.layout('a', visible(11));
  assert.equal(h.pending.size, 0);
  assert.equal(h.of('state').length, 1);
  h.of('state')[0].resolve(media('a', { paused: false }));
  await settle();
  assert.equal(h.pending.size, 1);
  h.controller.layout('a', hidden);
  assert.equal(h.pending.size, 0);
  assert.ok(h.delays.every((delay) => delay >= 250));
});

test('hidden loading reconciles readiness and then stops polling', async () => {
  const h = harness();
  await h.openReady('a', { status: 'loading', durationSeconds: null });
  h.controller.layout('a', hidden);
  assert.equal(h.pending.size, 2); // readiness deadline + one poll
  const firstPoll = [...h.pending.entries()].at(-1);
  h.pending.delete(firstPoll[0]);
  firstPoll[1]();
  h.of('state')[0].resolve(media('a'));
  await settle();
  assert.equal(h.controller.getState().media.status, 'ready');
  assert.equal(h.pending.size, 0);
  h.controller.invalidate('a');
  assert.equal(h.pending.size, 1);
  h.fire();
  h.of('state')[1].resolve(media('a'));
  await settle();
  assert.equal(h.pending.size, 0);
});

test('loading has a hard deadline even without layout or replies', async () => {
  const h = harness();
  await h.openReady('a', { status: 'loading' });
  const deadline = [...h.pending.entries()][0];
  h.pending.delete(deadline[0]);
  deadline[1]();
  assert.equal(h.controller.getState().phase, 'failed');
  assert.equal(h.of('close').length, 1);
  assert.equal(h.pending.size, 0);
});

test('an older poll cannot overwrite a newer command reply', async () => {
  const h = harness();
  await h.openReady('a', { paused: false });
  h.controller.layout('a', visible());
  h.fire();
  h.controller.command('a', 'play');
  h.of('command')[0].resolve(media('a', { paused: false, positionSeconds: 1 }));
  await settle();
  h.of('state')[0].resolve(media('a'));
  await settle();
  assert.equal(h.controller.getState().media.paused, false);
});

test('repeated poll failures, error status and foreign ids close the player', async () => {
  const h = harness();
  await h.openReady('a', { paused: false });
  h.controller.layout('a', visible());
  for (let attempt = 0; attempt < 3; attempt += 1) {
    h.fire();
    h.of('state')[attempt].reject(new Error('gone'));
    await settle();
  }
  assert.equal(h.controller.getState().phase, 'failed');
  assert.equal(h.of('close').length, 1);
  assert.equal(h.pending.size, 0);

  for (const reply of [media('a', { status: 'error', error: 'decode failed' }), media('z')]) {
    const other = harness();
    other.controller.open('a');
    other.of('open')[0].resolve(reply);
    await settle();
    assert.equal(other.controller.getState().phase, 'failed');
    assert.equal(other.controller.getState().media, null);
    assert.equal(other.of('close').length, 1);
  }
});

test('commands are clamped, coalesced and gated by capability and duration', async () => {
  const h = harness();
  await h.openReady();
  h.controller.command('a', 'seek', 90);
  h.controller.command('a', 'seek', 10);
  h.controller.command('a', 'seek', 20);
  h.controller.command('a', 'volume', 150);
  assert.equal(h.of('command').length, 1);
  assert.equal(h.of('command')[0].params.value, 60);
  h.of('command')[0].resolve(media('a'));
  await settle();
  assert.equal(h.of('command')[1].params.value, 20);
  h.of('command')[1].resolve(media('a'));
  await settle();
  assert.deepEqual(h.of('command')[2].params, { id: 'a', action: 'volume', value: 100 });

  const unknown = harness();
  await unknown.openReady('a', { durationSeconds: null });
  unknown.controller.command('a', 'seek', 1);
  assert.equal(unknown.of('command').length, 0);

  const watchOnly = harness((capability) => capability !== 'playback.command');
  await watchOnly.openReady();
  watchOnly.controller.command('a', 'play');
  assert.equal(watchOnly.of('command').length, 0);
});

test('dispose closes the open player', async () => {
  const h = harness();
  await h.openReady();
  h.controller.dispose();
  assert.equal(h.of('close').length, 1);
  assert.equal(h.pending.size, 0);
});

function fakeSurface() {
  const emitter = () => {
    const map = new Map();
    return {
      map,
      addEventListener(type, listener) {
        if (!map.has(type)) map.set(type, new Set());
        map.get(type).add(listener);
      },
      removeEventListener: (type, listener) => map.get(type)?.delete(listener),
      emit(type, event = {}) {
        for (const listener of map.get(type) ?? []) listener(event);
      },
    };
  };
  const element = {
    isConnected: true,
    parentElement: null,
    getBoundingClientRect: () => ({ left: 10, top: 20, right: 650, bottom: 380, width: 640, height: 360 }),
    contains: (node) => node === element,
  };
  const state = { top: element };
  const frames = new Map();
  const timeouts = new Map();
  let handle = 0;
  const doc = {
    ...emitter(),
    visibilityState: 'visible',
    body: {},
    documentElement: {},
    elementFromPoint: () => state.top,
  };
  const view = {
    ...emitter(),
    document: doc,
    innerWidth: 1280,
    innerHeight: 720,
    visualViewport: null,
    getComputedStyle: () => ({ overflowX: 'visible', overflowY: 'visible' }),
    requestAnimationFrame(run) {
      frames.set(++handle, run);
      return handle;
    },
    cancelAnimationFrame: (id) => frames.delete(id),
    setTimeout(run) {
      timeouts.set(++handle, run);
      return handle;
    },
    clearTimeout: (id) => timeouts.delete(id),
    setInterval: () => 1,
    clearInterval: () => undefined,
  };
  const drain = (queue) => {
    const runs = [...queue.values()];
    queue.clear();
    for (const run of runs) run();
  };
  return {
    element,
    state,
    view,
    doc,
    frames,
    frame: () => drain(frames),
    timeout: () => drain(timeouts),
  };
}

test('surface coalesces measurements and hides for overlays, scroll, menus and visibility', () => {
  const s = fakeSurface();
  const sent = [];
  const dispose = bindSurface(s.element, (layout) => sent.push(layout), false, s.view);
  for (let i = 0; i < 3; i += 1) s.view.emit('resize');
  assert.equal(s.frames.size, 1);
  s.frame();
  assert.deepEqual(sent, [visible()]);

  s.state.top = { contains: () => false };
  s.view.emit('resize');
  s.frame();
  assert.equal(sent.at(-1).hidden, true);
  s.state.top = s.element;

  const before = sent.length;
  s.doc.emit('scroll', { target: { contains: () => false } });
  assert.equal(sent.length, before);
  s.doc.emit('scroll', { target: s.doc });
  assert.equal(sent.at(-1).hidden, true);
  s.timeout();
  s.frame();
  assert.equal(sent.at(-1).hidden, false);

  s.doc.emit('contextmenu');
  assert.equal(sent.at(-1).hidden, true);
  s.doc.emit('pointerdown');
  s.frame();
  assert.equal(sent.at(-1).hidden, false);

  s.doc.visibilityState = 'hidden';
  s.doc.emit('visibilitychange');
  assert.equal(sent.at(-1).hidden, true);

  dispose();
  assert.equal(sent.at(-1).hidden, true);
  assert.equal(s.frames.size, 0);
  assert.ok([...s.doc.map.values(), ...s.view.map.values()].every((set) => set.size === 0));
});

test('a blocked surface never reports visible', () => {
  const s = fakeSurface();
  const sent = [];
  const dispose = bindSurface(s.element, (layout) => sent.push(layout), true, s.view);
  s.frame();
  dispose();
  assert.ok(sent.length > 0 && sent.every((layout) => layout.hidden));
});

const clip = {
  id: 'a',
  title: 'Fixture clip',
  game: 'Fixture game',
  capturedAt: '2026-01-01T00:00:00Z',
  durationSeconds: 60,
  sizeBytes: 1,
  favorite: false,
  combined: false,
  tags: [],
  thumbnailUrl: null,
};

function render({ capabilities = [...SESSION, 'playback.command'], view = {}, screen = 'player', overlay = false }) {
  const state = { id: 'a', phase: 'active', media: media('a', { paused: false }), error: null, commandError: null, ...view };
  const playback = {
    getState: () => state,
    subscribe: () => () => undefined,
    open: () => undefined,
    close: () => undefined,
    layout: () => undefined,
    command: () => undefined,
    dispose: () => undefined,
  };
  const app = {
    ...initialState(),
    connection: 'ready',
    capabilities,
    page: { status: 'ready', items: [clip], total: 1, error: null, stale: false },
  };
  const ui = { ...initialUi, screen, selectedClip: clip };
  return renderToStaticMarkup(createElement(ClipView, { app, ui, update: () => undefined, playback, overlay }));
}

const control = (html, label) => {
  const found = html.match(new RegExp(`<(?:button|input)[^>]*aria-label="${label}"[^>]*>`));
  assert.ok(found, `missing control ${label}`);
  return found[0];
};

test('UI keeps the disabled transport when playback is not advertised', () => {
  const html = render({ capabilities: [] });
  assert.match(html, /role="slider"[^>]*aria-disabled="true"/);
  assert.match(html, /Playback is not available yet\./);
  assert.doesNotMatch(html, /aria-label="Previous frame"/);
});

test('UI enables real controls in every workspace', () => {
  for (const screen of ['player', 'quick', 'adv']) {
    const html = render({ screen });
    for (const label of ['Playback position', 'Pause', 'Previous frame', 'Next frame', 'Mute', 'Volume']) {
      assert.doesNotMatch(control(html, label), / disabled=""/, `${screen}: ${label}`);
    }
    assert.match(html, /Fixture clip/);
    assert.match(html, /Export as new/);
  }
  assert.match(render({ screen: 'quick' }), /Editing is not available yet\./);
});

test('UI is honest about watch-only, failed, stale and covered players', () => {
  const watchOnly = render({ capabilities: SESSION });
  for (const label of ['Playback position', 'Pause', 'Volume', 'Mute']) {
    assert.match(control(watchOnly, label), / disabled=""/, label);
  }
  assert.match(watchOnly, /This host does not offer playback controls\./);

  const failed = render({ view: { phase: 'failed', media: null, error: { code: 'x', message: 'fixture failure' } } });
  assert.match(failed, /Playback unavailable: fixture failure/);
  assert.match(failed, /Retry playback/);
  assert.match(control(failed, 'Play'), / disabled=""/);

  const stale = render({ view: { id: 'other', media: media('other') } });
  assert.match(stale, /Opening video…/);
  assert.match(control(stale, 'Play'), / disabled=""/);

  assert.match(render({ overlay: true }), /Video is hidden while another layer is open\./);
});

test('paused visible preview has no periodic state polling, invalidation still reconciles', async () => {
  const h = harness();
  await h.openReady();
  h.controller.layout('a', visible());
  assert.equal(h.pending.size, 0);
  h.controller.invalidate('a');
  assert.equal(h.pending.size, 1);
  h.fire();
  h.of('state')[0].resolve(media('a'));
  await settle();
  assert.equal(h.pending.size, 0);
});