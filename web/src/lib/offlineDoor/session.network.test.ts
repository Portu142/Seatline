// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { DoorStoreError, type DoorTicketList, type OfflineScan } from './types'
import type { TicketVerdict } from '../door'
import { memoryStore } from './memoryStore'
import { noticeOf } from './notice'
import { createDoorSession } from './session'
import type { DoorStore } from './store'
import { at, codeOf, dayList, EVENING, iso, scan, ticket, PAGE_SAVED } from './testKit'

/** How long a network takes to answer, `null` for never, or what it does instead. */
type Network = number | null | 'fails' | 'flaps'

let stop = () => {}
const realTimeout = setTimeout
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'], now: at('19:50') })
  vi.spyOn(AbortSignal, 'timeout').mockImplementation((ms) => {
    const controller = new AbortController()
    setTimeout(() => controller.abort(new DOMException('', 'TimeoutError')), ms)
    return controller.signal
  })
})
afterEach(async () => {
  stop()
  // Only one sending at a time in a tab, also between tests: the one under way has to give up.
  await vi.advanceTimersByTimeAsync(120_000)
  vi.useRealTimers()
  vi.restoreAllMocks()
})

/** A store of a page that can keep nothing. */
const brokenStore = () =>
  Object.fromEntries(
    Object.keys(memoryStore()).map((name) => [name, () => Promise.reject(new DoorStoreError('no', null, true))]),
  ) as unknown as DoorStore

interface Door {
  withList?: boolean
  withAdmission?: boolean
  /** One of these arrives every two seconds, each with their own ticket. */
  guests?: number
  storeFails?: boolean
}

/** Opens the door on a network for three minutes and tells what happened, in seconds. */
async function watchDoor(
  network: Network,
  { withList = false, withAdmission = false, guests = 0, storeFails = false }: Door,
) {
  const store = storeFails ? brokenStore() : memoryStore()
  const more = await Promise.all(Array.from({ length: guests }, (_, i) => ticket(100 + i)))
  const day = await dayList()
  const old = { ...day, tickets: [...day.tickets, ...more] }
  const fresh: DoorTicketList = { ...old, asOf: iso('19:49') }
  if (withList) await store.saveList(old, 0, (await store.beginList()).turn)
  if (withAdmission) {
    const { id } = (await store.scanIdFor(codeOf(1), EVENING)) as { id: string }
    await store.admit(scan(1, id))
  }

  const openedAt = Date.now()
  let up = true
  let transfers = 0
  let mostAtOnce = 0
  let questions = 0
  const cuts = new Set<() => void>()
  const answer = async <T>(value: T, signal?: AbortSignal): Promise<T> => {
    if (network === 'fails' || !up) throw new TypeError('Failed to fetch')
    return new Promise<T>((resolve, reject) => {
      const cut = () => reject(new TypeError('Failed to fetch'))
      cuts.add(cut)
      signal?.addEventListener('abort', () => reject(signal.reason))
      if (network !== null) setTimeout(() => resolve(value), network === 'flaps' ? 300 : network)
    })
  }
  const transfer = async <T>(value: T, signal?: AbortSignal) => {
    transfers += 1
    mostAtOnce = Math.max(mostAtOnce, transfers)
    try {
      return await answer(value, signal)
    } finally {
      transfers -= 1
    }
  }
  const door = createDoorSession(store, {
    screenings: (_date, signal) => {
      questions += 1
      return answer(old.screenings, signal)
    },
    validate: (_screening, _code, _id, signal) => answer({ result: 'Valid' } as TicketVerdict, signal),
    tickets: (_date, signal) => transfer(fresh, signal),
    sendOfflineScans: (scans: OfflineScan[], signal) =>
      transfer(
        scans.map((s) => ({
          id: s.id,
          result: 'Admitted' as const,
          ticket: null,
          movieTitle: null,
          scannedAt: s.scannedAt,
          scannedBy: s.scannedByName,
          usedAt: null,
          usedBy: null,
        })),
        signal,
      ),
  })

  const seconds = () => Math.round((Date.now() - openedAt) / 100) / 10
  const notices: string[] = []
  let list: number | null = null
  let sent: number | null = null
  let hadWaiting = false
  const look = () => {
    const state = door.state()
    hadWaiting ||= state.waiting.length > 0
    if (list === null && state.list?.asOf === fresh.asOf) list = seconds()
    if (sent === null && hadWaiting && state.waiting.length === 0) sent = seconds()
    const { text } = noticeOf(state, 'sara-id', PAGE_SAVED)
    if (text !== notices.at(-1)) notices.push(text)
  }
  let answered = 0
  door.subscribe(look)
  stop = door.start()
  for (let step = 1; step <= 180; step++) {
    await vi.advanceTimersByTimeAsync(1_000)
    if (network === 'flaps' && step % 2 === 0) {
      up = !up
      if (!up) for (const cut of cuts) cut()
      cuts.clear()
      window.dispatchEvent(new Event(up ? 'online' : 'offline'))
    }
    // In the middle of the time that a network that flaps is up or down.
    if (step % 2 === 1 && step < 2 * guests) {
      const code = codeOf(100 + (step - 1) / 2)
      const staff = { id: 'sara-id', email: 'sara@seatline.dev', displayName: 'Sara', roles: ['validator' as const] }
      door.check({ screeningId: EVENING, code, staff }).then(
        ({ result }) => void (answered += result === 'Valid' ? 1 : 0),
        () => {},
      )
    }
    if (guests > 0 || step % 10 === 0) await new Promise<void>((resolve) => void realTimeout(resolve, 0))
  }
  return { answered, list, sent, changes: notices.length - 1, mostAtOnce, questions, notices }
}

/** At most: the seconds until the list and until the admission is sent (`null` for never), and the notice's changes. */
const table: [
  network: Network,
  withList: boolean,
  withAdmission: boolean,
  list: number | null,
  sent: number | null,
  changes: number,
][] = [
  [300, false, false, 1, null, 1],
  [300, false, true, 1, 1, 2],
  [300, true, false, 1, null, 0],
  [300, true, true, 1, 1, 2],
  [1_200, false, false, 3, null, 1],
  [1_200, false, true, 4, 3, 2],
  [1_200, true, false, 3, null, 0],
  [1_200, true, true, 4, 3, 2],
  [5_000, false, false, 10, null, 2],
  [5_000, false, true, 15, 10, 3],
  [5_000, true, false, 10, null, 2],
  [5_000, true, true, 15, 10, 3],
  [20_000, false, false, 25, null, 2],
  // The list takes longer than "All sent" is said.
  [20_000, false, true, 45, 25, 4],
  [20_000, true, false, 25, null, 2],
  [20_000, true, true, 45, 25, 3],
  [null, false, false, null, null, 1],
  [null, false, true, null, null, 1],
  [null, true, false, null, null, 1],
  [null, true, true, null, null, 1],
  ['fails', false, false, null, null, 1],
  ['fails', false, true, null, null, 1],
  ['fails', true, false, null, null, 1],
  ['fails', true, true, null, null, 1],
  ['flaps', false, false, 1, null, 5],
  ['flaps', false, true, 1, 1, 5],
  ['flaps', true, false, 1, null, 5],
  ['flaps', true, true, 1, 1, 5],
]

const within = (seconds: number | null, limit: number | null) =>
  limit === null ? expect(seconds).toBeNull() : expect(seconds ?? Infinity).toBeLessThanOrEqual(limit)

test.each(table)(
  'answers: %s, stored list: %s, admission waiting: %s -> list in %s s, sent in %s s, %s changes of the notice at most',
  async (network, withList, withAdmission, list, sent, changes) => {
    const seen = await watchDoor(network, { withList, withAdmission })
    if (import.meta.env.VITE_MEASURE) console.info(JSON.stringify({ network, withList, withAdmission, ...seen }))
    within(seen.list, list)
    within(seen.sent, sent)
    expect(seen.changes).toBeLessThanOrEqual(changes)
    expect(seen.mostAtOnce).toBeLessThanOrEqual(1)
  },
)

/** Of 80 guests. When it flaps, 40 come while it is down. */
test.each<[network: Network, storeFails: boolean, atLeast: number, atMost: number]>([
  [300, false, 80, 80],
  [1_200, false, 80, 80],
  [5_000, false, 80, 80],
  [20_000, false, 80, 80],
  [null, false, 80, 80],
  ['fails', false, 80, 80],
  ['flaps', false, 80, 80],
  [300, true, 80, 80],
  [1_200, true, 80, 80],
  // No answer in the time of a check, and nothing on the phone.
  [5_000, true, 0, 0],
  [20_000, true, 0, 0],
  [null, true, 0, 0],
  ['fails', true, 0, 0],
  ['flaps', true, 39, 40],
])(
  'answers: %s, store failing: %s -> from %s to %s of 80 guests get in',
  async (network, storeFails, atLeast, atMost) => {
    const { answered } = await watchDoor(network, { withList: !storeFails, storeFails, guests: 80 })
    if (import.meta.env.VITE_MEASURE) console.info(JSON.stringify({ guests: 80, network, storeFails, answered }))
    expect(answered).toBeGreaterThanOrEqual(atLeast)
    expect(answered).toBeLessThanOrEqual(atMost)
  },
)
