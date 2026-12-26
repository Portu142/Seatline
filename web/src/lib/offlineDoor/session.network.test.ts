// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { DoorTicketList, OfflineScan } from './types'
import type { TicketVerdict } from '../door'
import { memoryStore } from './memoryStore'
import { noticeOf } from './notice'
import { createDoorSession } from './session'
import { at, codeOf, dayList, EVENING, iso, scan } from './testKit'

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

/** Opens the door on a network for three minutes and tells what happened, in seconds. */
async function watchDoor(network: Network, withList: boolean, withAdmission: boolean) {
  const store = memoryStore()
  const old = await dayList()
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
    validate: (_screening, _code, _id, signal) => answer({} as TicketVerdict, signal),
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
    const { text } = noticeOf(state, 'sara-id')
    if (text !== notices.at(-1)) notices.push(text)
  }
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
    if (step % 10 === 0) await new Promise<void>((resolve) => void realTimeout(resolve, 0))
  }
  return { list, sent, changes: notices.length - 1, mostAtOnce, questions, notices }
}

const table: [
  network: Network,
  withList: boolean,
  withAdmission: boolean,
  list: number | null,
  sent: number | null,
  changes: number,
][] = [
  [300, false, false, 0.6, null, 1],
  [300, false, true, 0.9, 0.6, 2],
  [300, true, false, 0.6, null, 0],
  [300, true, true, 0.9, 0.6, 2],
  [1_200, false, false, 2.4, null, 1],
  [1_200, false, true, 3.6, 2.4, 2],
  [1_200, true, false, 2.4, null, 0],
  [1_200, true, true, 3.6, 2.4, 2],
  [5_000, false, false, 9, null, 2],
  [5_000, false, true, 14, 9, 3],
  [5_000, true, false, 9, null, 2],
  [5_000, true, true, 14, 9, 3],
  [20_000, false, false, 24, null, 2],
  // The list takes longer than "All sent" is said.
  [20_000, false, true, 44, 24, 4],
  [20_000, true, false, 24, null, 2],
  [20_000, true, true, 44, 24, 3],
  [null, false, false, null, null, 1],
  [null, false, true, null, null, 1],
  [null, true, false, null, null, 1],
  [null, true, true, null, null, 1],
  ['fails', false, false, null, null, 1],
  ['fails', false, true, null, null, 1],
  ['fails', true, false, null, null, 1],
  ['fails', true, true, null, null, 1],
  ['flaps', false, false, 0.6, null, 4],
  ['flaps', false, true, 0.9, 0.6, 4],
  ['flaps', true, false, 0.6, null, 3],
  ['flaps', true, true, 0.9, 0.6, 4],
]

test.each(table)(
  'answers: %s, stored list: %s, admission waiting: %s -> list at %s s, sent at %s s, %s changes of the notice',
  async (network, withList, withAdmission, list, sent, changes) => {
    const seen = await watchDoor(network, withList, withAdmission)
    if (import.meta.env.VITE_MEASURE) console.info(JSON.stringify({ network, withList, withAdmission, ...seen }))
    expect({ list: seen.list, sent: seen.sent, changes: seen.changes }).toEqual({ list, sent, changes })
    expect(seen.mostAtOnce).toBeLessThanOrEqual(1)
  },
)
