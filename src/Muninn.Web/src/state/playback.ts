// One native player session at a time. Holds only what the host actually reported:
// no optimistic position, no simulated playback. Session object identity is the
// generation guard, so late replies for a replaced session change nothing.
import type { BridgeClient } from '../bridge/client';
import { BridgeError, toErrorInfo } from '../bridge/errors';
import type { ErrorInfo } from '../bridge/errors';
import { PLAYBACK_COMMAND_CAPABILITY, PLAYBACK_SESSION_CAPABILITIES } from '../bridge/types';
import type { PlaybackAction, PlaybackLayout, PlaybackState } from '../bridge/types';

/** Upper bound of 4 Hz; options may only slow polling down. */
export const MIN_POLL_MS = 250;
const MAX_POLL_FAILURES = 3;
const OPEN_TIMEOUT_MS = 10000;
const READY_TIMEOUT_MS = 10000;
const STATE_TIMEOUT_MS = 2500;
const MAX_QUEUED_COMMANDS = 4;

export type PlaybackPhase = 'idle' | 'opening' | 'active' | 'failed';

export interface PlaybackView {
  id: string | null;
  phase: PlaybackPhase;
  media: PlaybackState | null;
  /** Ended the session. */
  error: ErrorInfo | null;
  /** The last control failed; the session is still open. */
  commandError: ErrorInfo | null;
}

export interface PlaybackController {
  getState(): PlaybackView;
  subscribe(listener: () => void): () => void;
  open(id: string): void;
  close(id: string): void;
  layout(id: string, layout: PlaybackLayout): void;
  invalidate(id: string): void;
  command(id: string, action: PlaybackAction, value?: number): void;
  dispose(): void;
}

export interface PlaybackTimers {
  set(run: () => void, delayMs: number): unknown;
  clear(handle: unknown): void;
}

export interface PlaybackOptions {
  pollMs?: number;
  timers?: PlaybackTimers;
}

export const IDLE_PLAYBACK: PlaybackView = {
  id: null,
  phase: 'idle',
  media: null,
  error: null,
  commandError: null,
};

export function playbackSupported(capabilities: readonly string[]): boolean {
  return PLAYBACK_SESSION_CAPABILITIES.every((capability) => capabilities.includes(capability));
}

interface Command {
  action: PlaybackAction;
  value: number | null;
}

interface Session {
  id: string;
  openAbort: AbortController;
  readyTimer: { handle: unknown } | null;
  pollAbort: AbortController | null;
  invalidated: boolean;
  /** Order of state-producing requests, and the newest one applied. */
  issued: number;
  applied: number;
  desired: PlaybackLayout | null;
  sentKey: string | null;
  rejectedKey: string | null;
  hiddenSent: boolean;
  visibleInFlight: boolean;
  timer: { handle: unknown } | null;
  polling: boolean;
  failures: number;
  commanding: boolean;
  queue: Command[];
}

const defaultTimers: PlaybackTimers = {
  set: (run, delayMs) => setTimeout(run, delayMs),
  clear: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
};

const isSuperseded = (error: unknown): boolean =>
  error instanceof BridgeError && (error.code === 'cancelled' || error.code === 'disposed');

function normalize(action: PlaybackAction, value: number | undefined, media: PlaybackState): Command | null {
  if (action === 'seek') {
    const duration = media.durationSeconds;
    if (duration === null || value === undefined || !Number.isFinite(value)) return null;
    return { action, value: Math.min(duration, Math.max(0, value)) };
  }
  if (action === 'volume') {
    if (value === undefined || !Number.isFinite(value)) return null;
    return { action, value: Math.min(100, Math.max(0, value)) };
  }
  return { action, value: null };
}

export function createPlaybackController(
  client: BridgeClient,
  can: (capability: string) => boolean,
  options: PlaybackOptions = {},
): PlaybackController {
  const pollMs = Math.max(MIN_POLL_MS, options.pollMs ?? MIN_POLL_MS);
  const timers = options.timers ?? defaultTimers;
  const listeners = new Set<() => void>();
  let view = IDLE_PLAYBACK;
  let current: Session | null = null;
  let disposed = false;

  const set = (patch: Partial<PlaybackView>): void => {
    if (disposed) return;
    view = { ...view, ...patch };
    for (const listener of listeners) listener();
  };

  const sendClose = (id: string): void => {
    client.request('playback.close', { id }).catch(() => undefined);
  };

  const stopPoll = (session: Session): void => {
    if (session.timer) timers.clear(session.timer.handle);
    session.timer = null;
  };

  const release = (session: Session): void => {
    stopPoll(session);
    if (session.readyTimer) timers.clear(session.readyTimer.handle);
    session.readyTimer = null;
    session.pollAbort?.abort();
    session.openAbort.abort();
    session.queue = [];
    current = null;
    sendClose(session.id);
  };

  /** Closing also hides the native window and releases the host's source handles. */
  const fail = (session: Session, error: ErrorInfo): void => {
    if (session !== current) return;
    release(session);
    set({ phase: 'failed', media: null, error, commandError: null });
  };

  /** Returns false when the reply ended the session. */
  const apply = (session: Session, order: number, media: PlaybackState): boolean => {
    if (media.id !== session.id) {
      fail(session, { code: 'invalid_response', message: 'The player reported a different clip.' });
      return false;
    }
    if (order <= session.applied) return true;
    session.applied = order;
    if (media.status === 'error') {
      fail(session, { code: 'playback_error', message: media.error ?? 'The player reported an error.' });
      return false;
    }
    if (media.status === 'loading' && !session.readyTimer) {
      session.readyTimer = { handle: timers.set(() => {
        session.readyTimer = null;
        fail(session, { code: 'timeout', message: 'The native player did not become ready. Reopen this clip to retry.' });
      }, READY_TIMEOUT_MS) };
    } else if (media.status !== 'loading' && session.readyTimer) {
      timers.clear(session.readyTimer.handle);
      session.readyTimer = null;
    }
    if (view.phase !== 'active' || JSON.stringify(view.media) !== JSON.stringify(media)) {
      set({ phase: 'active', media });
    }
    return true;
  };

  const wantsPoll = (session: Session): boolean =>
    session === current && view.phase === 'active' &&
    (view.media?.status === 'loading' || session.invalidated ||
      (view.media?.paused === false && session.desired !== null && !session.desired.hidden));

  const schedulePoll = (session: Session): void => {
    if (!wantsPoll(session)) {
      stopPoll(session);
      return;
    }
    if (session.timer || session.polling) return;
    session.timer = {
      handle: timers.set(() => {
        session.timer = null;
        poll(session);
      }, pollMs),
    };
  };

  const poll = (session: Session): void => {
    if (!wantsPoll(session)) return;
    session.polling = true;
    session.invalidated = false;
    const abort = new AbortController();
    session.pollAbort = abort;
    const order = ++session.issued;
    client.request('playback.state', { id: session.id }, { signal: abort.signal, timeoutMs: STATE_TIMEOUT_MS }).then(
      (media) => {
        session.polling = false;
        if (session !== current) return;
        session.failures = 0;
        if (apply(session, order, media)) schedulePoll(session);
      },
      (error: unknown) => {
        session.polling = false;
        if (session !== current || isSuperseded(error)) return;
        session.failures += 1;
        if (session.failures >= MAX_POLL_FAILURES) fail(session, toErrorInfo(error));
        else schedulePoll(session);
      },
    );
  };

  /** Hiding is never queued behind another layout request. */
  const sendHidden = (session: Session, layout: PlaybackLayout): void => {
    if (session.hiddenSent) return;
    session.hiddenSent = true;
    session.sentKey = null;
    client
      .request('playback.layout', { id: session.id, ...layout, x: 0, y: 0, width: 0, height: 0, hidden: true })
      .catch(() => {
        session.hiddenSent = false;
      });
  };

  /** At most one visible layout is in flight; only the newest geometry follows it. */
  const flushLayout = (session: Session): void => {
    const desired = session.desired;
    if (session !== current || !desired || view.phase !== 'active') return;
    if (desired.hidden) {
      session.rejectedKey = null;
      sendHidden(session, desired);
      return;
    }
    const key = JSON.stringify(desired);
    if (session.visibleInFlight || key === session.sentKey || key === session.rejectedKey) return;
    session.visibleInFlight = true;
    session.sentKey = key;
    session.rejectedKey = null;
    session.hiddenSent = false;
    client.request('playback.layout', { id: session.id, ...desired }).then(
      () => {
        session.visibleInFlight = false;
        flushLayout(session);
      },
      () => {
        session.visibleInFlight = false;
        if (session !== current) return;
        session.rejectedKey = key;
        sendHidden(session, desired);
      },
    );
  };

  const pump = (session: Session): void => {
    if (session !== current || session.commanding) return;
    const command = session.queue.shift();
    if (!command) return;
    session.commanding = true;
    const order = ++session.issued;
    client.request('playback.command', { id: session.id, ...command }).then(
      (media) => {
        session.commanding = false;
        if (session !== current || !apply(session, order, media)) return;
        if (view.commandError) set({ commandError: null });
        pump(session);
        schedulePoll(session);
      },
      (error: unknown) => {
        session.commanding = false;
        if (session !== current || isSuperseded(error)) return;
        // Later queued controls assumed this one worked.
        session.queue = [];
        set({ commandError: toErrorInfo(error) });
      },
    );
  };

  return {
    getState: () => view,

    subscribe(listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },

    open(id) {
      if (disposed || current?.id === id) return;
      if (!PLAYBACK_SESSION_CAPABILITIES.every((capability) => can(capability))) return;
      if (current) release(current);
      const session: Session = {
        id,
        openAbort: new AbortController(),
        readyTimer: null,
        pollAbort: null,
        invalidated: false,
        issued: 0,
        applied: 0,
        desired: null,
        sentKey: null,
        rejectedKey: null,
        hiddenSent: false,
        visibleInFlight: false,
        timer: null,
        polling: false,
        failures: 0,
        commanding: false,
        queue: [],
      };
      current = session;
      set({ ...IDLE_PLAYBACK, id, phase: 'opening' });
      const order = ++session.issued;
      client.request('playback.open', { id }, { signal: session.openAbort.signal, timeoutMs: OPEN_TIMEOUT_MS }).then(
        (media) => {
          if (session !== current) {
            // A stale open must not leave a player behind, nor close a newer session for the same clip.
            if (current?.id !== id) sendClose(id);
            return;
          }
          if (!apply(session, order, media)) return;
          flushLayout(session);
          schedulePoll(session);
        },
        (error: unknown) => {
          if (!isSuperseded(error)) fail(session, toErrorInfo(error));
        },
      );
    },

    close(id) {
      if (current) {
        if (current.id !== id) return;
        release(current);
      } else if (view.id !== id) {
        return;
      }
      set(IDLE_PLAYBACK);
    },

    layout(id, layout) {
      const session = current;
      if (!session || session.id !== id) return;
      session.desired = layout;
      flushLayout(session);
      schedulePoll(session);
    },

    invalidate(id) {
      const session = current;
      if (!session || session.id !== id) return;
      // An invalidation carries no state: a delayed notification can only query the current player.
      session.invalidated = true;
      schedulePoll(session);
    },

    command(id, action, value) {
      const session = current;
      if (!session || session.id !== id || view.phase !== 'active' || !view.media || view.media.status === 'loading') return;
      if (!can(PLAYBACK_COMMAND_CAPABILITY)) return;
      const command = normalize(action, value, view.media);
      if (!command) return;
      // Slider drags collapse to the newest value.
      if (command.action === 'seek' || command.action === 'volume') {
        const last = session.queue[session.queue.length - 1];
        if (last?.action === command.action) session.queue.pop();
      }
      if (session.queue.length >= MAX_QUEUED_COMMANDS) return;
      session.queue.push(command);
      pump(session);
    },

    dispose() {
      if (disposed) return;
      if (current) release(current);
      disposed = true;
      view = IDLE_PLAYBACK;
      listeners.clear();
    },
  };
}
