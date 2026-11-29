import type { MyHold, SeatState } from './purchase'

export const MAX_SEATS = 8

/** Adds or removes a seat. A 9th seat is refused and flagged so the page can say why. */
export function toggleSeat(selected: string[], seatId: string): { selected: string[]; limitReached: boolean } {
  if (selected.includes(seatId)) {
    return { selected: selected.filter((id) => id !== seatId), limitReached: false }
  }
  if (selected.length >= MAX_SEATS) return { selected, limitReached: true }
  return { selected: [...selected, seatId], limitReached: false }
}

/** Removes the seats the server reported as taken, keeping the rest of the selection. */
export function applyTakenSeats(selected: string[], takenIds: string[]): { selected: string[]; dropped: string[] } {
  const taken = new Set(takenIds)
  return {
    selected: selected.filter((id) => !taken.has(id)),
    dropped: selected.filter((id) => taken.has(id)),
  }
}

/** False when any seat of my hold was reported `available`: the hold is gone or has lost a seat. */
export function holdStillMine(hold: MyHold | null, changes: { id: string; state: SeatState }[]): boolean {
  if (!hold) return true
  const mine = new Set(hold.seats.map((seat) => seat.id))
  return !changes.some((change) => change.state === 'available' && mine.has(change.id))
}

/**
 * True when a seat outside `known` (my current hold plus my hold request in flight) became `held`. It may be a hold
 * I made in another tab, so the page asks my-hold again instead of assuming someone else took the seat.
 */
export function heldOutside(known: ReadonlySet<string>, changes: { id: string; state: SeatState }[]): boolean {
  return changes.some((change) => change.state === 'held' && !known.has(change.id))
}

const key = (screeningId: string) => `seatline.selection.${screeningId}`

/** Selection survives a reload (e.g. coming back from the payment page) for the same tab only. */
export function loadSelection(screeningId: string): string[] {
  try {
    const raw = sessionStorage.getItem(key(screeningId))
    const parsed: unknown = raw ? JSON.parse(raw) : []
    return Array.isArray(parsed) ? parsed.filter((id): id is string => typeof id === 'string') : []
  } catch {
    return []
  }
}

export function saveSelection(screeningId: string, ids: string[]): void {
  try {
    sessionStorage.setItem(key(screeningId), JSON.stringify(ids))
  } catch {
    // Storage unavailable (private mode, quota): the selection just will not survive a reload.
  }
}

export function clearSelection(screeningId: string): void {
  try {
    sessionStorage.removeItem(key(screeningId))
  } catch {
    // See saveSelection.
  }
}

const payingKey = (screeningId: string) => `seatline.payingHold.${screeningId}`

/**
 * True when the page left for the payment page while paying hold `marker` and, back on the screening page, that
 * hold is no longer the caller's live hold (gone, or replaced by another one): the hold ran out while paying.
 */
export function holdRanOutOnReturn(marker: string | null, myHold: MyHold | null): boolean {
  return marker !== null && myHold?.holdId !== marker
}

/** Remembers, for this tab, which hold was being paid when the page left for the payment page. */
export function markPayingHold(screeningId: string, holdId: string): void {
  try {
    sessionStorage.setItem(payingKey(screeningId), holdId)
  } catch {
    // See saveSelection: without storage there is just no "your hold ran out" notice on return.
  }
}

export function loadPayingHold(screeningId: string): string | null {
  try {
    return sessionStorage.getItem(payingKey(screeningId))
  } catch {
    return null
  }
}

export function clearPayingHold(screeningId: string): void {
  try {
    sessionStorage.removeItem(payingKey(screeningId))
  } catch {
    // See saveSelection.
  }
}
