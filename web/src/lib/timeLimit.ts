/**
 * A signal that aborts after `ms` with a TimeoutError. An older browser has no `AbortSignal.timeout`, and calling it there
 * would fail like a request without a connection.
 */
export function timeLimit(ms: number): AbortSignal {
  if (typeof AbortSignal.timeout === 'function') return AbortSignal.timeout(ms)
  const controller = new AbortController()
  setTimeout(() => controller.abort(new DOMException('The time limit passed.', 'TimeoutError')), ms)
  return controller.signal
}
