// Test support: loads the TypeScript sources through Vite and fakes the WebView2 port.
// All data below is synthetic test input and is never bundled into the application.
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

const root = fileURLToPath(new URL('../../', import.meta.url));

export async function createLoader() {
  const server = await createServer({
    root,
    configFile: fileURLToPath(new URL('../../vite.config.ts', import.meta.url)),
    appType: 'custom',
    logLevel: 'error',
    server: { middlewareMode: true, hmr: false, watch: null },
    optimizeDeps: { noDiscovery: true, include: [] },
  });
  return {
    load: (path) => server.ssrLoadModule(path),
    close: () => server.close(),
  };
}

export const flush = async (turns = 5) => {
  for (let i = 0; i < turns; i += 1) await new Promise((resolve) => setImmediate(resolve));
};

export function fakePort() {
  const listeners = new Set();
  const posted = [];
  const port = {
    posted,
    listeners,
    responder: null,
    postMessage(message) {
      posted.push(message);
      port.responder?.(message);
    },
    addEventListener(_type, listener) {
      listeners.add(listener);
    },
    removeEventListener(_type, listener) {
      listeners.delete(listener);
    },
    emit(data) {
      for (const listener of [...listeners]) listener({ data });
    },
    reply(id, result) {
      port.emit({ v: 1, id, ok: true, result });
    },
    fail(id, code, message) {
      port.emit({ v: 1, id, ok: false, error: { code, message } });
    },
    calls(method) {
      return posted.filter((message) => message.method === method);
    },
  };
  return port;
}

export const recording = (over = {}) => ({
  mode: 'armed',
  running: false,
  summary: 'Synthetic armed state',
  error: null,
  ...over,
});

export const settings = (over = {}) => ({
  recordingEnabled: true,
  recordFps: 60,
  theme: 'Dark',
  overlapMode: 'Separate',
  ...over,
});

export const snapshot = (over = {}) => ({
  revision: 1,
  capabilities: ['app.snapshot', 'library.page', 'ui.ready'],
  recording: recording(),
  settings: settings(),
  games: { items: [], complete: false },
  library: { total: 1, available: true, favorites: 0, combined: 0, indexedBytes: 2048, games: [{name:'Synthetic game',count:1}], tags: [], folders: [] },
  ...over,
});

export const clip = (over = {}) => ({
  id: 'synthetic-1',
  title: 'Synthetic clip',
  game: 'Synthetic game',
  capturedAt: '2026-01-02T10:00:00Z',
  durationSeconds: 12,
  sizeBytes: 2048,
  favorite: false,
  combined: false,
  tags: [],
  thumbnailUrl: null,
  ...over,
});

export const page = (over = {}) => ({ revision: 1, total: 1, items: [clip()], ...over });

/** Answers requests automatically from the supplied handlers (default: sensible success). */
export function autoRespond(port, handlers = {}) {
  port.responder = (message) => {
    if (message.method === 'request.cancel') return;
    queueMicrotask(() => {
      const handler = handlers[message.method];
      if (handler) handler(message, port);
      else if (message.method === 'app.snapshot') port.reply(message.id, snapshot());
      else if (message.method === 'library.page') port.reply(message.id, page());
      else port.reply(message.id, {});
    });
  };
}
