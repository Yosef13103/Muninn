/** Codes raised by the web client itself. Host errors carry their own codes. */
export type ClientErrorCode =
  | 'transport_unavailable'
  | 'unsupported'
  | 'invalid_request'
  | 'request_too_large'
  | 'too_many_requests'
  | 'send_failed'
  | 'invalid_response'
  | 'timeout'
  | 'cancelled'
  | 'disposed';

export interface ErrorInfo {
  code: string;
  message: string;
}

export class BridgeError extends Error {
  readonly code: string;
  readonly origin: 'host' | 'client';

  constructor(code: string, message: string, origin: 'host' | 'client' = 'client') {
    super(message);
    this.name = 'BridgeError';
    this.code = code;
    this.origin = origin;
  }
}

export function toErrorInfo(error: unknown): ErrorInfo {
  if (error instanceof BridgeError) return { code: error.code, message: error.message };
  // Never surface arbitrary exception text (it may carry paths or stack fragments).
  return { code: 'client_error', message: 'The interface hit an unexpected error.' };
}
