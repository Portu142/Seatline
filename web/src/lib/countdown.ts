/** Whole seconds left until `expiresAt` (ISO instant), never negative. `now` is epoch milliseconds. */
export function remainingSeconds(expiresAt: string, now: number): number {
  return Math.max(0, Math.ceil((Date.parse(expiresAt) - now) / 1000))
}

/** `605` becomes `"10:05"`, `5` becomes `"0:05"`. */
export function formatCountdown(seconds: number): string {
  const total = Math.max(0, Math.floor(seconds))
  const minutes = Math.floor(total / 60)
  return `${minutes}:${String(total % 60).padStart(2, '0')}`
}
