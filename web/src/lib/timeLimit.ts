/**
 * A signal that aborts after `ms` with a TimeoutError, or as soon as `giveUp` does, with its reason. An older browser has
 * no `AbortSignal.timeout`, and calling it there would fail like a request without a connection.
 */
export function timeLimit(ms: number, giveUp?: AbortSignal): AbortSignal {
  const controller = new AbortController()
  if (giveUp?.aborted) {
    controller.abort(giveUp.reason)
    return controller.signal
  }
  let limit = controller.signal
  if (typeof AbortSignal.timeout === 'function') limit = AbortSignal.timeout(ms)
  else setTimeout(() => controller.abort(new DOMException('The time limit passed.', 'TimeoutError')), ms)
  if (!giveUp) return limit
  // `AbortSignal.any` is newer still.
  for (const signal of [limit, giveUp]) {
    signal.addEventListener('abort', () => controller.abort(signal.reason), { once: true })
  }
  return controller.signal
}
