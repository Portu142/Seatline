import { isNoAnswer, renewSession, tokens } from '../api'
import { cinemaDate, doorApi } from '../door'
import { timeLimit } from '../timeLimit'
import { CHECK_LIMIT_MS, checkOffline, checkOnline, whoDecides, type Decider, type DoorCheck } from './check'
import { serverNow } from './decide'
import { endMark, forgetMark, isListToForget, waitingHint, withMarks } from './marks'
import type { DoorStore } from './store'
import { storeHealth } from './storeHealth'
import { downloadList, sendWaiting, TRANSFER_LIMIT_MS } from './sync'
import { DoorStoreError, type DoorConflict, type LocalVerdict, type OfflineScan, type StoredList } from './types'

/** How often the list is asked for while the page is visible. */
export const LIST_EVERY_MS = 60_000

/** How often the server is tried without a connection, while something waits to be sent or while the store fails. */
export const RETRY_EVERY_MS = 10_000

/** How often what takes long is tried when the server does not answer in the time of a check. */
export const LONG_EVERY_MS = 30_000

/**
 * A browser that goes online and offline all the time interrupts what is under way this often at most: more than a
 * sending can take.
 */
export const RESTART_GAP_MS = 40_000

/**
 * A connection lost twice in `UNSTABLE_MS` has to last `STEADY_MS` before the door trusts it again. Meanwhile the phone
 * decides, if it can, and what waits is sent all the same.
 */
export const UNSTABLE_MS = 60_000
export const STEADY_MS = 10_000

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
  /** The server has answered since the page opened. Until then `connected` is only a supposition. */
  answered: boolean
  /** The phone cannot keep anything (see `StoreHealth.failed`). */
  storeFailed: boolean
  /** The list in use with this phone's admissions in it, as of the last look. */
  list: StoredList | null
  /** The first try to get the list has ended, well or not. */
  prepared: boolean
  waiting: OfflineScan[]
  /** How many admissions seem to wait when the phone cannot read them. */
  unread: number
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

/**
 * How a request to the server ended: `late` is that its time passed, so it may only be slow, and `none` that there was
 * no connection or no server, or that the page gave it up.
 */
type Answer = 'answered' | 'late' | 'none'

const answerOf = (error: unknown): Answer =>
  !isNoAnswer(error) ? 'answered' : error instanceof DOMException ? 'late' : 'none'

type DoorServer = Pick<typeof doorApi, 'screenings' | 'validate' | 'tickets' | 'sendOfflineScans'>

/** The door at work on this page: who decides, the list, what waits to be sent and when the server is tried again. */
export function createDoorSession(watched: DoorStore, api: DoorServer = doorApi): DoorSession {
  const health = storeHealth(watched)
  const store = withMarks(health.store)
  const listeners = new Set<() => void>()
  let state: DoorState = {
    connected: true,
    answered: false,
    storeFailed: false,
    list: null,
    prepared: false,
    waiting: [],
    unread: 0,
    sending: false,
    unsent: false,
    allSent: false,
    conflicts: [],
  }
  /** Why the server was last taken for unreachable. */
  let failure: unknown = null
  /** Counts what the checks found out of the connection. A slower request that began before one does not overrule it. */
  let findings = 0

  let started = false
  /** Another tab signed out: nothing else is asked for or stored here until the page opens again. */
  let ended = false
  /** The next try has to find out whether there is a connection, whatever was known. */
  let doubt = true
  /** The server does answer, but not in the time of a check. */
  let slow = false
  let longAt = -Infinity
  /** The try under way was started over because the server had begun to answer. */
  let hurried = false
  let restartedAt = -Infinity
  /** When the door went offline, of late, and when it last found no connection. */
  let losses: number[] = []
  let lostAt = -Infinity
  let unstable = false
  let restartTimer: ReturnType<typeof setTimeout> | undefined
  let running: Promise<void> | null = null
  let forgetting: Promise<void> | null = null
  let giveUp = new AbortController()
  let again = false
  let stopWatching = () => {}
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
      ...(waiting.status === 'fulfilled' ? { waiting: waiting.value, unread: 0 } : { unread: waitingHint() }),
      ...(conflicts.status === 'fulfilled' && { conflicts: conflicts.value }),
    }
  }

  /** `since` is when the last try began, so that one that took long does not put the next one off. */
  const schedule = (since = Date.now()) => {
    if (!started || running) return
    const calm = state.connected && state.waiting.length === 0 && !health.failing()
    // A hidden page is not at work. It asks for the list when it is seen again.
    if (calm && document.hidden) return
    const next = calm ? Date.now() + LIST_EVERY_MS : Math.max(Date.now(), since + RETRY_EVERY_MS)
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
    lostAt = Date.now()
    if (state.connected) losses = [...losses.filter((at) => Math.abs(lostAt - at) < UNSTABLE_MS), lostAt]
    unstable ||= losses.length > 1
    publish({ connected: false, unsent: false, allSent: false })
    schedule()
  }

  /**
   * Whether the server answers in the time of a check: what is sent or downloaded can take much longer to fail. Without
   * an answer the door is offline from here on.
   */
  const reach = async (signal: AbortSignal): Promise<Answer> => {
    const before = findings
    try {
      await api.screenings(cinemaDate(new Date()), timeLimit(CHECK_LIMIT_MS, signal))
      return 'answered'
    } catch (error) {
      if (signal.aborted) return 'none'
      const answer = answerOf(error)
      if (answer === 'answered') return answer
      if (findings !== before) return state.connected ? 'answered' : answer
      disconnect(error)
      return answer
    }
  }

  /**
   * Whether an answer of the server is enough to say that there is a connection. It always is if the phone could not
   * decide: without a list, or with a store that lets nobody in.
   */
  const steady = () => {
    if (Math.abs(Date.now() - lostAt) >= STEADY_MS) unstable = false
    return !unstable || !state.list || health.failing()
  }

  const download = async (signal: AbortSignal): Promise<Answer> => {
    listAskedAt = Date.now()
    const ask = async (request: () => Promise<unknown>): Promise<Answer> => {
      try {
        await request()
        return 'answered'
      } catch (error) {
        if (error instanceof DoorStoreError) throw error
        if (signal.aborted || isNoAnswer(error)) listAskedAt = -Infinity
        return signal.aborted ? 'none' : answerOf(error)
      }
    }
    try {
      return await ask(() => downloadList(store, api, signal))
    } catch {
      // The store failed, which says nothing of the connection.
      return state.connected ? 'answered' : ask(() => api.tickets(null, timeLimit(TRANSFER_LIMIT_MS, signal)))
    }
  }

  /**
   * Goes on asking while something long is under way without knowing whether there is a connection. If the server begins
   * to answer, what is under way may have been lost with the connection of before, so all starts over. Not twice in a
   * row: something long has to end some time. Returns how to stop it.
   */
  const watch = (signal: AbortSignal): (() => void) => {
    const watching = new AbortController()
    const stop = () => {
      clearTimeout(next)
      watching.abort(new DOMException('No longer needed.', 'AbortError'))
    }
    const ask = async () => {
      const answer = await reach(watching.signal)
      if (watching.signal.aborted) return
      if (answer === 'answered') {
        hurried = true
        restart()
      } else next = setTimeout(() => void ask(), RETRY_EVERY_MS - CHECK_LIMIT_MS)
    }
    let next = setTimeout(() => void ask(), RETRY_EVERY_MS - CHECK_LIMIT_MS)
    signal.addEventListener('abort', stop, { once: true })
    return stop
  }

  /** One try: finds out about the connection, sends what waits and asks for the list. Returns what `finish` publishes. */
  const work = async (signal: AbortSignal): Promise<Partial<DoorState>> => {
    // If it cannot be deleted now, nobody sees it, and a new one can take its place.
    if (isListToForget()) await forgetList().catch(() => undefined)
    // What the phone has is shown before asking for anything: an answer can take long, or never come.
    publish(await look())
    // Only something stored tells that a failing store works again.
    if (health.failing()) await store.beginList().catch(() => undefined)
    const before = await store.waiting().catch(() => [])
    const wasConnected = state.connected
    if (before.length > 0) publish({ sending: true, waiting: before })

    const sure = !doubt && wasConnected && (before.length === 0 || slow)
    let late = false
    if (!sure) {
      const answer = await reach(signal)
      if (signal.aborted) return {}
      doubt = false
      slow = false
      if (answer === 'none') return {}
      late = answer === 'late'
      // A server that is starting takes longer than a check, and so does one that is only slow.
      if (late && state.list && Date.now() - longAt < LONG_EVERY_MS) return {}
    }
    longAt = Date.now()
    const found = findings
    // A page that has closed only finishes what it was at.
    if (late && !hurried && started) stopWatching = watch(signal)
    hurried = false
    try {
      const { results, error } = await sendWaiting(store, api, signal)
      if (signal.aborted && results.length === 0) return {}
      const failed = error !== null && !(error instanceof DoorStoreError) && !signal.aborted ? answerOf(error) : null
      const unanswered = failed === 'late' || failed === 'none'
      if (unanswered && !late && (await reach(signal)) !== 'answered') return {}
      const answered = !late || results.length > 0 || failed === 'answered'
      if (late && answered) {
        slow = true
        stopWatching()
      }

      // The connection and what is left are said together: until now the phone has decided.
      const connected = state.connected || (answered && findings === found && steady())
      const seen = await look()
      const waiting = seen.waiting ?? state.waiting
      const left = before.filter((scan) => waiting.some(({ id }) => id === scan.id))
      const tried = error !== null || results.length > 0
      const allSent = results.length > 0 && waiting.length === 0
      publish({
        ...seen,
        connected,
        answered: state.answered || answered,
        sending: false,
        unsent: connected && left.length > 0 && (tried || untouched),
        allSent: allSent || (state.allSent && waiting.length === 0),
      })
      untouched = left.length > 0 && !tried
      if (allSent) {
        clearTimeout(sentTimer)
        sentTimer = setTimeout(() => publish({ allSent: false }), ALL_SENT_MS)
      }
      if (signal.aborted) return {}

      const age = Math.abs(Date.now() - listAskedAt)
      const due = late || results.length > 0 || age >= (wasConnected ? LIST_EVERY_MS : RETRY_EVERY_MS)
      if (!due) return {}
      const answer = await download(signal)
      if (signal.aborted) return {}
      if (answer === 'answered') {
        // What waits could not be sent, so the phone goes on deciding if it can. Saying that there is a connection would
        // last until the next sending.
        if (!late || (unanswered && !health.failed())) return {}
        slow = true
        return findings === found && steady() ? { connected: true, answered: true } : {}
      }
      // A server that answers without giving the list is still there to check the tickets: only the list is missing.
      if (state.connected) await reach(signal)
      return {}
    } finally {
      stopWatching()
    }
  }

  const finish = async (signal: AbortSignal, found: Partial<DoorState>) => {
    const seen = await look()
    const waiting = seen.waiting ?? state.waiting
    publish({
      ...seen,
      ...found,
      sending: false,
      allSent: state.allSent && waiting.length === 0,
      // One that was given up is followed by another.
      prepared: state.prepared || !signal.aborted,
    })
  }

  const run = (): Promise<void> => {
    unschedule()
    if (ended) return Promise.resolve()
    if (running) return running
    const since = Date.now()
    giveUp = new AbortController()
    const { signal } = giveUp
    running = work(signal)
      .then((found) => finish(signal, found))
      .finally(() => {
        running = null
        if (again && started) {
          again = false
          void run()
        } else schedule(since)
      })
    return running
  }

  /** Tries now. What is under way may be waiting for an answer that the lost connection took with it, so it is given up. */
  const restart = (): Promise<void> => {
    doubt = true
    longAt = -Infinity
    if (running) {
      again = true
      giveUp.abort(new DOMException('Starting again.', 'AbortError'))
    }
    return run()
  }

  const catchUp = () => {
    listAskedAt = -Infinity
    return restart()
  }

  /**
   * The browser says that the connection came or went. If it does it all the time each try needs some time to end, so
   * what would interrupt it too soon waits.
   */
  const onNetwork = () => {
    clearTimeout(restartTimer)
    if (!running) return void restart()
    const wait = restartedAt + RESTART_GAP_MS - Date.now()
    if (wait > 0 && wait <= RESTART_GAP_MS) {
      restartTimer = setTimeout(onNetwork, wait)
      return
    }
    restartedAt = Date.now()
    void restart()
  }

  const serverVerdict = async (check: DoorCheck) => {
    try {
      const verdict = await checkOnline(store, api, check, state.list ? serverNow(state.list) : Date.now())
      findings += 1
      // Answered in the time of a check: whatever was found out before, there is a connection.
      if (!state.answered || !state.connected) publish({ answered: true, connected: true })
      return verdict
    } catch (error) {
      findings += 1
      if (isNoAnswer(error)) disconnect(error)
      throw error
    }
  }

  const phoneVerdict = async (check: DoorCheck) => {
    const verdict = await checkOffline(store, check)
    if (verdict) return verdict
    if (!state.connected) throw new NoListError(failure)
    // Something waits from before and today's list has not arrived. `checkOnline` knows the tickets that wait.
    return serverVerdict(check).catch((error: unknown) => {
      throw isNoAnswer(error) ? new NoListError(error) : error
    })
  }

  const check = async (one: DoorCheck): Promise<LocalVerdict> => {
    let decider: Decider = 'phone'
    try {
      // One read that failed may have been only that, and what waits decides who lets people in.
      if (state.connected && health.failed()) publish(await look())
      decider = await whoDecides(store, state.connected, health.failed())
      if (decider === 'server') {
        try {
          return await serverVerdict(one)
        } catch (error) {
          if (!isNoAnswer(error)) throw error
          decider = 'phone'
        }
      }
      return await phoneVerdict(one)
    } finally {
      // The guest does not wait for the counters.
      if (decider === 'phone' || health.failing())
        void look()
          .then(publish)
          .then(() => schedule())
    }
  }

  const start = () => {
    let closed = false
    let resumeTimer: ReturnType<typeof setTimeout> | undefined
    const onVisibility = () => {
      if (document.hidden) return
      if (Math.abs(Date.now() - listAskedAt) >= LIST_EVERY_MS) void run()
      else schedule()
    }
    const begin = () => {
      started = true
      ended = false
      restartedAt = -Infinity
      // Told together with what the phone has.
      state = { ...state, answered: false }
      window.addEventListener('online', onNetwork)
      // The browser can be wrong about it, so it is only a reason to look.
      window.addEventListener('offline', onNetwork)
      document.addEventListener('visibilitychange', onVisibility)
      void catchUp()
    }
    const stop = () => {
      started = false
      unschedule()
      stopWatching()
      clearTimeout(restartTimer)
      window.removeEventListener('online', onNetwork)
      window.removeEventListener('offline', onNetwork)
      document.removeEventListener('visibilitychange', onVisibility)
    }
    /** Somebody signed in in another tab. This one takes the new session, and goes on if it is of the staff. */
    const resume = async () => {
      const { session, unanswered } = await renewSession()
      if (closed || !ended) return
      if (session?.user.roles.some((role) => role === 'validator' || role === 'admin')) begin()
      else if (unanswered) {
        clearTimeout(resumeTimer)
        resumeTimer = setTimeout(() => void resume(), RETRY_EVERY_MS)
      }
    }
    const stopListening = tokens.onChangedElsewhere((signedIn) => {
      if (signedIn) {
        if (ended) void resume()
        return
      }
      stop()
      ended = true
      giveUp.abort(new DOMException('Signed out in another tab.', 'AbortError'))
      // The other tab deletes it too, but a list on its way here could have been stored after that. If somebody has
      // signed in since, which a tab that was asleep learns late, the list is theirs.
      if (tokens.refreshToken === null) void forgetList().catch(() => undefined)
    })
    begin()
    return () => {
      closed = true
      clearTimeout(resumeTimer)
      stopListening()
      stop()
    }
  }

  /** Once for all who ask at the same time: a second one could refuse the list that is asked for after the first. */
  const forgetList = () => {
    const forget = async () => {
      // Somebody may sign out again meanwhile, and that mark is for a later list.
      do {
        const mark = forgetMark()
        const deleted = await store.clearList(mark)
        endMark(mark)
        publish(deleted ? { list: null, prepared: false } : await look())
      } while (isListToForget())
    }
    forgetting ??= forget().finally(() => (forgetting = null))
    return forgetting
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
    forgetList,
  }
}
