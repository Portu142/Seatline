import type { DoorStore } from './store'

/** What can be known of the door's store without waiting for it. `localStorage` answers at once, also as the page closes. */
const WAITING_KEY = 'seatline.doorWaiting'
const FORGET_KEY = 'seatline.doorForgetList'

/**
 * How many admissions seem to wait to be sent from this phone. The store may say otherwise: this only decides whether
 * to ask it before signing out.
 */
export const waitingHint = (): number => Number(localStorage.getItem(WAITING_KEY)) || 0

export function hintWaiting(count: number) {
  if (count === 0) return localStorage.removeItem(WAITING_KEY)
  try {
    localStorage.setItem(WAITING_KEY, String(count))
  } catch {
    // Without space nobody is asked before signing out.
  }
}

/**
 * The same store, keeping both: `waiting` puts the hint right, an admission counts before anybody reads it, and a list
 * that has to be deleted is not there for whoever signs in next, until another takes its place.
 */
export function withMarks(store: DoorStore): DoorStore {
  /** The mark there was when each turn was given. */
  const marks = new Map<number, string>()
  return {
    ...store,
    readList: async (now) => (isListToForget() ? null : store.readList(now)),
    beginList: async (now) => {
      const mark = forgetMark()
      const begun = await store.beginList(now)
      if (mark !== null) marks.set(begun.turn, mark)
      return begun
    },
    saveList: async (list, clockOffset, turn, now) => {
      const mark = marks.get(turn) ?? null
      marks.delete(turn)
      const stored = await store.saveList(list, clockOffset, turn, now, mark)
      // A page that closes before this leaves the mark, and the store knows that it is of the list before.
      if (stored) endMark(mark)
      return stored
    },
    admit: async (scan) => {
      const result = await store.admit(scan)
      if (result.admitted) hintWaiting(waitingHint() + 1)
      return result
    },
    waiting: async () => {
      const scans = await store.waiting()
      hintWaiting(scans.length)
      return scans
    },
  }
}

/**
 * Somebody signed out: their list has to be deleted, by the next page if this one closes first. Each mark is different.
 * Returns whether it could be written.
 */
export function markListToForget(): boolean {
  try {
    localStorage.setItem(FORGET_KEY, `${Date.now()} ${Math.random()}`)
    return true
  } catch {
    return false
  }
}

export const forgetMark = () => localStorage.getItem(FORGET_KEY)
export const isListToForget = () => forgetMark() !== null
export const listForgotten = () => localStorage.removeItem(FORGET_KEY)

/** The list of this mark was deleted or replaced. A later mark is for the list there is now. */
export function endMark(mark: string | null) {
  if (forgetMark() === mark) listForgotten()
}
