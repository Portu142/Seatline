import type { DoorStore } from './store'
import { DoorStoreError } from './types'

/** A store that fails for this long, with nothing stored in between, is taken for one that does not work. */
export const STORE_PATIENCE_MS = 30_000

/** Two failures further apart are not in a row: nothing was tried in between, as when the phone was asleep. */
export const FAILURE_GAP_MS = 20_000

const READS: ReadonlySet<string> = new Set(['readList', 'waiting', 'conflicts'] satisfies (keyof DoorStore)[])

export interface StoreHealth {
  /** The same store, watched. Everything has to go through it. */
  store: DoorStore
  /** Whether the last thing known of it is a failure. */
  failing(): boolean
  /**
   * Whether it is of no use now: it cannot be read, has failed for `STORE_PATIENCE_MS` in a row, or can never store
   * anything on this page.
   */
  failed(): boolean
}

/**
 * Notes when a store fails and since when. A read that works does not end a failure, because a phone without space still
 * reads: only something stored does. That it cannot be read ends as soon as it can.
 */
export function storeHealth(watched: DoorStore): StoreHealth {
  let failure: { since: number; last: number } | null = null
  let unsupported = false
  /** The reads that failed the last time. */
  const unread = new Set<string>()

  const onError = (error: unknown) => {
    if (!(error instanceof DoorStoreError)) return
    const now = Date.now()
    unsupported ||= error.unsupported
    if (!failure || now - failure.last > FAILURE_GAP_MS) failure = { since: now, last: now }
    else failure.last = now
  }

  const store = Object.fromEntries(
    Object.entries(watched).map(([name, operation]: [string, (...args: unknown[]) => Promise<unknown>]) => [
      name,
      async (...args: unknown[]) => {
        try {
          const value = await operation(...args)
          if (READS.has(name)) unread.delete(name)
          else {
            failure = null
            unsupported = false
          }
          return value
        } catch (error) {
          onError(error)
          if (READS.has(name)) unread.add(name)
          throw error
        }
      },
    ]),
  ) as unknown as DoorStore

  return {
    store,
    failing: () => failure !== null,
    failed: () =>
      unread.size > 0 || (failure !== null && (unsupported || failure.last - failure.since >= STORE_PATIENCE_MS)),
  }
}
