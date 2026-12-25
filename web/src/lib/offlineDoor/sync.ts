import type { doorApi } from '../door'
import { ifFree } from '../locks'
import type { DoorStore } from './store'
import type { OfflineScanResult } from './types'

/** The most scans the API takes at once. */
export const MAX_PER_SENDING = 200

/** The list and a sending take longer than a check: the first is large and the second is one transaction per scan. */
export const TRANSFER_LIMIT_MS = 30_000

/**
 * Downloads today's list and stores it. Its turn is taken before asking, so a list that arrives late neither replaces a
 * newer one nor frees somebody let in meanwhile.
 */
export async function downloadList(store: DoorStore, api: Pick<typeof doorApi, 'tickets'>): Promise<void> {
  const turn = await store.beginList()
  const askedAt = Date.now()
  const list = await api.tickets(AbortSignal.timeout(TRANSFER_LIMIT_MS))
  // The server read its clock somewhere between the two: the middle is wrong by half of the wait at most.
  const clockOffset = Math.round(Date.parse(list.asOf) - (askedAt + Date.now()) / 2)
  await store.saveList(list, clockOffset, turn)
}

/** What a sending achieved. With an `error` it stopped there, and what has no result still waits. */
export interface Sending {
  results: OfflineScanResult[]
  error: unknown
}

/**
 * Sends the waiting admissions in order, in groups of 200. A scan leaves the phone only with a result of its own. One
 * that comes back without it waits for the next call, and the first error ends this one. Only one tab sends at a time:
 * if another is at it, this does nothing.
 */
export async function sendWaiting(store: DoorStore, api: Pick<typeof doorApi, 'sendOfflineScans'>): Promise<Sending> {
  const sending: Sending = { results: [], error: null }
  await ifFree('seatline.offline-scans', async () => {
    const tried = new Set<string>()
    try {
      for (;;) {
        const group = (await store.waiting()).filter((scan) => !tried.has(scan.id)).slice(0, MAX_PER_SENDING)
        if (group.length === 0) return
        for (const scan of group) tried.add(scan.id)
        const results = await api.sendOfflineScans(group, AbortSignal.timeout(TRANSFER_LIMIT_MS))
        await store.settle(results)
        sending.results.push(...results)
      }
    } catch (error) {
      sending.error = error
    }
  })
  return sending
}
