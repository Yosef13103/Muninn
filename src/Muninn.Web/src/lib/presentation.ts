// Maps host data and viewport size onto the canonical CSS classes.
import type { RecordingState } from '../bridge/types';
import type { ThumbSize, UiState } from '../state/ui';

export type WidthClass = '' | 'w-1100' | 'w-900';
export type ThemeName = 'dark' | 'light' | 'onyx';

export function widthClass(width: number): WidthClass {
  if (width < 1000) return 'w-900';
  if (width < 1260) return 'w-1100';
  return '';
}

/** Unknown or missing host themes fall back to the design default (Dark). */
export function themeName(theme: string | null | undefined): ThemeName {
  const value = (theme ?? '').toLowerCase();
  if (value.includes('onyx')) return 'onyx';
  if (value.includes('light')) return 'light';
  return 'dark';
}

export function appClass(width: number, theme: string | null | undefined, ui: UiState): string {
  return [
    'app',
    `t-${themeName(theme)}`,
    'a-violet',
    widthClass(width),
    ui.dense ? 'dense' : '',
    ui.reduceMotion ? 'rm' : '',
  ]
    .filter(Boolean)
    .join(' ');
}

const MIN_CARD: Record<ThumbSize, number> = { s: 190, m: 250, l: 330 };

/** Same column arithmetic as the approved design, fed by the real viewport. */
export function gridColumns(width: number, size: ThumbSize, dense: boolean, sideShown: boolean): number {
  const narrow = widthClass(width) === 'w-900';
  const side = sideShown && !narrow ? (dense ? 228 : 248) : 0;
  const available = width - (narrow ? 56 : 68) - side - 40;
  const columns = Math.floor((available + 16) / (MIN_CARD[size] + 16));
  return Math.max(2, Math.min(6, columns));
}

export interface CaptureStatus {
  label: string;
  title: string;
  dot: string;
  chip: string;
}

const status = (label: string, title: string, dot: string, chip = ''): CaptureStatus => ({
  label,
  title,
  dot: `rdot ${dot}`,
  chip: chip ? `cchip ${chip}` : 'cchip',
});

export function captureStatus(recording: RecordingState | null): CaptureStatus {
  if (!recording) return status('Status unknown', 'Capture status has not been received', 'off');
  if (recording.error !== null) return status('Capture problem', 'Recording reported a problem', 'error', 'st-error');
  switch (recording.mode) {
    case 'off':
      return status('Replay off', 'Instant replay is off', 'off');
    case 'armed':
      return status('Armed', 'Waiting for an eligible game', 'off');
    case 'gameTriggered':
      return recording.running
        ? status('Recording game', 'Recording a game', 'ready')
        : status('Game · not running', 'Game capture is not running', 'off');
    case 'manualDesktop':
      return recording.running
        ? status('Recording desktop', 'Manual desktop recording', 'ready')
        : status('Desktop · not running', 'Desktop capture is not running', 'off');
    case 'recovering':
      return status('Recovering…', 'Recording is recovering', 'saving', 'st-paused');
    case 'unavailable':
      return status('Capture unavailable', 'Capture is unavailable', 'paused', 'st-paused');
    case 'companion':
      return status('Companion mode', 'Companion mode', 'off');
  }
}
