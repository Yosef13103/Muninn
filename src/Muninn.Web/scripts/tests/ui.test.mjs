// Server-rendered markup checks: no DOM dependency required.
import assert from 'node:assert/strict';
import { after, before, describe, test } from 'node:test';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { clip, createLoader, settings, snapshot } from './support.mjs';

describe('shell markup', () => {
  let loader;
  let Shell;
  let initialState;
  let initialUi;
  let presentation;
  let resolveShortcut;
  let resolveTransportShortcut;
  let adjacentClip;

  before(async () => {
    loader = await createLoader();
    ({ Shell } = await loader.load('/src/components/Shell.tsx'));
    ({ initialState } = await loader.load('/src/state/store.ts'));
    ({ initialUi } = await loader.load('/src/state/ui.ts'));
    presentation = await loader.load('/src/lib/presentation.ts');
    ({ resolveShortcut, resolveTransportShortcut } = await loader.load('/src/lib/shortcuts.ts'));
    ({ adjacentClip } = await loader.load('/src/components/ClipView.tsx'));
  });
  after(() => loader.close());

  const noop = () => {};
  const commands = {
    refresh: noop,
    setQuery: noop,
    setSort: noop,
    setFavorite: noop,
    setLibraryFilter: noop,
    importClip: noop,
    setOffset: noop,
    windowCommand: noop,
    dismissNotices: noop,
  };

  const readyState = (over = {}) => {
    const data = snapshot();
    return {
      ...initialState(),
      connection: 'ready',
      capabilities: data.capabilities,
      recording: data.recording,
      settings: data.settings,
      games: data.games,
      library: data.library,
      page: { status: 'ready', items: [clip()], total: 1, error: null, stale: false },
      ...over,
    };
  };

  const render = (app, ui = {}, width = 1440) =>
    renderToStaticMarkup(
      createElement(Shell, { app, ui: { ...initialUi, ...ui }, commands, update: noop, width }),
    );

  test('shows an honest unavailable state without sample content', () => {
    const html = render({ ...initialState(), connection: 'unavailable' });
    assert.match(html, /Not connected to Muninn/);
    assert.match(html, /Status unknown/);
    assert.doesNotMatch(html, /class="card"/);
  });

  test('renders real clips inside the canonical hierarchy', () => {
    const html = render(readyState({ settings: settings({ theme: 'Light' }) }));
    assert.match(html, /class="stage"><div class="app t-light a-violet"/);
    for (const name of ['class="tb"', 'class="rail"', 'class="side"', 'class="hdr"', 'class="grid cols-4"']) {
      assert.ok(html.includes(name), name);
    }
    assert.match(html, /Synthetic clip/);
  });

  test('orders export, share and replace, all disabled with a reason', () => {
    const html = render(readyState(), { screen: 'quick', selectedClip: clip() });
    const exportAt = html.indexOf('aria-label="Export as new"');
    const shareAt = html.indexOf('aria-label="Share"');
    const replaceAt = html.indexOf('aria-label="Replace original"');
    assert.ok(exportAt > -1 && exportAt < shareAt && shareAt < replaceAt);
    assert.match(html, /<button type="button" class="btn pri" disabled="" title="Exporting is not available yet\."/);
    assert.match(html, /<button type="button" class="btn danger" disabled=""/);
  });

  test('does not present an incomplete empty game list as empty', () => {
    const html = render(readyState(), { screen: 'games' });
    assert.match(html, /Game list unavailable/);
    assert.doesNotMatch(html, /No games yet/);
  });

  test('uses the drawer layout at narrow widths', () => {
    assert.doesNotMatch(render(readyState(), {}, 900), /<aside/);
    assert.match(render(readyState(), { drawer: true }, 900), /class="side drawer"/);
  });

  test('maps theme and width onto canonical classes', () => {
    assert.equal(presentation.themeName('Onyx'), 'onyx');
    assert.equal(presentation.themeName(null), 'dark');
    assert.equal(presentation.widthClass(900), 'w-900');
    assert.equal(presentation.widthClass(1100), 'w-1100');
    assert.equal(presentation.widthClass(1440), '');
  });

  test('adjacent navigation uses the actual result ordering and stops at boundaries', () => {
    const items = ['a', 'b', 'c'].map(id => clip({ id }));
    assert.equal(adjacentClip(items, 'b', -1).id, 'a');
    assert.equal(adjacentClip(items, 'b', 1).id, 'c');
    assert.equal(adjacentClip(items, 'a', -1), null);
    assert.equal(adjacentClip(items, 'c', 1), null);
    assert.equal(adjacentClip(items, 'missing', 1), null);
  });

  test('transport shortcuts preserve watch and editor bindings, loading and overlay guards', () => {
    const key = (key, over = {}) => ({ key, ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...over });
    const watch = { ...initialUi, screen: 'player' };
    const edit = { ...initialUi, screen: 'adv' };
    const media = { status: 'ready', paused: true, muted: false, positionSeconds: 3, durationSeconds: 6, volume: 98 };
    assert.deepEqual(resolveTransportShortcut(key(' '), watch, media), [{ action: 'play' }]);
    assert.deepEqual(resolveTransportShortcut(key('ArrowLeft'), watch, media), [{ action: 'seek', value: 0 }]);
    assert.deepEqual(resolveTransportShortcut(key('ArrowRight'), edit, media), [{ action: 'stepForward' }]);
    assert.deepEqual(resolveTransportShortcut(key('ArrowRight', { shiftKey: true }), edit, media), [{ action: 'seek', value: 4 }]);
    assert.deepEqual(resolveTransportShortcut(key('ArrowUp'), watch, media), [{ action: 'volume', value: 100 }]);
    assert.deepEqual(resolveTransportShortcut(key('m'), watch, media), [{ action: 'mute' }]);
    assert.equal(resolveTransportShortcut(key(' '), watch, media, true), null);
    assert.equal(resolveTransportShortcut(key(' '), { ...watch, drawer: true }, media), null);
    assert.equal(resolveTransportShortcut(key(' '), watch, { ...media, status: 'loading' }), null);
    assert.deepEqual(resolveTransportShortcut(key(' '), watch, { ...media, status: 'ended' }), [{ action: 'seek', value: 0 }, { action: 'play' }]);
  });

  test('handles Ctrl+K and backs out of layers with Escape', () => {
    const key = (over) => ({ key: 'k', ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...over });
    assert.deepEqual(resolveShortcut(key({ ctrlKey: true }), initialUi), { type: 'focusSearch' });
    assert.deepEqual(resolveShortcut(key({ key: 'Escape' }), { ...initialUi, screen: 'player' }), {
      type: 'update',
      patch: { screen: 'clips' },
    });
    assert.equal(resolveShortcut(key({}), initialUi), null);
  });
});
