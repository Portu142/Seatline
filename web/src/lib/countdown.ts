/** How long a hold lasts at most; a countdown never shows more, whatever the clocks say. */
const MAX_HOLD_SECONDS = 600

/**
 * Whole seconds left until `expiresAt` (ISO instant), clamped to `[0, maxSeconds]`. `now` is the local epoch
 * milliseconds; `offsetMs` is how far the server clock is ahead of it (see `serverOffsetMs`).
 */
export function remainingSeconds(expiresAt: string, now: number, offsetMs = 0, maxSeconds = MAX_HOLD_SECONDS): number {
  const seconds = Math.ceil((Date.parse(expiresAt) - (now + offsetMs)) / 1000)
  return Math.min(maxSeconds, Math.max(0, seconds))
}

/** How far the server clock is ahead of the local one, from the server's `serverNow` read at `receivedAt`. */
export function serverOffsetMs(serverNow: string, receivedAt: number): number {
  return Date.parse(serverNow) - receivedAt
}

/** `605` becomes `"10:05"`, `5` becomes `"0:05"`. */
export function formatCountdown(seconds: number): string {
  const total = Math.max(0, Math.floor(seconds))
  const minutes = Math.floor(total / 60)
  return `${minutes}:${String(total % 60).padStart(2, '0')}`
}
