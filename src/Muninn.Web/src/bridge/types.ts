// Muninn Web/Core v1 contract types. Mirrors BRIDGE-V1; do not widen without a contract change.

export const PROTOCOL_VERSION = 1;

export const MAX_REQUEST_BYTES = 64 * 1024;
export const MAX_QUERY_LENGTH = 128;
export const MAX_PAGE_LIMIT = 100;

export const RECORDING_MODES = [
  'off',
  'armed',
  'gameTriggered',
  'manualDesktop',
  'unavailable',
  'recovering',
  'companion',
] as const;
export type RecordingMode = (typeof RECORDING_MODES)[number];

export const OVERLAP_MODES = ['Separate', 'ExtendPrevious', 'CombineAfterRecording'] as const;
export type OverlapMode = (typeof OVERLAP_MODES)[number];

export type SortOrder = 'newest' | 'oldest';

export interface RecordingState {
  mode: RecordingMode;
  running: boolean;
  summary: string;
  error: string | null;
}

export interface SettingsState {
  recordingEnabled: boolean;
  recordFps: number;
  theme: string | null;
  overlapMode: OverlapMode;
}

export interface Game {
  id: string;
  name: string;
  enabled: boolean | null;
  readiness: string | null;
  provider: string | null;
}

export interface GamesState {
  items: Game[];
  complete: boolean;
}

export interface LibraryFacet { name: string; count: number }
export interface LibraryFolder extends LibraryFacet { id: string; game: string | null }
export type LibraryFilter = 'all' | 'combined' | 'game' | 'tag' | 'folder';
export interface LibrarySummary {
  total: number;
  available: boolean;
  favorites: number;
  combined: number;
  indexedBytes: number;
  games: LibraryFacet[];
  tags: LibraryFacet[];
  folders: LibraryFolder[];
}

export interface AppSnapshot {
  revision: number;
  capabilities: string[];
  recording: RecordingState;
  settings: SettingsState;
  games: GamesState;
  library: LibrarySummary;
}

export interface Clip {
  id: string;
  title: string;
  game: string;
  capturedAt: string;
  durationSeconds: number | null;
  sizeBytes: number;
  favorite: boolean;
  combined: boolean;
  tags: string[];
  thumbnailUrl: string | null;
}

export interface LibraryPage {
  revision: number;
  total: number;
  items: Clip[];
}

export interface LibraryPageParams {
  offset: number;
  limit: number;
  query: string;
  sort: SortOrder;
  favorite: boolean;
  filter: LibraryFilter;
  filterValue: string;
}

export type EmptyObject = Record<string, never>;

export const PLAYBACK_STATUSES = ['loading', 'ready', 'ended', 'error'] as const;
export type PlaybackStatus = (typeof PLAYBACK_STATUSES)[number];

export const PLAYBACK_ACTIONS = [
  'play',
  'pause',
  'seek',
  'volume',
  'mute',
  'unmute',
  'stepForward',
  'stepBackward',
] as const;
export type PlaybackAction = (typeof PLAYBACK_ACTIONS)[number];

/** All must be advertised before a native viewer is opened. */
export const PLAYBACK_SESSION_CAPABILITIES = [
  'playback.open',
  'playback.state',
  'playback.layout',
  'playback.close',
] as const;
/** Without this the viewer is watch-only and every playback control stays disabled. */
export const PLAYBACK_COMMAND_CAPABILITY = 'playback.command';

export interface PlaybackState {
  id: string;
  status: PlaybackStatus;
  paused: boolean;
  positionSeconds: number | null;
  durationSeconds: number | null;
  volume: number;
  muted: boolean;
  error: string | null;
}

/** Whole CSS pixels relative to the WebView2 content origin. */
export interface PlaybackLayout {
  x: number;
  y: number;
  width: number;
  height: number;
  viewportWidth: number;
  viewportHeight: number;
  hidden: boolean;
}

export interface PlaybackIdParams {
  id: string;
}

export type PlaybackLayoutParams = PlaybackIdParams & PlaybackLayout;

export interface PlaybackCommandParams {
  id: string;
  action: PlaybackAction;
  value: number | null;
}

export interface MediaRange { start: number; end: number }
export interface EditCrop { x: number; y: number; w: number; h: number }
export interface EditTrack { index: number; gain: number }
export interface EditSource { duration: number; width: number; height: number; tracks: { index: number; name: string; channels: number }[] }
export interface EditSelection {
  id: string; ranges: MediaRange[]; crop: EditCrop | null; tracks: EditTrack[];
  format: 'mp4' | 'mkv'; quality: 'best' | 'high' | 'good' | 'small' | 'size'; sizeMB: number | null;
}
export interface EditDraft {
  revision: string | null;
  selection: Pick<EditSelection,'ranges'|'crop'|'tracks'> | null;
  position: number | null;
}
export interface ExportJob {
  id: string; name: string; state: 'queued' | 'running' | 'retrying' | 'validating' | 'completed' | 'failed' | 'cancelled';
  progress: number | null; message: string | null; share: boolean;
}
export type SettingChange = {name:'recordingEnabled';value:boolean} | {name:'recordFps';value:number} |
  {name:'theme';value:'Dark'|'Light'|'Amoled'} | {name:'overlapMode';value:OverlapMode};
export interface ClipAnnotation {
  revision:string; title:string|null; game:string; favorite:boolean; tags:string[];
  bookmarks:{id:string|null;seconds:number;label:string}[];
}
export type ReplacementItem = {id:string;name:string;state:'undoAvailable'|'restored'|'indexPending'|'needsAttention';retainedBytes:number;canUndo:boolean};
export interface MethodMap {
  'library.annotation': {params:PlaybackIdParams;result:ClipAnnotation};
  'library.saveAnnotation': {params:ClipAnnotation & PlaybackIdParams;result:ClipAnnotation};
  'settings.update': {params:SettingChange;result:SettingsState};
  'editor.inspect': { params: PlaybackIdParams; result: EditSource };
  'editor.waveform': { params: {id:string;index:number}; result: {peaks:number[]} };
  'editor.readDraft': { params: PlaybackIdParams; result: EditDraft };
  'editor.saveDraft': { params: { selection: EditSelection; revision: string|null; position: number }; result: EditDraft };
  'editor.export': { params: EditSelection; result: ExportJob };
  'editor.replace': { params: EditSelection; result: ExportJob };
  'editor.replacements': { params: EmptyObject; result: { items: ReplacementItem[] } };
  'editor.undoReplacement': { params: PlaybackIdParams; result: ExportJob };
  'editor.share': { params: EditSelection; result: ExportJob };
  'editor.copyShare': { params: PlaybackIdParams; result: EmptyObject };
  'editor.jobs': { params: EmptyObject; result: { items: ExportJob[] } };
  'editor.cancel': { params: PlaybackIdParams; result: EmptyObject };
  'library.import': { params: EmptyObject; result: { queued: boolean } };
  'app.snapshot': { params: EmptyObject; result: AppSnapshot };
  'library.page': { params: LibraryPageParams; result: LibraryPage };
  'window.minimize': { params: EmptyObject; result: EmptyObject };
  'window.toggleMaximize': { params: EmptyObject; result: EmptyObject };
  'window.close': { params: EmptyObject; result: EmptyObject };
  'window.fullscreen': { params:{enabled:boolean};result:{enabled:boolean} };
  'ui.ready': { params: EmptyObject; result: EmptyObject };
  'ui.presented': { params: EmptyObject; result: EmptyObject };
  'playback.open': { params: PlaybackIdParams; result: PlaybackState };
  'playback.state': { params: PlaybackIdParams; result: PlaybackState };
  'playback.layout': { params: PlaybackLayoutParams; result: EmptyObject };
  'playback.command': { params: PlaybackCommandParams; result: PlaybackState };
  'playback.edit': { params: {id:string;selection:EditSelection|null}; result:EmptyObject };
  'playback.resetViewport': { params:PlaybackIdParams;result:EmptyObject };
  'playback.close': { params: PlaybackIdParams; result: EmptyObject };
}

export type Method = keyof MethodMap;
export type WindowMethod = 'window.minimize' | 'window.toggleMaximize' | 'window.close';

/** Capability advertised by the host only when a real scoped thumbnail route exists. */
export const THUMBNAIL_CAPABILITY = 'media.thumbnail';

export type BridgeEvent =
  | { v: 1; event: 'recording.changed'; revision: number; data: { recording: RecordingState } }
  | { v: 1; event: 'library.invalidated'; revision: number; data: EmptyObject }
  | { v: 1; event: 'playback.invalidated'; revision: number; data: { id: string } }
  | { v: 1; event: 'settings.changed'; revision: number; data: { settings: SettingsState } };

export type BridgeResponse =
  | { v: 1; id: string; ok: true; result: unknown }
  | { v: 1; id: string; ok: false; error: { code: string; message: string } };
