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
 * that has to be deleted is not there for whoever signs in next.
 */
export const withMarks = (store: DoorStore): DoorStore => ({
  ...store,
  readList: async (now) => (isListToForget() ? null : store.readList(now)),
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
})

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

/** A new list took the place of the marked one. `mark` is from before asking for it: a later one is for the new list. */
export function listReplaced(mark: string | null) {
  if (forgetMark() === mark) listForgotten()
}
