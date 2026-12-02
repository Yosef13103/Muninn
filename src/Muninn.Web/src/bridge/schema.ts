// Strict runtime validation for everything crossing the host boundary.
import {
  MAX_PAGE_LIMIT,
  MAX_QUERY_LENGTH,
  OVERLAP_MODES,
  PLAYBACK_ACTIONS,
  PLAYBACK_STATUSES,
  RECORDING_MODES,
} from './types';
import type {
  AppSnapshot,
  BridgeEvent,
  BridgeResponse,
  Clip,
  Game,
  LibraryPage,
  Method,
  MethodMap,
  PlaybackState,
  RecordingState,
  SettingsState,
} from './types';

export class SchemaError extends Error {
  constructor(path: string, expected: string) {
    super(`${path}: expected ${expected}`);
    this.name = 'SchemaError';
  }
}

type Check<T> = (value: unknown, path: string) => T;
type Shape<T> = { [K in keyof T]: Check<T[K]> };

export const ID_PATTERN = /^[A-Za-z0-9_-]{1,80}$/;
const UTC_PATTERN = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,9})?)?(Z|\+00:00)$/;
const THUMBNAIL_HOST = 'muninn-media.invalid';

export function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function object<T>(shape: Shape<T>): Check<T> {
  return (value, path) => {
    if (!isRecord(value)) throw new SchemaError(path, 'object');
    for (const key of Object.keys(value)) {
      if (!Object.prototype.hasOwnProperty.call(shape, key)) {
        throw new SchemaError(path, 'no unknown properties');
      }
    }
    const out: Record<string, unknown> = {};
    for (const key of Object.keys(shape) as (keyof T & string)[]) {
      if (!Object.prototype.hasOwnProperty.call(value, key)) {
        throw new SchemaError(`${path}.${key}`, 'required property');
      }
      out[key] = shape[key](value[key], `${path}.${key}`);
    }
    return out as unknown as T;
  };
}

const text =
  (max: number, min = 0): Check<string> =>
  (value, path) => {
    if (typeof value !== 'string' || value.length < min || value.length > max) {
      throw new SchemaError(path, `string of ${min}..${max} characters`);
    }
    return value;
  };

const bool: Check<boolean> = (value, path) => {
  if (typeof value !== 'boolean') throw new SchemaError(path, 'boolean');
  return value;
};

const count: Check<number> = (value, path) => {
  if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 0) {
    throw new SchemaError(path, 'non-negative integer');
  }
  return value;
};

const nonNegative: Check<number> = (value, path) => {
  if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) {
    throw new SchemaError(path, 'non-negative number');
  }
  return value;
};

const nullable =
  <T>(check: Check<T>): Check<T | null> =>
  (value, path) =>
    value === null ? null : check(value, path);

const list =
  <T>(check: Check<T>, max: number): Check<T[]> =>
  (value, path) => {
    if (!Array.isArray(value) || value.length > max) {
      throw new SchemaError(path, `array of at most ${max} items`);
    }
    return value.map((item, index) => check(item, `${path}[${index}]`));
  };

const oneOf =
  <T extends string>(options: readonly T[]): Check<T> =>
  (value, path) => {
    if (typeof value !== 'string' || !(options as readonly string[]).includes(value)) {
      throw new SchemaError(path, options.join('|'));
    }
    return value as T;
  };

const utc: Check<string> = (value, path) => {
  if (typeof value !== 'string' || !UTC_PATTERN.test(value) || Number.isNaN(Date.parse(value))) {
    throw new SchemaError(path, 'ISO-8601 UTC timestamp');
  }
  return value;
};

/**
 * Only the host's own scoped virtual-HTTPS resources may be loaded. Anything else
 * (file:, data:, remote hosts, raw paths) is dropped rather than rendered.
 */
export function scopedThumbnailUrl(value: string): string | null {
  if (!/^https:\/\/muninn-media\.invalid\/media\/thumbnail\/m_[0-9a-f]{32}\/(480|720|960)\.jpg$/.test(value)) return null;
  try {
    const url = new URL(value);
    const scoped =
      url.protocol === 'https:' &&
      url.hostname === THUMBNAIL_HOST &&
      url.port === '' &&
      url.username === '' &&
      url.password === '';
    return scoped ? url.href : null;
  } catch {
    return null;
  }
}

const thumbnail: Check<string | null> = (value, path) => {
  const raw = nullable(text(2048))(value, path);
  return raw === null ? null : scopedThumbnailUrl(raw);
};

const recording = object<RecordingState>({
  mode: oneOf(RECORDING_MODES),
  running: bool,
  summary: text(1024),
  error: nullable(text(1024)),
});

const settings = object<SettingsState>({
  recordingEnabled: bool,
  recordFps: nonNegative,
  theme: nullable(text(64)),
  overlapMode: oneOf(OVERLAP_MODES),
});

const game = object<Game>({
  id: text(256, 1),
  name: text(512),
  enabled: nullable(bool),
  readiness: nullable(text(512)),
  provider: nullable(text(128)),
});

const snapshot = object<AppSnapshot>({
  revision: count,
  capabilities: list(text(80, 1), 128),
  recording,
  settings,
  games: object<AppSnapshot['games']>({ items: list(game, 20000), complete: bool }),
  library: object<AppSnapshot['library']>({
    total: count, available: bool, favorites: count, combined: count, indexedBytes: count,
    games: list(object({name: text(256, 1), count}), 200),
    tags: list(object({name: text(256, 1), count}), 200),
    folders: list(object({id: text(36, 36), name: text(32, 1), count, game: nullable(text(256, 1))}), 200),
  }),
});

const clip = object<Clip>({
  id: text(256, 1),
  title: text(1024),
  game: text(512),
  capturedAt: utc,
  durationSeconds: nullable(nonNegative),
  sizeBytes: nonNegative,
  favorite: bool,
  combined: bool,
  tags: list(text(256), 256),
  thumbnailUrl: thumbnail,
});

const libraryPage = object<LibraryPage>({
  revision: count,
  total: count,
  items: list(clip, MAX_PAGE_LIMIT),
});

const empty = object<Record<string, never>>({});

const volume: Check<number> = (value, path) => {
  const level = nonNegative(value, path);
  if (level > 100) throw new SchemaError(path, '0..100');
  return level;
};

const playbackState = object<PlaybackState>({
  id: text(256, 1),
  status: oneOf(PLAYBACK_STATUSES),
  paused: bool,
  positionSeconds: nullable(nonNegative),
  durationSeconds: nullable(nonNegative),
  volume,
  muted: bool,
  error: nullable(text(1024)),
});

const editSource = object<MethodMap['editor.inspect']['result']>({
  duration: nonNegative, width: count, height: count,
  tracks: list(object({ index: count, name: text(1024), channels: count }), 64),
});
const exportJob = object<MethodMap['editor.export']['result']>({
  id: text(32, 32), name: text(512), state: oneOf(['queued', 'running', 'retrying', 'validating', 'completed', 'failed', 'cancelled'] as const),
  progress: nullable((v, p) => { const n = nonNegative(v,p); if (n > 1) throw new SchemaError(p,'0..1'); return n; }),
  message: nullable(text(1024)), share: bool,
});
const editSelection = object<MethodMap['editor.export']['params']>({
  id: text(256, 1), ranges: list(object({start: nonNegative, end: nonNegative}), 64),
  crop: nullable(object({x: count, y: count, w: count, h: count})),
  tracks: list(object({index: count, gain: nonNegative}), 64),
  format: oneOf(['mp4', 'mkv'] as const), quality: oneOf(['best', 'high', 'good', 'small', 'size'] as const),
  sizeMB: nullable(nonNegative),
});

const editDraft = object<MethodMap['editor.readDraft']['result']>({
  revision: nullable(text(64,64)),
  selection: nullable(object({
    ranges:list(object({start:nonNegative,end:nonNegative}),64),
    crop:nullable(object({x:count,y:count,w:count,h:count})),
    tracks:list(object({index:count,gain:nonNegative}),64),
  })),
  position: nullable(nonNegative),
});
const annotationFields = {
  revision:text(64,1), title:nullable(text(256)), game:text(256,1),favorite:bool,
  tags:list(text(32,1),16),
  bookmarks:list(object({id:nullable(text(32,32)),seconds:nonNegative,label:text(128,1)}),32),
};
const annotation=object<MethodMap['library.annotation']['result']>(annotationFields);
const results: { [M in Method]: Check<MethodMap[M]['result']> } = {
  'library.annotation': annotation,
  'library.saveAnnotation': annotation,
  'editor.inspect': editSource,
  'editor.waveform': object({peaks:list((v,p)=>{const n=nonNegative(v,p);if(n>1)throw new SchemaError(p,'0..1');return n},768)}),
  'editor.readDraft': editDraft,
  'editor.saveDraft': editDraft,
  'settings.update': settings,
  'editor.export': exportJob,
  'editor.replace': exportJob,
  'editor.replacements': object({items:list(object({id:text(32,32),name:text(512),state:oneOf(['undoAvailable','restored','indexPending','needsAttention'] as const),retainedBytes:nonNegative,canUndo:bool}),64)}),
  'editor.undoReplacement': exportJob,
  'editor.share': exportJob,
  'editor.copyShare': empty,
  'editor.jobs': object({ items: list(exportJob, 64) }),
  'editor.cancel': empty,
  'library.import': object({queued: bool}),
  'app.snapshot': snapshot,
  'library.page': libraryPage,
  'window.minimize': empty,
  'window.toggleMaximize': empty,
  'window.close': empty,
  'window.fullscreen': object({enabled:bool}),
  'ui.ready': empty,
  'ui.presented': empty,
  'playback.open': playbackState,
  'playback.state': playbackState,
  'playback.layout': empty,
  'playback.command': playbackState,
  'playback.edit': empty,
  'playback.resetViewport': empty,
  'playback.close': empty,
};

export function parseResult<M extends Method>(method: M, value: unknown): MethodMap[M]['result'] {
  const check = results[method] as Check<MethodMap[M]['result']>;
  return check(value, method);
}

export function parseResponse(value: unknown): BridgeResponse {
  if (!isRecord(value)) throw new SchemaError('response', 'object');
  if (value.v !== 1) throw new SchemaError('response.v', '1');
  const id = value.id;
  if (typeof id !== 'string' || !ID_PATTERN.test(id)) throw new SchemaError('response.id', 'request id');
  if (value.ok === true) {
    const parsed = object<{ v: number; id: string; ok: boolean; result: unknown }>({
      v: count,
      id: text(80, 1),
      ok: bool,
      result: (result, path) => {
        if (!isRecord(result)) throw new SchemaError(path, 'object');
        return result;
      },
    })(value, 'response');
    return { v: 1, id, ok: true, result: parsed.result };
  }
  if (value.ok === false) {
    const parsed = object<{ v: number; id: string; ok: boolean; error: { code: string; message: string } }>({
      v: count,
      id: text(80, 1),
      ok: bool,
      error: object<{ code: string; message: string }>({ code: text(128, 1), message: text(1024) }),
    })(value, 'response');
    return { v: 1, id, ok: false, error: parsed.error };
  }
  throw new SchemaError('response.ok', 'boolean');
}

export function parseEvent(value: unknown): BridgeEvent {
  const envelope = object<{ v: number; event: string; revision: number; data: unknown }>({
    v: count,
    event: text(80, 1),
    revision: count,
    data: (data) => data,
  })(value, 'event');
  if (envelope.v !== 1) throw new SchemaError('event.v', '1');
  const revision = envelope.revision;
  switch (envelope.event) {
    case 'recording.changed': {
      const data = object<{ recording: RecordingState }>({ recording })(envelope.data, 'event.data');
      return { v: 1, event: 'recording.changed', revision, data };
    }
    case 'settings.changed': {
      const data = object<{ settings: SettingsState }>({ settings })(envelope.data, 'event.data');
      return { v: 1, event: 'settings.changed', revision, data };
    }
    case 'playback.invalidated': {
      const data = object<{ id: string }>({ id: text(256, 1) })(envelope.data, 'event.data');
      return { v: 1, event: 'playback.invalidated', revision, data };
    }
    case 'library.invalidated': {
      const data = empty(envelope.data, 'event.data');
      return { v: 1, event: 'library.invalidated', revision, data };
    }
    default:
      throw new SchemaError('event.event', 'known event');
  }
}

const noParams = object<Record<string, never>>({});

const pageParams = object<MethodMap['library.page']['params']>({
  offset: count,
  limit: (value, path) => {
    const limit = count(value, path);
    if (limit < 1 || limit > MAX_PAGE_LIMIT) throw new SchemaError(path, `1..${MAX_PAGE_LIMIT}`);
    return limit;
  },
  query: text(MAX_QUERY_LENGTH),
  sort: oneOf(['newest', 'oldest'] as const),
  favorite: bool,
  filter: oneOf(['all', 'combined', 'game', 'tag', 'folder'] as const),
  filterValue: text(256),
});

const playbackIdParams = object<MethodMap['playback.open']['params']>({ id: text(256, 1) });

const layoutShape = object<MethodMap['playback.layout']['params']>({
  id: text(256, 1),
  x: count,
  y: count,
  width: count,
  height: count,
  viewportWidth: count,
  viewportHeight: count,
  hidden: bool,
});

/** A zero or out-of-viewport rectangle is only meaningful while hidden. */
const layoutParams: Check<MethodMap['playback.layout']['params']> = (value, path) => {
  const layout = layoutShape(value, path);
  if (
    !layout.hidden &&
    (layout.width < 1 ||
      layout.height < 1 ||
      layout.x + layout.width > layout.viewportWidth ||
      layout.y + layout.height > layout.viewportHeight)
  ) {
    throw new SchemaError(path, 'a positive rectangle inside the viewport');
  }
  return layout;
};

const commandShape = object<MethodMap['playback.command']['params']>({
  id: text(256, 1),
  action: oneOf(PLAYBACK_ACTIONS),
  value: nullable(nonNegative),
});

const commandParams: Check<MethodMap['playback.command']['params']> = (value, path) => {
  const command = commandShape(value, path);
  if (command.action === 'seek' || command.action === 'volume') {
    if (command.value === null) throw new SchemaError(`${path}.value`, 'number');
    if (command.action === 'volume') volume(command.value, `${path}.value`);
  } else if (command.value !== null) {
    throw new SchemaError(`${path}.value`, 'null');
  }
  return command;
};

/** Outbound guard: the same strictness the host applies, so bugs fail locally. */
export function parseParams(method: string, value: unknown): object {
  switch (method) {
    case 'settings.update': {
      const name=(value as {name?:unknown})?.name;
      switch(name){
        case 'recordingEnabled': return object({name:oneOf(['recordingEnabled'] as const),value:bool})(value,'params');
        case 'recordFps': return object({name:oneOf(['recordFps'] as const),value:count})(value,'params');
        case 'theme': return object({name:oneOf(['theme'] as const),value:oneOf(['Dark','Light','Amoled'] as const)})(value,'params');
        case 'overlapMode': return object({name:oneOf(['overlapMode'] as const),value:oneOf(['Separate','ExtendPrevious','CombineAfterRecording'] as const)})(value,'params');
        default: throw new SchemaError('params.name','supported setting');
      }
    }
    case 'window.fullscreen':
      return object({enabled:bool})(value,'params');
    case 'editor.waveform':
      return object({id:text(80,1),index:count})(value,'params');
    case 'playback.edit':
      return object({id:text(80,1),selection:nullable(editSelection)})(value,'params');
    case 'library.saveAnnotation':
      return object({id:text(80,1),...annotationFields})(value,'params');
    case 'library.annotation':
    case 'playback.resetViewport':
    case 'editor.readDraft':
    case 'editor.inspect':
    case 'editor.copyShare':
    case 'editor.undoReplacement':
    case 'editor.cancel':
      return playbackIdParams(value, 'params');
    case 'library.import':
    case 'editor.replacements':
    case 'editor.jobs':
      return noParams(value, 'params');
    case 'editor.saveDraft':
      return object({selection:editSelection,revision:nullable(text(64,64)),position:nonNegative})(value,'params');
    case 'editor.share':
    case 'editor.replace':
    case 'editor.export':
      return editSelection(value, 'params');
    case 'library.page':
      return pageParams(value, 'params');
    case 'app.snapshot':
    case 'window.minimize':
    case 'window.toggleMaximize':
    case 'window.close':
    case 'ui.ready':
    case 'ui.presented':
      return noParams(value, 'params');
    case 'playback.open':
    case 'playback.state':
    case 'playback.close':
      return playbackIdParams(value, 'params');
    case 'playback.layout':
      return layoutParams(value, 'params');
    case 'playback.command':
      return commandParams(value, 'params');
    default:
      throw new SchemaError('method', 'supported method');
  }
}
