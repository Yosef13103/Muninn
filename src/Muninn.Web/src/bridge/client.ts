// Correlated, bounded, cancellable request transport over the WebView2 message object.
import { BridgeError } from './errors';
import { ID_PATTERN, SchemaError, isRecord, parseEvent, parseParams, parseResponse, parseResult } from './schema';
import { MAX_REQUEST_BYTES, PROTOCOL_VERSION } from './types';
import type { BridgeEvent, Method, MethodMap } from './types';

export interface MessagePortLike {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
  removeEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
}

export interface RequestOptions {
  signal?: AbortSignal;
  /** Optional shorter deadline for interactive requests. */
  timeoutMs?: number;
}

export interface BridgeClient {
  readonly available: boolean;
  request<M extends Method>(
    method: M,
    params: MethodMap[M]['params'],
    options?: RequestOptions,
  ): Promise<MethodMap[M]['result']>;
  subscribe(listener: (event: BridgeEvent) => void): () => void;
  onProtocolError(listener: (detail: string) => void): () => void;
  pendingCount(): number;
  dispose(): void;
}

export interface ClientOptions {
  maxPending?: number;
  timeoutMs?: number;
  idPrefix?: string;
}

interface Pending {
  method: Method;
  resolve: (value: unknown) => void;
  reject: (error: BridgeError) => void;
  cleanup: () => void;
}

function randomPrefix(): string {
  const bytes = new Uint8Array(6);
  globalThis.crypto.getRandomValues(bytes);
  return `w${Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('')}`;
}

export function createBridgeClient(port: MessagePortLike | null, options: ClientOptions = {}): BridgeClient {
  const maxPending = options.maxPending ?? 16;
  const timeoutMs = options.timeoutMs ?? 20000;
  const prefix = options.idPrefix ?? randomPrefix();
  const pending = new Map<string, Pending>();
  const listeners = new Set<(event: BridgeEvent) => void>();
  const protocolListeners = new Set<(detail: string) => void>();
  let sequence = 0;
  let lastEventRevision = -1;
  let disposed = false;

  const nextId = (): string => {
    sequence += 1;
    return `${prefix}-${sequence.toString(36)}`;
  };

  const reportProtocol = (detail: string): void => {
    for (const listener of protocolListeners) listener(detail);
  };

  const take = (id: string): Pending | undefined => {
    const entry = pending.get(id);
    if (entry) {
      pending.delete(id);
      entry.cleanup();
    }
    return entry;
  };

  const sendCancel = (target: string): void => {
    if (!port) return;
    try {
      port.postMessage({ v: PROTOCOL_VERSION, id: nextId(), method: 'request.cancel', params: { id: target } });
    } catch {
      // Best effort: the local request is already settled.
    }
  };

  const abandon = (id: string, code: 'timeout' | 'cancelled' | 'disposed', message: string): void => {
    const entry = take(id);
    if (!entry) return;
    sendCancel(id);
    entry.reject(new BridgeError(code, message));
  };

  const onMessage = (message: { data: unknown }): void => {
    if (disposed) return;
    const data = message.data;
    if (!isRecord(data)) {
      reportProtocol('Ignored a non-object host message.');
      return;
    }

    if ('event' in data) {
      let event: BridgeEvent;
      try {
        event = parseEvent(data);
      } catch (error) {
        reportProtocol(`Host event: ${error instanceof SchemaError ? error.message : 'Invalid event.'}`);
        return;
      }
      if (event.revision <= lastEventRevision) return;
      lastEventRevision = event.revision;
      for (const listener of listeners) listener(event);
      return;
    }

    const id = data.id;
    if (typeof id !== 'string' || !ID_PATTERN.test(id)) {
      reportProtocol('Ignored a host message without a valid request id.');
      return;
    }
    // Unknown ids are late replies to cancelled requests or cancel acknowledgements.
    if (!pending.has(id)) return;
    const entry = take(id);
    if (!entry) return;
    try {
      const response = parseResponse(data);
      if (response.ok) {
        entry.resolve(parseResult(entry.method, response.result));
      } else {
        entry.reject(new BridgeError(response.error.code, response.error.message, 'host'));
      }
    } catch (error) {
      const detail = `${entry.method}: ${error instanceof SchemaError ? error.message : 'Invalid response.'}`;
      reportProtocol(detail);
      entry.reject(new BridgeError('invalid_response', `The host sent an invalid reply (${detail}).`));
    }
  };

  port?.addEventListener('message', onMessage);

  return {
    available: port !== null,

    request<M extends Method>(
      method: M,
      params: MethodMap[M]['params'],
      requestOptions: RequestOptions = {},
    ): Promise<MethodMap[M]['result']> {
      type Result = MethodMap[M]['result'];
      const fail = (code: string, text: string): Promise<Result> => Promise.reject(new BridgeError(code, text));

      if (disposed) return fail('disposed', 'The interface is closing.');
      const transport = port;
      if (!transport) return fail('transport_unavailable', 'Not connected to the Muninn host.');
      const signal = requestOptions.signal;
      if (signal?.aborted) return fail('cancelled', 'Request cancelled.');
      if (pending.size >= maxPending) return fail('too_many_requests', 'Too many requests are already waiting.');

      let checked: object;
      try {
        checked = parseParams(method, params);
      } catch (error) {
        return fail('invalid_request', error instanceof Error ? error.message : 'Invalid request.');
      }

      const id = nextId();
      const envelope = { v: PROTOCOL_VERSION, id, method, params: checked };
      if (new TextEncoder().encode(JSON.stringify(envelope)).byteLength > MAX_REQUEST_BYTES) {
        return fail('request_too_large', 'Request exceeds the transport limit.');
      }

      return new Promise<Result>((resolve, reject) => {
        const onAbort = (): void => abandon(id, 'cancelled', 'Request cancelled.');
        const cap = method === 'library.import' && options.timeoutMs === undefined ? 300000 : timeoutMs;
        const deadline = Math.min(cap, Math.max(250, Number.isFinite(requestOptions.timeoutMs) ? requestOptions.timeoutMs! : cap));
        const timer = setTimeout(() => abandon(id, 'timeout', 'The host did not reply in time.'), deadline);
        pending.set(id, {
          method,
          resolve: resolve as (value: unknown) => void,
          reject,
          cleanup: () => {
            clearTimeout(timer);
            signal?.removeEventListener('abort', onAbort);
          },
        });
        signal?.addEventListener('abort', onAbort, { once: true });
        try {
          transport.postMessage(envelope);
        } catch {
          take(id)?.reject(new BridgeError('send_failed', 'The request could not be sent to the host.'));
        }
      });
    },

    subscribe(listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },

    onProtocolError(listener) {
      protocolListeners.add(listener);
      return () => {
        protocolListeners.delete(listener);
      };
    },

    pendingCount: () => pending.size,

    dispose() {
      if (disposed) return;
      for (const id of Array.from(pending.keys())) abandon(id, 'disposed', 'The interface is closing.');
      disposed = true;
      port?.removeEventListener('message', onMessage);
      listeners.clear();
      protocolListeners.clear();
    },
  };
}

/** Returns the WebView2 message object, or null when not hosted. Never fabricates one. */
export function hostPort(scope: unknown = globalThis): MessagePortLike | null {
  const candidate = (scope as { chrome?: { webview?: Partial<MessagePortLike> } }).chrome?.webview;
  if (
    candidate &&
    typeof candidate.postMessage === 'function' &&
    typeof candidate.addEventListener === 'function' &&
    typeof candidate.removeEventListener === 'function'
  ) {
    return candidate as MessagePortLike;
  }
  return null;
}
