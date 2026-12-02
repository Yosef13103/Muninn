import { railItems } from '../components/Rail';
import type { UiPatch, UiState } from '../state/ui';
import type { PlaybackAction, PlaybackState } from '../bridge/types';

export interface KeyInput {
  key: string;
  ctrlKey: boolean;
  metaKey: boolean;
  altKey: boolean;
  shiftKey: boolean;
}

export interface TransportShortcut { action: PlaybackAction; value?: number }

/** Preserve the different legacy Watch and Editor seek/step bindings. */
export function resolveTransportShortcut(input: KeyInput, ui: UiState, media: PlaybackState, repeat = false): TransportShortcut[] | null {
  if (ui.captureMenu || ui.drawer || input.altKey || input.metaKey || !['player', 'quick', 'adv'].includes(ui.screen) || !['ready', 'ended'].includes(media.status)) return null;
  const key = input.key.toLowerCase();
  const watch = ui.screen === 'player';
  const seek = (delta: number): TransportShortcut[] | null => media.positionSeconds !== null && media.durationSeconds !== null && media.durationSeconds > 0
    ? [{ action: 'seek', value: Math.max(0, Math.min(media.durationSeconds, media.positionSeconds + delta)) }] : null;
  if (key === 'arrowleft' || key === 'arrowright') {
    const direction = key === 'arrowleft' ? -1 : 1;
    if (input.ctrlKey && (watch || input.shiftKey)) return null;
    if (!watch && !input.ctrlKey && !input.shiftKey) return [{ action: direction < 0 ? 'stepBackward' : 'stepForward' }];
    return seek(direction * (input.shiftKey ? 1 : 5));
  }
  if (input.ctrlKey || input.shiftKey) return null;
  if (key === ' ' || (watch && key === 'k')) {
    if (repeat) return null;
    if (media.status === 'ended') return [{ action: 'seek', value: 0 }, { action: 'play' }];
    return [{ action: media.paused ? 'play' : 'pause' }];
  }
  if (key === 'm' && !repeat) return [{ action: media.muted ? 'unmute' : 'mute' }];
  if (!watch) return null;
  if (key === 'j' || key === 'l') return seek(key === 'j' ? -10 : 10);
  if (key === 'pageup' || key === 'pagedown') return [{ action: key === 'pageup' ? 'stepBackward' : 'stepForward' }];
  if (key === 'arrowup' || key === 'arrowdown') return [{ action: 'volume', value: Math.max(0, Math.min(100, media.volume + (key === 'arrowup' ? 5 : -5))) }];
  return null;
}

export type ShortcutAction = { type: 'focusSearch' } | { type: 'update'; patch: UiPatch };

export function resolveShortcut(input: KeyInput, ui: UiState): ShortcutAction | null {
  const command = (input.ctrlKey || input.metaKey) && !input.altKey && !input.shiftKey;
  if (command && input.key.toLowerCase() === 'k') return { type: 'focusSearch' };
  if (command) {
    const item = railItems(ui.lastEdit).find((candidate) => candidate.key === input.key);
    return item ? { type: 'update', patch: { screen: item.screen } } : null;
  }
  if (input.key !== 'Escape') return null;
  if(ui.fullscreen)return {type:'update',patch:{fullscreen:false}};
  if (ui.captureMenu) return { type: 'update', patch: { captureMenu: false } };
  if (ui.drawer) return { type: 'update', patch: { drawer: false } };
  if (ui.screen === 'player' || ui.screen === 'quick' || ui.screen === 'adv') {
    return { type: 'update', patch: { screen: 'clips' } };
  }
  if (ui.screen === 'games' && ui.selectedGameId !== null) {
    return { type: 'update', patch: { selectedGameId: null } };
  }
  return null;
}
