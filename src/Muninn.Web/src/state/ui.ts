// Transient, frontend-only view state. Nothing here is persisted or sent to the host.
import type { Clip } from '../bridge/types';

export type Screen = 'clips' | 'player' | 'quick' | 'adv' | 'games' | 'settings';
export type ThumbSize = 's' | 'm' | 'l';
export type GameFilter = 'all' | 'on' | 'off' | 'unknown';

export type SettingsSectionKey =
  | 'recording'
  | 'quality'
  | 'capture'
  | 'audio'
  | 'camera'
  | 'hotkeys'
  | 'notifications'
  | 'storage'
  | 'sharing'
  | 'general'
  | 'appearance'
  | 'diagnostics';

export interface UiState {
  screen: Screen;
  lastEdit: 'quick' | 'adv';
  settingsSection: SettingsSectionKey;
  settingsQuery: string;
  gameQuery: string;
  gameFilter: GameFilter;
  selectedGameId: string | null;
  selectedClip: Clip | null;
  captureMenu: boolean;
  drawer: boolean;
  dense: boolean;
  reduceMotion: boolean;
  size: ThumbSize;
  fullscreen: boolean;
}

export const initialUi: UiState = {
  screen: 'clips',
  lastEdit: 'quick',
  settingsSection: 'recording',
  settingsQuery: '',
  gameQuery: '',
  gameFilter: 'all',
  selectedGameId: null,
  selectedClip: null,
  captureMenu: false,
  drawer: false,
  dense: false,
  reduceMotion: false,
  size: 'm',
  fullscreen: false,
};

export type UiPatch = Partial<UiState>;

export function uiReducer(state: UiState, patch: UiPatch): UiState {
  const next = { ...state, ...patch };
  if (patch.screen !== undefined && patch.screen !== state.screen) {
    // Navigating closes transient layers.
    next.captureMenu = false;
    next.drawer = false;
    if(!['player','quick','adv'].includes(next.screen))next.fullscreen=false;
    if (patch.screen === 'quick' || patch.screen === 'adv') next.lastEdit = patch.screen;
  }
  return next;
}
