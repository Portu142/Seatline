import { isNoAnswer } from '../api'
import { doorApi } from '../door'
import { timeLimit } from '../timeLimit'
import { checkOffline, checkOnline, whoDecides, type Decider, type DoorCheck } from './check'
import { serverNow } from './decide'
import type { DoorStore } from './store'
import { storeHealth } from './storeHealth'
import { downloadList, sendWaiting, TRANSFER_LIMIT_MS } from './sync'
import { DoorStoreError, type DoorConflict, type LocalVerdict, type OfflineScan, type StoredList } from './types'

/** How often the list is asked for while the page is visible. */
export const LIST_EVERY_MS = 60_000

/** How often the server is tried without a connection, while something waits to be sent or while the store fails. */
export const RETRY_EVERY_MS = 10_000

/** How long the door says that everything was sent. */
export const ALL_SENT_MS = 10_000

/** Nobody can decide: the server does not answer and this phone has no list in use. `cause` is what the request threw. */
export class NoListError extends Error {
  constructor(cause: unknown) {
    super('The server does not answer and this phone has no list for today.', { cause })
    this.name = 'NoListError'
  }
}

/** What the door page shows of the connection and of what the phone keeps. */
export interface DoorState {
  connected: boolean
  /** The phone cannot keep anything (see `StoreHealth.failed`). */
  storeFailed: boolean
  /** The list in use with this phone's admissions in it, as of the last look. */
  list: StoredList | null
  /** The first try to get the list has ended, well or not. */
  prepared: boolean
  waiting: OfflineScan[]
  sending: boolean
  /** The last sending left admissions behind although there is a connection. */
  unsent: boolean
  /** Everything that waited has just been sent. */
  allSent: boolean
  conflicts: DoorConflict[]
}

export interface DoorSession {
  state(): DoorState
  subscribe(listener: () => void): () => void
  /** Keeps the list fresh and sends what waits until the function it returns is called. */
  start(): () => void
  /**
   * The verdict for a code, by the server or by the phone. It throws a `NoListError` if neither can tell, a
   * `DoorStoreError` if the phone could not store the admission (nobody is let in) and any answer of the server that is
   * not a verdict.
   */
  check(check: DoorCheck): Promise<LocalVerdict>
  /** Tries the server now: sends what waits and asks for the list. */
  catchUp(): Promise<void>
  /** The admissions to send, straight from the store. */
  waiting(): Promise<OfflineScan[]>
  closeConflict(scanId: string): Promise<void>
  /** Deletes the list, for signing out. */
  forgetList(): Promise<void>
}

type DoorServer = Pick<typeof doorApi, 'validate' | 'tickets' | 'sendOfflineScans'>

/** The door at work on this page: who decides, the list, what waits to be sent and when the server is tried again. */
export function createDoorSession(watched: DoorStore, api: DoorServer = doorApi): DoorSession {
  const health = storeHealth(watched)
  const { store } = health
  const listeners = new Set<() => void>()
  let state: DoorState = {
    connected: true,
    storeFailed: false,
    list: null,
    prepared: false,
    waiting: [],
    sending: false,
    unsent: false,
    allSent: false,
    conflicts: [],
  }
  let decider: Decider = 'server'
  /** Why the server was last taken for unreachable. */
  let failure: unknown = null
  /** Counts what the checks found out of the connection. A slower request that began before one does not overrule it. */
  let findings = 0

  let started = false
  let running: Promise<void> | null = null
  let again = false
  let timer: ReturnType<typeof setTimeout> | undefined
  let dueAt = Infinity
  let listAskedAt = -Infinity
  let sentTimer: ReturnType<typeof setTimeout> | undefined
  /** The last sending left everything as it was, with no error: another tab may be at it. */
  let untouched = false

  const publish = (change: Partial<DoorState>) => {
    state = { ...state, ...change }
    listeners.forEach((listener) => listener())
  }

  /** What the store has now. What it cannot say stays as it was. */
  const look = async (): Promise<Partial<DoorState>> => {
    const [list, waiting, conflicts] = await Promise.allSettled([store.readList(), store.waiting(), store.conflicts()])
    return {
      storeFailed: health.failed(),
      ...(list.status === 'fulfilled' && { list: list.value }),
      ...(waiting.status === 'fulfilled' && { waiting: waiting.value }),
      ...(conflicts.status === 'fulfilled' && { conflicts: conflicts.value }),
    }
  }

  const schedule = () => {
    if (!started || running) return
    const calm = state.connected && state.waiting.length === 0 && !health.failing()
    // A hidden page is not at work. It asks for the list when it is seen again.
    if (calm && document.hidden) return
    const next = Date.now() + (calm ? LIST_EVERY_MS : RETRY_EVERY_MS)
    if (next >= dueAt) return
    clearTimeout(timer)
    dueAt = next
    timer = setTimeout(() => void run(), next - Date.now())
  }

  const unschedule = () => {
    clearTimeout(timer)
    dueAt = Infinity
  }

  const disconnect = (error: unknown) => {
    failure = error
    publish({ connected: false, unsent: false, allSent: false })
    schedule()
  }

  const download = async () => {
    listAskedAt = Date.now()
    const before = findings
    try {
      try {
        await downloadList(store, api)
      } catch (error) {
        if (!(error instanceof DoorStoreError)) throw error
        // The store failed, which says nothing of the connection.
        if (state.connected) return
        await api.tickets(null, timeLimit(TRANSFER_LIMIT_MS))
      }
      if (findings === before) publish({ connected: true })
    } catch (error) {
      if (findings !== before) return
      if (isNoAnswer(error)) disconnect(error)
      else publish({ connected: true })
    }
  }

  const work = async () => {
    // Only something stored tells that a failing store works again.
    if (health.failing()) await store.beginList().catch(() => undefined)
    const before = await store.waiting().catch(() => [])
    if (before.length > 0) publish({ sending: true, waiting: before })
    const { results, error } = await sendWaiting(store, api)
    const listDue = Math.abs(Date.now() - listAskedAt) >= LIST_EVERY_MS
    if (!state.connected || results.length > 0 || listDue) await download()

    const seen = await look()
    const waiting = seen.waiting ?? state.waiting
    const left = before.filter((scan) => waiting.some(({ id }) => id === scan.id))
    const tried = error !== null || results.length > 0
    const allSent = results.length > 0 && waiting.length === 0
    publish({
      ...seen,
      prepared: true,
      sending: false,
      unsent: state.connected && left.length > 0 && (tried || untouched),
      allSent: allSent || (state.allSent && waiting.length === 0),
    })
    untouched = left.length > 0 && !tried
    if (allSent) {
      clearTimeout(sentTimer)
      sentTimer = setTimeout(() => publish({ allSent: false }), ALL_SENT_MS)
    }
  }

  const run = (): Promise<void> => {
    unschedule()
    running ??= work().finally(() => {
      running = null
      if (again && started) {
        again = false
        void run()
      } else schedule()
    })
    return running
  }

  const catchUp = () => {
    listAskedAt = -Infinity
    // The one under way may be waiting for an answer that the lost connection took with it.
    if (running) again = true
    return run()
  }

  const askServer = async (check: DoorCheck) => {
    try {
      const verdict = await checkOnline(store, api, check, state.list ? serverNow(state.list) : Date.now())
      findings += 1
      return verdict
    } catch (error) {
      findings += 1
      if (isNoAnswer(error)) disconnect(error)
      throw error
    }
  }

  const decideHere = async (check: DoorCheck) => {
    const verdict = await checkOffline(store, check)
    if (verdict) return verdict
    if (!state.connected) throw new NoListError(failure)
    // Something waits from before and today's list has not arrived. `checkOnline` knows the tickets that wait.
    return askServer(check).catch((error: unknown) => {
      throw isNoAnswer(error) ? new NoListError(error) : error
    })
  }

  const check = async (one: DoorCheck): Promise<LocalVerdict> => {
    try {
      decider = await whoDecides(store, decider, state.connected, health.failed())
      if (decider === 'server') {
        try {
          return await askServer(one)
        } catch (error) {
          if (!isNoAnswer(error)) throw error
          decider = 'phone'
        }
      }
      return await decideHere(one)
    } finally {
      // The guest does not wait for the counters.
      if (decider === 'phone' || health.failing()) void look().then(publish).then(schedule)
    }
  }

  const start = () => {
    started = true
    const now = () => void catchUp()
    const onVisibility = () => {
      if (document.hidden) return
      if (Math.abs(Date.now() - listAskedAt) >= LIST_EVERY_MS) void run()
      else schedule()
    }
    window.addEventListener('online', now)
    // The browser can be wrong about it, so it is only a reason to look.
    window.addEventListener('offline', now)
    document.addEventListener('visibilitychange', onVisibility)
    void catchUp()
    return () => {
      started = false
      unschedule()
      window.removeEventListener('online', now)
      window.removeEventListener('offline', now)
      document.removeEventListener('visibilitychange', onVisibility)
    }
  }

  return {
    state: () => state,
    subscribe: (listener) => {
      listeners.add(listener)
      return () => void listeners.delete(listener)
    },
    start,
    check,
    catchUp,
    waiting: () => store.waiting(),
    closeConflict: async (scanId) => {
      await store.closeConflict(scanId)
      publish(await look())
    },
    forgetList: async () => {
      await store.clearList()
      publish({ list: null, prepared: false })
    },
  }
}
