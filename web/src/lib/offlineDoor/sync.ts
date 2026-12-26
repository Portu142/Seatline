import type { doorApi } from '../door'
import { ifFree } from '../locks'
import { timeLimit } from '../timeLimit'
import { beforeList, forgetSettled, storePending } from './scanIdentity'
import type { DoorStore } from './store'
import type { OfflineScanResult } from './types'

/** The most scans the API takes at once. */
export const MAX_PER_SENDING = 200

/** The list and a sending take longer than a check: the first is large and the second is one transaction per scan. */
export const TRANSFER_LIMIT_MS = 30_000

/** A tab at the same group for longer than this is taken for a suspended one: a group has half of it to be answered. */
export const SENDER_PATIENCE_MS = 60_000

/**
 * Downloads today's list and stores it. Its turn is taken before asking, so a list that arrives late neither replaces a
 * newer one nor frees somebody let in meanwhile. After midnight it is still the day of the list in use (see `beginList`).
 * It throws a TimeoutError if the answer took longer than the limit by the clock: the phone was suspended meanwhile, or
 * its clock was changed, and the difference with the server's could not be known. Returns whether the list was stored.
 */
export async function downloadList(
  store: DoorStore,
  api: Pick<typeof doorApi, 'tickets'>,
  giveUp?: AbortSignal,
): Promise<boolean> {
  await storePending(store)
  const forgetKnown = beforeList(store)
  const { turn, date } = await store.beginList()
  const askedAt = Date.now()
  const list = await api.tickets(date, timeLimit(TRANSFER_LIMIT_MS, giveUp))
  const answeredAt = Date.now()
  if (Math.abs(answeredAt - askedAt) > TRANSFER_LIMIT_MS) {
    throw new DOMException('The list took too long to arrive.', 'TimeoutError')
  }
  // The server read its clock somewhere between the two: the middle is wrong by half of the wait at most.
  const clockOffset = Math.round(Date.parse(list.asOf) - (askedAt + answeredAt) / 2)
  const stored = await store.saveList(list, clockOffset, turn)
  await forgetKnown(list)
  return stored
}

/** What a sending achieved. With an `error` it stopped there, and what has no result still waits. */
export interface Sending {
  results: OfflineScanResult[]
  error: unknown
}

/**
 * Sends the waiting admissions in order, in groups of 200. A scan leaves the phone only with a result of its own. One
 * that comes back without it waits for the next call, and the first error ends this one. Only one tab sends at a time:
 * if another is at it, this does nothing, unless it has been at one group for `SENDER_PATIENCE_MS`. Two that send the
 * same scans at once do no harm: the server answers a scan it already has with the same result, and `settle` takes each
 * off only once.
 * `giveUp` can come at any moment, even with the scans already at the server: without their results they stay here, and
 * the next sending has the same ids, which the server knows.
 * `DoorStore.conflicts` has what the door must show; `results` are those of this call only.
 */
export async function sendWaiting(
  store: DoorStore,
  api: Pick<typeof doorApi, 'sendOfflineScans'>,
  giveUp?: AbortSignal,
): Promise<Sending> {
  const sending: Sending = { results: [], error: null }
  const tried = new Set<string>()
  const sendGroup = async (): Promise<boolean> => {
    const group = (await store.waiting()).filter((scan) => !tried.has(scan.id)).slice(0, MAX_PER_SENDING)
    if (group.length === 0) return false
    for (const scan of group) tried.add(scan.id)
    const results = await api.sendOfflineScans(group, timeLimit(TRANSFER_LIMIT_MS, giveUp))
    await store.settle(results)
    forgetSettled(store, results)
    sending.results.push(...results)
    return true
  }
  try {
    // The turn is taken for each group, so the others can tell a long sending from a suspended tab.
    while (await ifFree('seatline.offline-scans', sendGroup, SENDER_PATIENCE_MS));
  } catch (error) {
    sending.error = error
  }
  return sending
}
