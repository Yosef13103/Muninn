// Settings information architecture from the approved design. Only rows with a `live`
// reader are backed by the v1 snapshot; every other row is shown without a value.
import type { SettingsState } from '../bridge/types';
import { OVERLAP_LABELS } from '../lib/format';
import type { SettingsSectionKey } from '../state/ui';

export type LiveValue =
  | { kind: 'toggle'; on: boolean }
  | { kind: 'seg'; options: string[]; selected: string };

export interface SettingsRow {
  label: string;
  desc?: string;
  kind: 'toggle' | 'seg' | 'select' | 'action' | 'path' | 'info';
  options?: string[];
  live?: (settings: SettingsState) => LiveValue;
  /** View preferences held by this window only. */
  local?: 'density' | 'size' | 'motion';
}

export interface SettingsGroup {
  label: string;
  rows: SettingsRow[];
  block?: 'themes' | 'diagnostics';
}

export interface SettingsSection {
  key: SettingsSectionKey;
  title: string;
  icon: string;
  desc: string;
  planned?: boolean;
  groups: SettingsGroup[];
}

const row = (kind: SettingsRow['kind'], label: string, desc?: string, options?: string[]): SettingsRow => ({
  kind,
  label,
  ...(desc ? { desc } : {}),
  ...(options ? { options } : {}),
});

const FPS_OPTIONS = [30, 60, 120, 144];

const frameRate: SettingsRow = {
  kind: 'seg',
  label: 'Frame rate',
  desc: 'Frames per second recorded. Match your game or lower it for a lighter load.',
  options: FPS_OPTIONS.map(String),
  live: (settings) => {
    const values = FPS_OPTIONS.includes(settings.recordFps)
      ? FPS_OPTIONS
      : [...FPS_OPTIONS, settings.recordFps].sort((a, b) => a - b);
    return { kind: 'seg', options: values.map(String), selected: String(settings.recordFps) };
  },
};

export const SETTINGS_SECTIONS: Record<SettingsSectionKey, SettingsSection> = {
  recording: {
    key: 'recording',
    title: 'Recording',
    icon: 'target',
    desc: 'Instant replay keeps the last moments in memory. Nothing is written to disk until you save.',
    groups: [
      {
        label: 'Instant replay',
        rows: [
          {
            kind: 'toggle',
            label: 'Instant replay',
            desc: 'Whether recording is enabled in your settings.',
            live: (settings) => ({ kind: 'toggle', on: settings.recordingEnabled }),
          },
          row('select', 'Clip length', 'How far back Save clip reaches.'),
          row('toggle', 'Pause while the game is minimized', 'The replay so far is kept.'),
        ],
      },
      {
        label: 'Saved clips',
        rows: [
          {
            kind: 'seg',
            label: 'Overlapping saves',
            desc: 'What happens when two saves cover the same moment.',
            options: Object.values(OVERLAP_LABELS),
            live: (settings) => ({
              kind: 'seg',
              options: Object.values(OVERLAP_LABELS),
              selected: OVERLAP_LABELS[settings.overlapMode],
            }),
          },
        ],
      },
      {
        label: 'Desktop recording',
        rows: [row('select', 'Screen for manual capture', 'Only allowed displays are offered.')],
      },
    ],
  },
  quality: {
    key: 'quality',
    title: 'Video quality',
    icon: 'film',
    desc: 'Bigger files don’t automatically mean smoother footage. Start with a preset; adjust details only if you need to.',
    groups: [
      { label: 'Preset', rows: [row('seg', 'Preset', undefined, ['Performance', 'Balanced', 'Quality'])] },
      {
        label: 'Details',
        rows: [
          frameRate,
          row('select', 'Picture size', 'Resolution of recorded video.'),
          row('select', 'Aspect ratio', 'Custom ratios record a centred area of the allowed display.'),
        ],
      },
      { label: 'Advanced', rows: [row('select', 'Encoder'), row('action', 'Hardware check')] },
    ],
  },
  capture: {
    key: 'capture',
    title: 'Capture & displays',
    icon: 'display',
    desc: 'Where Muninn is allowed to record, and how.',
    groups: [
      {
        label: 'Displays',
        rows: [row('info', 'Allowed displays', 'Muninn only records displays you allow.')],
      },
      { label: 'Capture method', rows: [row('select', 'Method')] },
    ],
  },
  audio: {
    key: 'audio',
    title: 'Audio',
    icon: 'volume',
    desc: 'Record Game, Chat, Media and microphone separately, then choose how loud each is in new clips.',
    groups: [
      {
        label: 'Sources',
        rows: [row('toggle', 'Save sources on separate tracks'), row('info', 'Audio sources and levels')],
      },
    ],
  },
  camera: {
    key: 'camera',
    title: 'Camera',
    icon: 'camera',
    desc: 'Add your face to clips as a picture-in-picture overlay. Off unless you turn it on.',
    planned: true,
    groups: [{ label: 'Camera overlay', rows: [row('toggle', 'Record camera with clips')] }],
  },
  hotkeys: {
    key: 'hotkeys',
    title: 'Hotkeys',
    icon: 'kbd',
    desc: 'Select a shortcut to change it.',
    groups: [
      {
        label: 'Recording hotkeys',
        rows: [
          row('action', 'Save clip'),
          row('action', 'Toggle recording'),
          row('action', 'Toggle desktop recording'),
          row('action', 'Switch recording display'),
        ],
      },
    ],
  },
  notifications: {
    key: 'notifications',
    title: 'Notifications',
    icon: 'bell',
    desc: 'How Muninn lets you know something happened while you play.',
    groups: [
      {
        label: 'When a clip is saved',
        rows: [row('toggle', 'Play a sound'), row('toggle', 'Show a notice in game')],
      },
      { label: 'Problems and jobs', rows: [row('toggle', 'Alert me if recording stops')] },
    ],
  },
  storage: {
    key: 'storage',
    title: 'Storage & library',
    icon: 'drive',
    desc: 'Where clips live, how long deleted ones are kept, and tidy-up tools.',
    groups: [
      {
        label: 'Clips folder',
        rows: [row('path', 'Clips'), row('seg', 'Storage limit'), row('seg', 'Keep deleted clips'), row('path', 'Exports')],
      },
    ],
  },
  sharing: {
    key: 'sharing',
    title: 'Sharing',
    icon: 'share',
    desc: 'Defaults for Share and Export. Your recordings are never changed by sharing.',
    groups: [
      {
        label: 'Default share',
        rows: [row('seg', 'Quality'), row('toggle', 'Mix enabled tracks into one audio stream'), row('seg', 'After exporting')],
      },
    ],
  },
  general: {
    key: 'general',
    title: 'General',
    icon: 'sliders',
    desc: 'Startup, how clips open, and version.',
    groups: [
      { label: 'Startup', rows: [row('toggle', 'Start with Windows'), row('seg', 'When you close the window')] },
      { label: 'About', rows: [row('info', 'Version'), row('action', 'Updates')] },
    ],
  },
  appearance: {
    key: 'appearance',
    title: 'Appearance',
    icon: 'palette',
    desc: 'Theme comes from your settings. Layout choices apply to this window only and are not saved.',
    groups: [
      { label: 'Theme', rows: [], block: 'themes' },
      {
        label: 'Layout · this window only',
        rows: [
          { kind: 'seg', label: 'Density', desc: 'Compact fits more clips on screen.', local: 'density' },
          { kind: 'seg', label: 'Thumbnail size', local: 'size' },
          { kind: 'toggle', label: 'Reduce motion', desc: 'Removes animations. Also follows Windows.', local: 'motion' },
        ],
      },
    ],
  },
  diagnostics: {
    key: 'diagnostics',
    title: 'Diagnostics',
    icon: 'help',
    desc: 'For troubleshooting. Nothing here changes how you record.',
    groups: [
      { label: 'Connection', rows: [], block: 'diagnostics' },
      { label: 'Logs', rows: [row('action', 'Diagnostic bundle'), row('action', 'Log folder')] },
    ],
  },
};

export type SettingsNavEntry = SettingsSectionKey | 'games';

export const SETTINGS_NAV: { head: string; entries: SettingsNavEntry[] }[] = [
  { head: 'Capture', entries: ['recording', 'quality', 'capture', 'audio', 'camera', 'games'] },
  { head: 'Controls', entries: ['hotkeys', 'notifications'] },
  { head: 'Library', entries: ['storage', 'sharing'] },
  { head: 'App', entries: ['general', 'appearance', 'diagnostics'] },
];

export interface SettingsMatch {
  section: SettingsSection;
  rows: SettingsRow[];
}

export function searchSettings(query: string): SettingsMatch[] {
  const needle = query.trim().toLowerCase();
  if (!needle) return [];
  const matches: SettingsMatch[] = [];
  for (const section of Object.values(SETTINGS_SECTIONS)) {
    const rows = section.groups.flatMap((group) =>
      group.rows.filter((item) =>
        `${item.label} ${item.desc ?? ''} ${group.label} ${section.title}`.toLowerCase().includes(needle),
      ),
    );
    if (rows.length > 0) matches.push({ section, rows });
  }
  return matches;
}
