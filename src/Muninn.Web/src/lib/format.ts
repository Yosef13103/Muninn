import type { Clip, OverlapMode } from '../bridge/types';

export function formatDuration(seconds: number | null): string {
  if (seconds === null) return '—';
  const total = Math.round(seconds);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = String(total % 60).padStart(2, '0');
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${s}` : `${m}:${s}`;
}

export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${Math.round(bytes)} B`;
  const units = ['KB', 'MB', 'GB', 'TB'];
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  const digits = value >= 100 ? 0 : 1;
  return `${value.toFixed(digits)} ${units[unit] ?? 'TB'}`;
}

export function formatTime(iso: string): string {
  return new Date(iso).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
}

export function formatDateTime(iso: string): string {
  return new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
}

const dayKey = (date: Date): string => `${date.getFullYear()}-${date.getMonth() + 1}-${date.getDate()}`;

export function dayLabel(iso: string, now: Date): string {
  const date = new Date(iso);
  if (dayKey(date) === dayKey(now)) return 'Today';
  const yesterday = new Date(now.getFullYear(), now.getMonth(), now.getDate() - 1);
  if (dayKey(date) === dayKey(yesterday)) return 'Yesterday';
  return date.toLocaleDateString(undefined, {
    weekday: 'long',
    month: 'long',
    day: 'numeric',
    year: date.getFullYear() === now.getFullYear() ? undefined : 'numeric',
  });
}

export interface DayGroup {
  key: string;
  label: string;
  meta: string;
  clips: Clip[];
}

/** Groups by local calendar day while keeping the host's ordering. */
export function groupByDay(clips: readonly Clip[], now: Date): DayGroup[] {
  const days = new Map<string, Clip[]>();
  for (const clip of clips) {
    const key = dayKey(new Date(clip.capturedAt));
    const bucket = days.get(key);
    if (bucket) bucket.push(clip);
    else days.set(key, [clip]);
  }
  return Array.from(days, ([key, bucket]) => {
    let total = 0;
    let known = true;
    for (const clip of bucket) {
      if (clip.durationSeconds === null) known = false;
      else total += clip.durationSeconds;
    }
    const count = `${bucket.length} ${bucket.length === 1 ? 'clip' : 'clips'}`;
    const first = bucket[0];
    return {
      key,
      label: first ? dayLabel(first.capturedAt, now) : key,
      meta: known ? `${count} · ${formatDuration(total)}` : count,
      clips: bucket,
    };
  });
}

export function initial(name: string): string {
  const first = Array.from(name.trim())[0];
  return first ? first.toLocaleUpperCase() : '?';
}

const SWATCHES = ['#2f6f4f', '#7c3aed', '#b45309', '#0f766e', '#be185d', '#2563eb', '#64748b', '#9f1239'];

/** Presentation-only colour derived from the name; not game data. */
export function swatch(name: string): string {
  let hash = 0;
  for (let i = 0; i < name.length; i += 1) hash = (hash * 31 + name.charCodeAt(i)) >>> 0;
  return SWATCHES[hash % SWATCHES.length] ?? '#64748b';
}

export const OVERLAP_LABELS: Record<OverlapMode, string> = {
  Separate: 'Keep separate',
  ExtendPrevious: 'Extend previous',
  CombineAfterRecording: 'Combine after recording',
};
