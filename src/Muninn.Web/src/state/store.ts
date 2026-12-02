// Framework-independent application store: host data plus transient view state.
import type { BridgeClient } from '../bridge/client';
import { BridgeError, toErrorInfo } from '../bridge/errors';
import type { ErrorInfo } from '../bridge/errors';
import { MAX_QUERY_LENGTH, THUMBNAIL_CAPABILITY } from '../bridge/types';
import type {
  AppSnapshot,
  BridgeEvent,
  Clip,
  GamesState,
  LibrarySummary,
  LibraryFilter,
  RecordingState,
  SettingsState,
  SortOrder,
  WindowMethod,
} from '../bridge/types';
import { createPlaybackController } from './playback';
import { createEditorApi } from './editor';
import type { EditorApi } from './editor';
import type { PlaybackController } from './playback';

export const PAGE_SIZE = 60;

export type Connection = 'connecting' | 'ready' | 'unavailable' | 'error';
export type PageStatus = 'idle' | 'loading' | 'ready' | 'error' | 'unsupported';

export interface LibraryView {
  query: string;
  sort: SortOrder;
  favorite: boolean;
  filter: LibraryFilter;
  filterValue: string;
  offset: number;
}

export interface PageState {
  status: PageStatus;
  items: Clip[];
  total: number;
  error: ErrorInfo | null;
  /** True when the host kept returning data older than its own invalidation. */
  stale: boolean;
}

export interface AppState {
  connection: Connection;
  error: ErrorInfo | null;
  refreshing: boolean;
  capabilities: string[];
  recording: RecordingState | null;
  settings: SettingsState | null;
  games: GamesState | null;
  library: LibrarySummary | null;
  view: LibraryView;
  page: PageState;
  importing: boolean;
  windowError: ErrorInfo | null;
  protocolIssue: string | null;
}

export interface AppStore {
  getState(): AppState;
  subscribe(listener: () => void): () => void;
  start(): void;
  refresh(): void;
  setQuery(query: string): void;
  setSort(sort: SortOrder): void;
  setFavorite(favorite: boolean): void;
  setLibraryFilter(filter: LibraryFilter, value?: string, reset?: { favorite: boolean }): void;
  importClip(): void;
  readAnnotation?(id:string):Promise<import("../bridge/types").ClipAnnotation>; saveAnnotation?(id:string,details:import("../bridge/types").ClipAnnotation):Promise<import("../bridge/types").ClipAnnotation>; setOffset(offset: number): void; updateSetting?(change: import("../bridge/types").SettingChange): Promise<void>;
  windowCommand(method: WindowMethod): void;
  dismissNotices(): void;
  can(capability: string): boolean;
  readonly playback?: PlaybackController;
  readonly editor?: EditorApi;
  dispose(): void;
}

export interface StoreOptions {
  searchDelayMs?: number;
}

export function clampQuery(query: string): string {
  if (query.length <= MAX_QUERY_LENGTH) return query;
  const cut = query.slice(0, MAX_QUERY_LENGTH);
  // Do not leave half of a surrogate pair behind.
  const last = cut.charCodeAt(cut.length - 1);
  return last >= 0xd800 && last <= 0xdbff ? cut.slice(0, -1) : cut;
}

const emptyPage: PageState = { status: 'idle', items: [], total: 0, error: null, stale: false };

export function initialState(): AppState {
  return {
    connection: 'connecting',
    error: null,
    refreshing: false,
    capabilities: [],
    recording: null,
    settings: null,
    games: null,
    library: null,
    view: { query: '', sort: 'newest', favorite: false, filter: 'all', filterValue: '', offset: 0 },
    page: emptyPage,
    importing: false,
    windowError: null,
    protocolIssue: null,
  };
}

const isSuperseded = (error: unknown): boolean =>
  error instanceof BridgeError && (error.code === 'cancelled' || error.code === 'disposed');

export function createAppStore(client: BridgeClient, options: StoreOptions = {}): AppStore {
  const searchDelayMs = options.searchDelayMs ?? 200;
  const listeners = new Set<() => void>();
  let state = initialState();
  let started = false;
  let disposed = false;
  let snapshotRevision = -1;
  let recordingRevision = -1;
  let settingsRevision = -1;
  let invalidationRevision = -1;
  let snapshotAbort: AbortController | null = null;
  let pageAbort: AbortController | null = null;
  let searchTimer: ReturnType<typeof setTimeout> | null = null;
  let unsubscribers: (() => void)[] = [];

  const set = (patch: Partial<AppState>): void => {
    if (disposed) return;
    state = { ...state, ...patch };
    for (const listener of listeners) listener();
  };

  const can = (capability: string): boolean => state.capabilities.includes(capability);
  const playback = createPlaybackController(client, can);
  const editor = createEditorApi(client);

  const clearSearchTimer = (): void => {
    if (searchTimer !== null) clearTimeout(searchTimer);
    searchTimer = null;
  };

  const loadPage = async (retries = 1): Promise<void> => {
    if (disposed || state.connection !== 'ready') return;
    pageAbort?.abort();
    if (!can('library.page') || state.library?.available === false) {
      pageAbort = null;
      set({
        page: {
          ...emptyPage,
          status: 'unsupported',
          error: can('library.page')
            ? { code: 'library_unavailable', message: 'The clip library is not available right now.' }
            : { code: 'unsupported', message: 'This host does not offer library browsing yet.' },
        },
      });
      return;
    }
    const abort = new AbortController();
    pageAbort = abort;
    const view = state.view;
    set({ page: { ...state.page, status: 'loading', error: null } });
    try {
      const result = await client.request(
        'library.page',
        {
          offset: view.offset,
          limit: PAGE_SIZE,
          query: view.query,
          sort: view.sort,
          favorite: view.favorite,
          filter: view.filter,
          filterValue: view.filterValue,
        },
        { signal: abort.signal },
      );
      if (disposed || pageAbort !== abort) return;
      const stale = result.revision < invalidationRevision;
      if (stale && retries > 0) {
        await loadPage(retries - 1);
        return;
      }
      if (result.items.length === 0 && result.total > 0 && view.offset >= result.total) {
        const offset = Math.floor((result.total - 1) / PAGE_SIZE) * PAGE_SIZE;
        set({ view: { ...state.view, offset } });
        await loadPage(retries);
        return;
      }
      const thumbnails = can(THUMBNAIL_CAPABILITY);
      const items = result.items
        .slice(0, PAGE_SIZE)
        .map((item) => (thumbnails ? item : { ...item, thumbnailUrl: null }));
      set({ page: { status: 'ready', items, total: result.total, error: null, stale } });
    } catch (error) {
      if (disposed || pageAbort !== abort || isSuperseded(error)) return;
      // Failed loads drop the old items: never present previous results as current ones.
      set({ page: { ...emptyPage, status: 'error', error: toErrorInfo(error) } });
    }
  };

  const applySnapshot = (snapshot: AppSnapshot): void => {
    snapshotRevision = snapshot.revision;
    const patch: Partial<AppState> = {
      connection: 'ready',
      error: null,
      refreshing: false,
      capabilities: snapshot.capabilities,
      games: snapshot.games,
      library: snapshot.library,
    };
    // A newer event may have overtaken this snapshot; the newer slice wins.
    if (snapshot.revision >= recordingRevision) {
      recordingRevision = snapshot.revision;
      patch.recording = snapshot.recording;
    }
    if (snapshot.revision >= settingsRevision) {
      settingsRevision = snapshot.revision;
      patch.settings = snapshot.settings;
    }
    set(patch);
  };

  let protocolEpoch = 0;
  const loadSnapshot = async (reloadPage: boolean, recoverProtocol = false): Promise<void> => {
    const issueEpoch = protocolEpoch;
    if (disposed) return;
    snapshotAbort?.abort();
    const abort = new AbortController();
    snapshotAbort = abort;
    set({ refreshing: true });
    try {
      const snapshot = await client.request('app.snapshot', {}, { signal: abort.signal });
      if (disposed || snapshotAbort !== abort) return;
      const first = state.connection !== 'ready';
      if (snapshot.revision < snapshotRevision) {
        set({ refreshing: false });
      } else {
        applySnapshot(snapshot);
      }
      if (reloadPage || first) await loadPage();
      if (recoverProtocol && !disposed && snapshotAbort === abort && protocolEpoch === issueEpoch && state.page.status === 'ready' && !state.page.stale && snapshot.revision >= snapshotRevision) set({protocolIssue:null});
    } catch (error) {
      if (disposed || snapshotAbort !== abort || isSuperseded(error)) return;
      const info = toErrorInfo(error);
      if (state.connection === 'ready') {
        set({ refreshing: false, error: info });
      } else {
        const unavailable = info.code === 'transport_unavailable';
        set({ refreshing: false, error: info, connection: unavailable ? 'unavailable' : 'error' });
      }
    }
  };

  const onEvent = (event: BridgeEvent): void => {
    switch (event.event) {
      case 'recording.changed':
        if (event.revision <= recordingRevision) return;
        recordingRevision = event.revision;
        set({ recording: event.data.recording });
        return;
      case 'settings.changed':
        if (event.revision <= settingsRevision) return;
        settingsRevision = event.revision;
        set({ settings: event.data.settings });
        return;
      case 'playback.invalidated':
        playback.invalidate(event.data.id);
        return;
      case 'library.invalidated':
        if (event.revision <= invalidationRevision) return;
        invalidationRevision = event.revision;
        // Before the first snapshot lands, its own page load covers this.
        if (state.connection === 'ready') void loadSnapshot(true);
        return;
    }
  };

  const changeView = (patch: Partial<LibraryView>, delayMs: number): void => {
    set({ view: { ...state.view, offset: 0, ...patch } });
    clearSearchTimer();
    // Whatever is in flight now answers an outdated view.
    pageAbort?.abort();
    pageAbort = null;
    if (state.connection !== 'ready') return;
    set({ page: { ...state.page, status: 'loading', error: null } });
    if (delayMs <= 0) {
      void loadPage();
      return;
    }
    searchTimer = setTimeout(() => {
      searchTimer = null;
      void loadPage();
    }, delayMs);
  };

  return {
    getState: () => state,

    subscribe(listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },

    start() {
      if (started || disposed) return;
      started = true;
      if (!client.available) {
        set({
          connection: 'unavailable',
          error: { code: 'transport_unavailable', message: 'Open this interface from the Muninn app.' },
        });
        return;
      }
      unsubscribers = [
        client.subscribe(onEvent),
        client.onProtocolError((detail) => { protocolEpoch++; set({ protocolIssue: detail }); }),
      ];
      // Readiness is a notification; a host that rejects it can still serve snapshots.
      client.request('ui.ready', {}).catch(() => undefined);
      void loadSnapshot(false);
    },

    refresh() {
      if (!started || !client.available) return;
      set({ windowError: null });
      if (state.connection !== 'ready') set({ connection: 'connecting', error: null });
      void loadSnapshot(true, true);
    },

    setQuery(query) {
      const next = clampQuery(query);
      if (next !== state.view.query) changeView({ query: next }, searchDelayMs);
    },
    setSort(sort) {
      if (sort !== state.view.sort) changeView({ sort }, 0);
    },
    setFavorite(favorite) {
      if (favorite !== state.view.favorite) changeView({ favorite }, 0);
    },
    setLibraryFilter(filter, value = '', reset) {
      if (filter !== state.view.filter || value !== state.view.filterValue ||
          (reset && (state.view.query !== '' || state.view.favorite !== reset.favorite)))
        changeView({ filter, filterValue: value, ...(reset ? { query: '', favorite: reset.favorite } : {}) }, 0);
    },
    setOffset(offset) {
      const next = Math.max(0, Math.floor(offset));
      if (next !== state.view.offset) changeView({ offset: next }, 0);
    },

    importClip() {
      if (!can('library.import') || state.importing) return;
      set({ importing: true, windowError: null });
      void editor.importClip().catch((error: unknown) => {
        if (!disposed && !isSuperseded(error)) set({ windowError: toErrorInfo(error) });
      }).finally(() => { if (!disposed) set({ importing: false }); });
    },
    async readAnnotation(id) { return client.request('library.annotation',{id}); },
    async saveAnnotation(id,details) { return client.request('library.saveAnnotation',{id,...details}); },
    async updateSetting(change) {
      if (!can('settings.update')) return;
      await client.request('settings.update',change);
      if(!disposed) void loadSnapshot(true);
    },
    windowCommand(method) {
      if (!can(method)) return;
      set({ windowError: null });
      const ready=method==="window.close"?editor.prepareLeave():Promise.resolve(true);
      void ready.then(ok=>ok?client.request(method,{}):undefined).catch((error: unknown) => {
        if (!isSuperseded(error)) set({ windowError: toErrorInfo(error) });
      });
    },

    dismissNotices() {
      set({ windowError: null, protocolIssue: null, error: state.connection === 'ready' ? null : state.error });
    },

    can,
    playback,
    editor,

    dispose() {
      if (disposed) return;
      // Close the native player while the transport can still carry the request.
      playback.dispose();
      disposed = true;
      clearSearchTimer();
      snapshotAbort?.abort();
      pageAbort?.abort();
      for (const unsubscribe of unsubscribers) unsubscribe();
      unsubscribers = [];
      listeners.clear();
      client.dispose();
    },
  };
}
