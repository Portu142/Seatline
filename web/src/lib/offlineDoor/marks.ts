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

/** The same store, keeping the hint: `waiting` puts it right, and an admission counts before anybody reads it. */
export const withWaitingHint = (store: DoorStore): DoorStore => ({
  ...store,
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

/** Somebody signed out: their list has to be deleted, by the next page if this one closes first. */
export function markListToForget() {
  try {
    localStorage.setItem(FORGET_KEY, '1')
  } catch {
    // This page still deletes it.
  }
}

export const isListToForget = () => localStorage.getItem(FORGET_KEY) !== null
export const listForgotten = () => localStorage.removeItem(FORGET_KEY)
