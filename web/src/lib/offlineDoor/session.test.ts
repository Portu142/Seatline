// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../api'
import type { TicketVerdict } from '../door'
import { CHECK_LIMIT_MS } from './check'
import { memoryStore } from './memoryStore'
import { forgetMark, isListToForget, markListToForget, waitingHint } from './marks'
import { noticeOf } from './notice'
import { ALL_SENT_MS, createDoorSession, LIST_EVERY_MS, NoListError, RETRY_EVERY_MS, type DoorSession } from './session'
import type { DoorStore } from './store'
import { STORE_PATIENCE_MS } from './storeHealth'
import { at, codeOf, dayList, EVENING, scan, ticket, PAGE_SAVED } from './testKit'
import { DoorStoreError, type OfflineScan, type OfflineScanResult } from './types'

const staff = { id: 'sara-id', displayName: 'Sara' }
const one = (n: number) => ({ code: codeOf(n), screeningId: EVENING, staff })
const cut = () => new TypeError('Failed to fetch')
const valid: TicketVerdict = {
  result: 'Valid',
  reason: null,
  ticket: { id: 'seat', row: 'A', number: 1 },
  usedAt: null,
  usedBy: null,
  otherScreening: null,
}
/** A request that nobody answers, until its signal gives it up. */
const hang = (signal?: AbortSignal) =>
  new Promise<never>((_, reject) => signal!.addEventListener('abort', () => reject(signal!.reason)))
const resultOf = (sent: OfflineScan, more: Partial<OfflineScanResult> = {}): OfflineScanResult => ({
  id: sent.id,
  result: 'Admitted',
  ticket: { id: 'seat', row: 'A', number: 1 },
  movieTitle: 'Dune',
  scannedAt: sent.scannedAt,
  scannedBy: sent.scannedByName,
  usedAt: null,
  usedBy: null,
  ...more,
})

function server() {
  const api = {
    screenings: vi.fn(async (_date?: string, _signal?: AbortSignal) => (await dayList()).screenings),
    validate: vi.fn(async (_screening: string, _code: string, _id: string, _signal?: AbortSignal) => valid),
    tickets: vi.fn(async (_date: string | null, _signal?: AbortSignal) => dayList()),
    sendOfflineScans: vi.fn(async (scans: OfflineScan[], _signal?: AbortSignal) => scans.map((s) => resultOf(s))),
  }
  const down = (error: () => unknown = cut) => {
    for (const request of [api.screenings, api.validate, api.tickets, api.sendOfflineScans]) {
      request.mockImplementation(async () => {
        throw error()
      })
    }
  }
  const silent = () => {
    api.screenings.mockImplementation((_day, signal) => hang(signal))
    api.validate.mockImplementation((_screening, _code, _id, signal) => hang(signal))
    api.tickets.mockImplementation((_day, signal) => hang(signal))
    api.sendOfflineScans.mockImplementation((_scans, signal) => hang(signal))
  }
  const up = () => {
    api.screenings.mockImplementation(async () => (await dayList()).screenings)
    api.validate.mockImplementation(async () => valid)
    api.tickets.mockImplementation(async () => dayList())
    api.sendOfflineScans.mockImplementation(async (scans) => scans.map((s) => resultOf(s)))
  }
  return { ...api, down, silent, up }
}

let api: ReturnType<typeof server>
let store: ReturnType<typeof memoryStore>
let door: DoorSession
let stop: () => void

const realTimeout = setTimeout
const realTurn = (ms: number) => new Promise<void>((resolve) => void realTimeout(resolve, ms))
let hashing = 0
/** Counts the hashes under way, which end when the computer can. */
function watchHashes() {
  const digest = crypto.subtle.digest.bind(crypto.subtle)
  vi.spyOn(crypto.subtle, 'digest').mockImplementation(async (...asked) => {
    hashing++
    try {
      return await digest(...asked)
    } finally {
      hashing--
    }
  })
}
/** Lets everything under way end: the timers are not real, but hashing a code is. */
async function settle() {
  await realTurn(15)
  // One that ends can start another.
  for (let quiet = 0; quiet < 2; quiet = hashing > 0 ? 0 : quiet + 1) await realTurn(1)
}
async function pass(ms: number) {
  await vi.advanceTimersByTimeAsync(ms)
  await settle()
}
const hide = (hidden: boolean) => {
  vi.spyOn(document, 'hidden', 'get').mockReturnValue(hidden)
  document.dispatchEvent(new Event('visibilitychange'))
}
async function open(more: DoorStore = store) {
  door = createDoorSession(more, api)
  stop = door.start()
  await settle()
}
const result = async (n: number) => (await door.check(one(n))).result

beforeEach(async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'], now: at('19:50') })
  vi.spyOn(console, 'warn').mockImplementation(() => {})
  watchHashes()
  vi.spyOn(AbortSignal, 'timeout').mockImplementation((ms) => {
    const controller = new AbortController()
    setTimeout(() => controller.abort(new DOMException('', 'TimeoutError')), ms)
    return controller.signal
  })
  api = server()
  store = memoryStore()
  await open()
})
afterEach(async () => {
  stop()
  // Only one sending at a time in a tab, also between tests: the one under way has to give up.
  await vi.advanceTimersByTimeAsync(120_000)
  vi.useRealTimers()
  vi.restoreAllMocks()
  localStorage.clear()
})

describe('with a connection', () => {
  test('the server decides, and the list is asked for at the start and every minute while the page is visible', async () => {
    expect(door.state()).toMatchObject({ connected: true, prepared: true })
    expect(door.state().list?.tickets).toHaveLength(3)
    expect(await result(1)).toBe('Valid')
    expect(api.validate).toHaveBeenCalledTimes(1)
    expect(api.tickets).toHaveBeenCalledTimes(1)
    await pass(LIST_EVERY_MS)
    expect(api.tickets).toHaveBeenCalledTimes(2)
    hide(true)
    // One at a time: the next try is only scheduled once the one before has ended.
    for (let i = 0; i < 5; i++) await pass(LIST_EVERY_MS)
    const hidden = api.tickets.mock.calls.length
    expect(hidden).toBeLessThanOrEqual(3)
    hide(false)
    await settle()
    expect(api.tickets).toHaveBeenCalledTimes(hidden + 1)
    await pass(LIST_EVERY_MS)
    expect(api.tickets).toHaveBeenCalledTimes(hidden + 2)
  })

  test('seen again before a minute has passed, it still asks when it has', async () => {
    hide(true)
    await pass(LIST_EVERY_MS)
    const before = api.tickets.mock.calls.length
    hide(false)
    hide(true)
    hide(false)
    await pass(LIST_EVERY_MS)
    expect(api.tickets.mock.calls.length).toBeGreaterThan(before)
  })

  test('a cut right after a Valid does not forget it', async () => {
    await result(1)
    api.down()
    expect(await result(1)).toBe('AlreadyUsed')
  })

  test.each([404, 429, 403])(
    'a %i is an answer: the check fails as always and nothing goes offline',
    async (status) => {
      api.validate.mockRejectedValueOnce(new ApiError(status, 'no'))
      await expect(door.check(one(1))).rejects.toMatchObject({ status })
      expect(door.state().connected).toBe(true)
      expect(await store.waiting()).toHaveLength(0)
    },
  )

  test('a list that the server refuses to give is not a lack of connection', async () => {
    api.tickets.mockRejectedValue(new ApiError(429, 'slow down'))
    await pass(LIST_EVERY_MS)
    expect(door.state().connected).toBe(true)
  })
})

describe('losing the connection', () => {
  test('without an answer in 4 seconds the phone decides, and from then on at once', async () => {
    api.silent()
    let verdict: string | null = null
    void result(1).then((value) => (verdict = value))
    await settle()
    await pass(CHECK_LIMIT_MS - 1)
    expect(verdict).toBeNull()
    await pass(1)
    expect(verdict).toBe('Valid')
    expect(door.state().connected).toBe(false)
    expect(await result(2)).toBe('Valid')
    expect(api.validate).toHaveBeenCalledTimes(1)
  })

  const unanswered = Object.assign(new ApiError(401, 'expired'), { renewalUnanswered: true })
  test.each([
    ['a cut', cut()],
    ['a 5xx', new ApiError(502, 'bad gateway')],
    ['a session that could not be renewed', unanswered],
  ])('%s: the phone decides', async (_, error) => {
    api.validate.mockRejectedValueOnce(error)
    expect(await result(1)).toBe('Valid')
    expect(door.state()).toMatchObject({ connected: false })
    await settle()
    expect(door.state().waiting).toHaveLength(1)
  })

  test('the server is tried every 10 seconds, and when the browser says it is online', async () => {
    api.down()
    await result(1)
    await settle()
    const before = api.screenings.mock.calls.length
    const asked = () => api.screenings.mock.calls.length - before
    await pass(RETRY_EVERY_MS)
    expect(asked()).toBe(1)
    await pass(RETRY_EVERY_MS)
    expect(asked()).toBe(2)
    window.dispatchEvent(new Event('online'))
    await settle()
    expect(asked()).toBe(3)
    expect(door.state().connected).toBe(false)
  })

  test('checks one after another do not put the next try off', async () => {
    api.down()
    await result(1)
    const before = api.screenings.mock.calls.length
    for (let i = 0; i < 3; i++) {
      await pass(RETRY_EVERY_MS / 2)
      await result(2)
    }
    expect(api.screenings.mock.calls.length).toBeGreaterThan(before)
  })

  test('the browser saying that it is offline is only a reason to look', async () => {
    window.dispatchEvent(new Event('offline'))
    await settle()
    expect(door.state().connected).toBe(true)
    api.down()
    window.dispatchEvent(new Event('offline'))
    await settle()
    expect(door.state().connected).toBe(false)
  })

  test('without a list nobody decides, and the error says why the server did not', async () => {
    stop()
    api.down()
    store = memoryStore()
    await open()
    const failed = await door.check(one(1)).catch((error: unknown) => error)
    expect(failed).toBeInstanceOf(NoListError)
    expect((failed as Error).cause).toBeInstanceOf(TypeError)
  })

  test('the counter has the admissions of this phone once', async () => {
    api.down()
    await result(1)
    await settle()
    const inside = () => door.state().list?.screenings[0].inside
    expect(inside()).toBe(1)
    api.up()
    const used = await ticket(1, { status: 'Used' })
    const list = await dayList()
    api.tickets.mockResolvedValue({
      ...list,
      screenings: list.screenings.map((s, i) => (i === 0 ? { ...s, inside: 1 } : s)),
      tickets: [used, ...list.tickets.slice(1)],
    })
    await pass(RETRY_EVERY_MS)
    expect(door.state().waiting).toHaveLength(0)
    expect(inside()).toBe(1)
  })
})

describe('the connection returns', () => {
  test('what waits is sent in order, and until then a copy is caught by the phone', async () => {
    api.down()
    await result(2)
    await result(1)
    api.up()
    api.sendOfflineScans.mockResolvedValueOnce([])
    await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ connected: true, unsent: false })
    expect(await result(1)).toBe('AlreadyUsed')
    expect(api.validate).toHaveBeenCalledTimes(1)
    await pass(RETRY_EVERY_MS)
    expect(api.sendOfflineScans.mock.lastCall![0].map((s) => s.code)).toEqual([codeOf(2), codeOf(1)])
    expect(door.state()).toMatchObject({ waiting: [], allSent: true })
    await result(3)
    expect(api.validate).toHaveBeenCalledTimes(2)
    await pass(ALL_SENT_MS)
    expect(door.state().allSent).toBe(false)
  })

  test('what waited from before is sent when the page opens, and today can be checked before its list arrives', async () => {
    stop()
    store = memoryStore()
    const { id } = (await store.scanIdFor(codeOf(1), EVENING)) as { id: string }
    await store.admit(scan(1, id))
    api.sendOfflineScans.mockResolvedValue([])
    api.tickets.mockReturnValue(new Promise(() => {}))
    await open()
    expect(api.sendOfflineScans).toHaveBeenCalledTimes(1)
    expect(await result(2)).toBe('Valid')
    expect(await result(1)).toBe('AlreadyUsed')
    expect(api.validate).toHaveBeenCalledTimes(1)
  })

  test('what comes back without a result waits, and the door says so', async () => {
    api.down()
    await result(1)
    await result(2)
    api.up()
    api.sendOfflineScans.mockImplementation(async (scans) => scans.slice(1).map((s) => resultOf(s)))
    await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ connected: true, unsent: true, allSent: false })
    expect(door.state().waiting.map((s) => s.code)).toEqual([codeOf(1)])
    api.up()
    await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ waiting: [], unsent: false, allSent: true })
  })

  test('a sending that changes nothing twice in a row is said too: the first can be another tab at it', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockResolvedValue([])
    await pass(RETRY_EVERY_MS)
    expect(door.state().unsent).toBe(false)
    await pass(RETRY_EVERY_MS)
    expect(door.state().unsent).toBe(true)
  })

  test('a sending that the server refuses keeps them all', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockRejectedValue(new ApiError(429, 'slow down'))
    await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ connected: true, unsent: true })
    expect(door.state().waiting).toHaveLength(1)
  })

  test('conflicts stay until closed, also on another page', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockImplementation(async (scans) => scans.map((s) => resultOf(s, { result: 'Repeated' })))
    await pass(RETRY_EVERY_MS)
    expect(door.state().conflicts).toHaveLength(1)
    stop()
    await open()
    expect(door.state().conflicts).toHaveLength(1)
    await door.closeConflict(door.state().conflicts[0].id)
    expect(door.state().conflicts).toEqual([])
  })

  test('a list asked for before a check found no connection does not bring it back', async () => {
    let arrive!: () => void
    api.tickets.mockReturnValueOnce(new Promise((resolve) => (arrive = () => void dayList().then(resolve))))
    await pass(LIST_EVERY_MS)
    api.validate.mockRejectedValueOnce(cut())
    await result(1)
    arrive()
    await settle()
    expect(door.state().connected).toBe(false)
    await pass(RETRY_EVERY_MS)
    expect(door.state().connected).toBe(true)
  })

  test('nor does a list that never came take it away from a door whose checks are answered', async () => {
    let fail!: () => void
    api.tickets.mockReturnValueOnce(new Promise((_, reject) => (fail = () => reject(cut()))))
    await pass(LIST_EVERY_MS)
    await result(1)
    fail()
    await settle()
    expect(door.state().connected).toBe(true)
  })

  test('connected and what waits are said together: nothing says that there is a connection before all is sent', async () => {
    api.down()
    await result(1)
    await settle()
    api.up()
    const seen: string[] = []
    door.subscribe(() => {
      const { connected, waiting, allSent } = door.state()
      seen.push(`${connected ? 'connected' : 'offline'} ${waiting.length}${allSent ? ' all sent' : ''}`)
    })
    await pass(RETRY_EVERY_MS)
    expect([...new Set(seen)]).toEqual(['offline 1', 'connected 0 all sent'])
  })

  test('a sending without an answer: with no connection it says so at once, and with one it says what is left', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockRejectedValue(cut())
    await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ connected: true, unsent: true })
    api.sendOfflineScans.mockImplementation(async () => {
      api.down()
      throw cut()
    })
    await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ connected: false, unsent: false })
    expect(door.state().waiting).toHaveLength(1)
  })
})

describe('a network that never answers', () => {
  test('what the phone has is there before any answer', async () => {
    api.down()
    await result(1)
    await result(2)
    api.up()
    api.sendOfflineScans.mockImplementation(async (scans) => [resultOf(scans[0], { result: 'Repeated' })])
    await pass(RETRY_EVERY_MS)
    stop()
    api.silent()
    await open()
    expect(door.state().list?.tickets).toHaveLength(3)
    expect(door.state().waiting).toHaveLength(1)
    expect(door.state().conflicts).toHaveLength(1)
    await pass(CHECK_LIMIT_MS)
    expect(door.state().connected).toBe(false)
  })

  test('opened with nothing to send, it knows in the time of a check that there is no connection', async () => {
    stop()
    api.silent()
    await open()
    await pass(CHECK_LIMIT_MS)
    expect(door.state().connected).toBe(false)
  })

  test('but a check that is answered meanwhile knows better', async () => {
    stop()
    api.screenings.mockImplementation((_day, signal) => hang(signal))
    await open()
    expect(await result(1)).toBe('Valid')
    expect(door.state().answered).toBe(true)
    await pass(CHECK_LIMIT_MS)
    expect(door.state()).toMatchObject({ connected: true, prepared: true })
  })

  test('without a connection it is asked every 10 seconds, also while something long is under way', async () => {
    api.silent()
    void result(1)
    await settle()
    await pass(CHECK_LIMIT_MS)
    expect(door.state().connected).toBe(false)
    const asked = api.screenings.mock.calls.length
    for (let i = 0; i < 60; i++) await pass(1_000)
    expect(api.screenings.mock.calls.length - asked).toBeGreaterThanOrEqual(5)
    expect(api.screenings.mock.calls.length - asked).toBeLessThanOrEqual(7)
    // It comes back without the browser saying anything, and nobody waits for the long one to give up.
    api.up()
    for (let i = 0; i < 15; i++) await pass(1_000)
    expect(door.state()).toMatchObject({ connected: true, waiting: [] })
  })

  test('the online event gives up the sending under way and starts again', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockImplementation((_scans, signal) => hang(signal))
    await pass(RETRY_EVERY_MS)
    const given = api.sendOfflineScans.mock.lastCall![1]!
    expect(given.aborted).toBe(false)
    api.up()
    window.dispatchEvent(new Event('online'))
    await settle()
    expect(given.aborted).toBe(true)
    expect(door.state()).toMatchObject({ connected: true, waiting: [], sending: false })
  })

  test('and the list under way too, which says nothing of the connection', async () => {
    api.tickets.mockImplementation((_day, signal) => hang(signal))
    await pass(LIST_EVERY_MS)
    const before = api.tickets.mock.calls.length
    api.up()
    window.dispatchEvent(new Event('online'))
    await settle()
    expect(api.tickets).toHaveBeenCalledTimes(before + 1)
    expect(door.state().connected).toBe(true)
  })
})

describe('a server that takes longer than a check', () => {
  /** Answers `value` after `ms`, unless it is given up. */
  const after = <T>(ms: number, value: T, signal?: AbortSignal) =>
    new Promise<T>((resolve, reject) => {
      signal!.addEventListener('abort', () => reject(signal!.reason))
      setTimeout(() => resolve(value), ms)
    })
  const seconds = async (n: number) => {
    for (let i = 0; i < n; i++) await pass(1_000)
  }
  const online = () => window.dispatchEvent(new Event('online'))
  const slowList = async (ms: number) => {
    const list = await dayList()
    api.screenings.mockImplementation((_day, signal) => hang(signal))
    api.tickets.mockImplementation((_day, signal) => after(ms, list, signal))
  }

  test.each([true, false])('what is long is tried less often if there is a list (%s)', async (withList) => {
    stop()
    if (!withList) store = memoryStore()
    api.screenings.mockImplementation((_day, signal) => hang(signal))
    api.tickets.mockClear().mockRejectedValue(cut())
    await open()
    await seconds(65)
    if (withList) expect(api.tickets.mock.calls.length).toBeLessThanOrEqual(3)
    else expect(api.tickets.mock.calls.length).toBeGreaterThanOrEqual(6)
  })

  test('the online event does not wait for that', async () => {
    stop()
    api.screenings.mockImplementation((_day, signal) => hang(signal))
    api.tickets.mockClear().mockRejectedValue(cut())
    await open()
    await seconds(8)
    expect(api.tickets).toHaveBeenCalledTimes(1)
    online()
    await seconds(5)
    expect(api.tickets).toHaveBeenCalledTimes(2)
  })

  test('questions that are answered now and then do not start a long one over for ever', async () => {
    api.down()
    await result(1)
    let asked = 0
    api.up()
    api.screenings.mockImplementation((_day, signal) => (asked++ % 2 ? after(300, [], signal) : hang(signal)))
    api.sendOfflineScans.mockImplementation((scans, signal) =>
      after(
        20_000,
        scans.map((s) => resultOf(s)),
        signal,
      ),
    )
    online()
    await seconds(60)
    expect(await store.waiting()).toEqual([])
    expect(api.sendOfflineScans).toHaveBeenCalledTimes(2)
  })

  test('without a list, it is asked for although the sending took too long', async () => {
    api.down()
    await result(1)
    stop()
    await store.clearList()
    await slowList(20_000)
    api.sendOfflineScans.mockImplementation((_scans, signal) => hang(signal))
    await open()
    await seconds(60)
    expect(door.state().list).not.toBeNull()
  })

  test('the list is asked for although the last one is recent, to know whether there is a connection', async () => {
    await seconds(20)
    await slowList(5_000)
    online()
    await seconds(5)
    expect(door.state().connected).toBe(false)
    await seconds(6)
    expect(door.state().connected).toBe(true)
  })

  test('a check that found no connection meanwhile is worth more than the list', async () => {
    await slowList(5_000)
    api.validate.mockImplementation((_screening, _code, _id, signal) => hang(signal))
    online()
    await seconds(2)
    void result(1)
    await seconds(9)
    expect(api.tickets.mock.calls.length).toBeGreaterThan(1)
    expect(door.state().connected).toBe(false)
  })

  test('nor does a sending overrule it', async () => {
    api.down()
    await result(1)
    stop()
    await store.clearList()
    api.up()
    api.tickets.mockImplementation((_day, signal) => hang(signal))
    api.sendOfflineScans.mockImplementation((scans, signal) =>
      after(
        3_000,
        scans.map((s) => resultOf(s)),
        signal,
      ),
    )
    api.validate.mockRejectedValue(cut())
    await open()
    await expect(door.check(one(2))).rejects.toThrow()
    await seconds(4)
    expect(await store.waiting()).toEqual([])
    expect(door.state().connected).toBe(false)
  })

  test('one that has just been lost twice is not trusted for a list that arrives', async () => {
    for (let i = 0; i < 2; i++) {
      api.down()
      online()
      await seconds(1)
      if (i === 0) {
        api.up()
        online()
        await seconds(1)
        expect(door.state().connected).toBe(true)
      }
    }
    await slowList(5_000)
    online()
    const asked = api.tickets.mock.calls.length
    await seconds(11)
    expect(api.tickets.mock.calls.length).toBeGreaterThan(asked)
    expect(door.state().connected).toBe(false)
  })

  test('a connection that comes back brings the list again', async () => {
    await seconds(15)
    api.down()
    online()
    await seconds(5)
    const asked = api.tickets.mock.calls.length
    api.up()
    online()
    await settle()
    expect(api.tickets).toHaveBeenCalledTimes(asked + 1)
  })

  test('a sending of 25 s is finished though the browser says online and offline all the time', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockImplementation((scans, signal) =>
      after(
        25_000,
        scans.map((s) => resultOf(s)),
        signal,
      ),
    )
    const burst = async (n: number) => {
      for (let i = 0; i < n; i++) {
        window.dispatchEvent(new Event(i % 2 ? 'offline' : 'online'))
        await pass(2_000)
      }
    }
    await burst(20)
    expect(await store.waiting()).toEqual([])
    expect(api.sendOfflineScans.mock.calls.length).toBeLessThanOrEqual(2)
  })

  test('and one that never ends is still started over every 40 s', async () => {
    api.down()
    await result(1)
    api.silent()
    api.sendOfflineScans.mockClear()
    for (let i = 0; i < 60; i++) {
      window.dispatchEvent(new Event(i % 2 ? 'offline' : 'online'))
      await pass(2_000)
    }
    expect(api.sendOfflineScans).toHaveBeenCalledTimes(3)
  })

  test.each([
    ['fails', () => Promise.reject(new ApiError(500, 'no'))],
    ['takes too long', (signal?: AbortSignal) => hang(signal)],
  ])('the list is renewed although the sending %s, and the notice stays', async (_how, sending) => {
    api.down()
    await result(1)
    await slowList(5_000)
    api.sendOfflineScans.mockImplementation((_scans, signal) => sending(signal))
    const asked = api.tickets.mock.calls.length
    const said: boolean[] = []
    door.subscribe(() => {
      if (said.at(-1) !== door.state().connected) said.push(door.state().connected)
    })
    await seconds(180)
    expect(api.tickets.mock.calls.length - asked).toBeGreaterThanOrEqual(2)
    expect(said).toEqual([false])
    expect(await store.waiting()).toHaveLength(1)
  })

  test('a page that closes lets its sending finish, and asks nothing else', async () => {
    api.down()
    await result(1)
    await slowList(5_000)
    api.sendOfflineScans.mockImplementation((scans, signal) =>
      after(
        20_000,
        scans.map((s) => resultOf(s)),
        signal,
      ),
    )
    online()
    await seconds(6)
    const asked = api.screenings.mock.calls.length
    stop()
    api.screenings.mockImplementation(async () => [])
    await seconds(20)
    expect(api.screenings).toHaveBeenCalledTimes(asked)
    expect(await store.waiting()).toEqual([])
  })

  test('nor does it begin to ask if it closes during the first question', async () => {
    api.down()
    await result(1)
    await slowList(20_000)
    api.sendOfflineScans.mockImplementation((_scans, signal) => hang(signal))
    online()
    await seconds(2)
    stop()
    const asked = api.screenings.mock.calls.length
    await seconds(25)
    expect(api.screenings).toHaveBeenCalledTimes(asked)
  })

  test('an event that came too soon interrupts later', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockClear().mockImplementation((_scans, signal) => hang(signal))
    online()
    await seconds(1)
    online()
    await seconds(1)
    online()
    await seconds(4)
    const early = api.sendOfflineScans.mock.calls.length
    await seconds(20)
    expect(api.sendOfflineScans).toHaveBeenCalledTimes(early)
    // That one gives up after 30 s, and the next one is the one interrupted.
    await seconds(12)
    const sendings = api.sendOfflineScans.mock.calls.length
    await seconds(5)
    expect(api.sendOfflineScans).toHaveBeenCalledTimes(sendings + 1)
  })

  test('opened again, nothing is known of the connection', () => {
    expect(door.state().answered).toBe(true)
    stop()
    stop = door.start()
    expect(door.state().answered).toBe(false)
  })
})

describe('a network that answers by halves', () => {
  const reopen = async () => {
    stop()
    const texts: string[] = []
    door = createDoorSession(store, api)
    door.subscribe(() => {
      const { text } = noticeOf(door.state(), staff.id, PAGE_SAVED)
      if (text !== texts.at(-1)) texts.push(text)
    })
    stop = door.start()
    await settle()
    return texts
  }

  test.each(['hangs', 'fails'])(
    'the server answers but the list %s: connected, and it stays so',
    async (how) => {
      if (how === 'hangs') api.tickets.mockImplementation((_day, signal) => hang(signal))
      else api.tickets.mockRejectedValue(new ApiError(502, 'bad gateway'))
      const texts = await reopen()
      for (let i = 0; i < 300; i++) await pass(1_000)
      expect(door.state()).toMatchObject({ connected: true, prepared: true })
      expect(api.tickets.mock.calls.length).toBeGreaterThan(3)
      expect(texts).toHaveLength(1)
      store = memoryStore()
      const without = await reopen()
      for (let i = 0; i < 300; i++) await pass(1_000)
      expect(without).toHaveLength(2)
    },
    20_000,
  )

  test('a slow server that refuses the sending does not go on and off', async () => {
    api.down()
    await result(1)
    const slow =
      <T>(answer: () => T) =>
      (signal?: AbortSignal) =>
        new Promise<T>((resolve, reject) => {
          signal!.addEventListener('abort', () => reject(signal!.reason))
          setTimeout(() => {
            try {
              resolve(answer())
            } catch (error) {
              reject(error)
            }
          }, 5_000)
        })
    const list = await dayList()
    api.screenings.mockImplementation((_day, signal) => slow(() => list.screenings)(signal))
    api.tickets.mockImplementation((_day, signal) => slow(() => list)(signal))
    api.sendOfflineScans.mockImplementation((_scans, signal) =>
      slow((): OfflineScanResult[] => {
        throw new ApiError(429, 'slow down')
      })(signal),
    )
    const texts = await reopen()
    for (let i = 0; i < 120; i++) await pass(1_000)
    expect(door.state()).toMatchObject({ connected: true, unsent: true })
    expect(texts).toHaveLength(3)
  })

  test('a browser that says online and offline all the time does not stop a sending', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockImplementation(
      (scans, signal) =>
        new Promise((resolve, reject) => {
          signal!.addEventListener('abort', () => reject(signal!.reason))
          setTimeout(() => resolve(scans.map((s) => resultOf(s))), 5_000)
        }),
    )
    for (let i = 0; i < 15; i++) {
      window.dispatchEvent(new Event(i % 2 ? 'offline' : 'online'))
      await pass(2_000)
    }
    expect(await store.waiting()).toEqual([])
  })

  test('on a network that comes and goes the phone decides, what waits is sent, and it ends when the network is steady', async () => {
    let up = true
    const turn = async () => {
      up = !up
      if (up) api.up()
      else api.down()
      window.dispatchEvent(new Event(up ? 'online' : 'offline'))
      await pass(2_000)
    }
    for (let i = 0; i < 4; i++) await turn()
    expect(up).toBe(true)
    expect(door.state().connected).toBe(false)
    expect(await result(1)).toBe('Valid')
    expect(api.validate).not.toHaveBeenCalled()
    for (let i = 0; i < 40; i++) {
      await turn()
      expect(door.state().connected).toBe(false)
    }
    expect(await store.waiting()).toEqual([])
    for (let i = 0; i < 20; i++) await pass(1_000)
    expect(door.state().connected).toBe(true)
  })

  test('an event that came too soon to interrupt is not lost', async () => {
    api.silent()
    window.dispatchEvent(new Event('online'))
    await pass(1_000)
    window.dispatchEvent(new Event('online'))
    await pass(1_000)
    const asked = api.screenings.mock.calls.length
    window.dispatchEvent(new Event('online'))
    await settle()
    expect(api.screenings).toHaveBeenCalledTimes(asked)
    api.up()
    for (let i = 0; i < 10; i++) await pass(1_000)
    expect(door.state().connected).toBe(true)
  })

  test('given up between the answer and storing it, it still says that all was sent', async () => {
    let go!: () => void
    const slowStore: DoorStore = {
      ...store,
      settle: async (results) => {
        await new Promise<void>((resolve) => (go = resolve))
        return store.settle(results)
      },
    }
    stop()
    await open(slowStore)
    api.down()
    await result(1)
    api.up()
    await pass(RETRY_EVERY_MS)
    window.dispatchEvent(new Event('online'))
    go()
    await settle()
    expect(door.state()).toMatchObject({ connected: true, waiting: [], allSent: true })
  })

  test('opened with something waiting, it does not say that there is a connection before knowing', async () => {
    api.down()
    await result(1)
    api.silent()
    const texts = await reopen()
    expect(texts).toEqual(['Looking for a connection…'])
    await pass(CHECK_LIMIT_MS)
    expect(texts).toEqual(['Looking for a connection…', 'Offline: this phone decides.'])
  })
})

describe('a store that fails', () => {
  const broken = { now: false, unsupported: false, writes: false }
  /** Fails while `broken.now`; with `writes`, only what stores something. */
  const failing = (): DoorStore =>
    Object.fromEntries(
      Object.entries(store).map(([name, operation]) => [
        name,
        async (...args: never[]) => {
          const reads = ['readList', 'waiting', 'conflicts'].includes(name)
          if (broken.now && !(reads && broken.writes)) throw new DoorStoreError('no', null, broken.unsupported)
          return (operation as (...args: never[]) => unknown)(...args)
        },
      ]),
    ) as unknown as DoorStore
  beforeEach(async () => {
    Object.assign(broken, { now: false, unsupported: false, writes: false })
    stop()
    await open(failing())
  })

  test('offline it lets nobody in', async () => {
    api.down()
    await result(2)
    broken.now = true
    await expect(door.check(one(1))).rejects.toBeInstanceOf(DoorStoreError)
    broken.now = false
    expect(await store.waiting()).toHaveLength(1)
  })

  const said = () => noticeOf(door.state(), staff.id, PAGE_SAVED).text
  const cannotSave = 'This phone can’t save data. It won’t check tickets without a connection.'

  test('with a connection and an admission waiting, after 30 s of failing to store the server decides again', async () => {
    api.down()
    await result(1)
    await settle()
    api.up()
    Object.assign(broken, { now: true, writes: true })
    await pass(RETRY_EVERY_MS)
    expect(door.state().connected).toBe(true)
    await expect(door.check(one(2))).rejects.toBeInstanceOf(DoorStoreError)
    expect(door.state().storeFailed).toBe(false)
    await pass(STORE_PATIENCE_MS)
    expect(door.state()).toMatchObject({ storeFailed: true, connected: true })
    expect(await result(2)).toBe('Valid')
    const asked = api.validate.mock.calls.length
    expect(await result(1)).toBe('AlreadyUsed')
    expect(await result(2)).toBe('AlreadyUsed')
    expect(api.validate).toHaveBeenCalledTimes(asked)

    broken.now = false
    await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ storeFailed: false, waiting: [] })
  })

  test('if it cannot even be read, the server decides at once, and the page says so', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockResolvedValue([])
    await pass(RETRY_EVERY_MS)
    expect(said()).toBe('Connected. This phone decides until everything is sent.')
    broken.now = true
    const guests = [2, ...Array.from({ length: 24 }, (_, i) => 10 + i)]
    for (const n of guests) {
      expect(await result(n)).toBe('Valid')
      await pass(1_000)
      expect(said()).toBe(cannotSave)
    }
    const asked = api.validate.mock.calls.length
    expect(await result(1)).toBe('AlreadyUsed')
    expect(await result(2)).toBe('AlreadyUsed')
    expect(api.validate).toHaveBeenCalledTimes(asked)

    // It can be read again: something waits, so the phone has the turn.
    broken.now = false
    await door.check(one(2))
    await settle()
    expect(said()).toBe('Connected. This phone decides until everything is sent.')
    await expect(door.check(one(3))).resolves.toMatchObject({ reason: 'other_screening' })
    expect(api.validate).toHaveBeenCalledTimes(asked)
  })

  test('nor if only the list cannot be read', async () => {
    api.down()
    await result(1)
    api.up()
    api.sendOfflineScans.mockResolvedValue([])
    stop()
    await open({ ...store, readList: async () => Promise.reject(new DoorStoreError('no')) })
    expect(await result(2)).toBe('Valid')
    expect(said()).toBe(cannotSave)
  })

  test('if the store has failed, a list that arrives gives the turn to the server though the sending fails', async () => {
    api.down()
    await result(1)
    Object.assign(broken, { now: true, writes: true })
    // Somebody comes, and that is how it is known.
    await expect(door.check(one(2))).rejects.toBeInstanceOf(DoorStoreError)
    for (let i = 0; i < 4; i++) await pass(RETRY_EVERY_MS)
    expect(door.state()).toMatchObject({ storeFailed: true, connected: false })
    api.up()
    api.screenings.mockImplementation((_day, signal) => hang(signal))
    api.sendOfflineScans.mockRejectedValue(new ApiError(500, 'no'))
    window.dispatchEvent(new Event('online'))
    await pass(CHECK_LIMIT_MS)
    expect(door.state().connected).toBe(true)
    expect(await result(2)).toBe('Valid')
  })

  test('with nothing to send, it is noticed all the same, and so is that it works again', async () => {
    Object.assign(broken, { now: true, writes: true })
    await pass(LIST_EVERY_MS)
    for (let i = 0; i < 4; i++) await pass(RETRY_EVERY_MS)
    expect(door.state().storeFailed).toBe(true)
    broken.now = false
    await pass(RETRY_EVERY_MS)
    expect(door.state().storeFailed).toBe(false)
  })

  test('two failures with a night in between are not in a row', async () => {
    api.down()
    await result(1)
    await settle()
    api.up()
    api.sendOfflineScans.mockResolvedValue([])
    await pass(RETRY_EVERY_MS)
    Object.assign(broken, { now: true, writes: true })
    await expect(door.check(one(2))).rejects.toBeInstanceOf(DoorStoreError)
    vi.setSystemTime(Date.now() + 60_000)
    await expect(door.check(one(2))).rejects.toBeInstanceOf(DoorStoreError)
    await settle()
    expect(door.state().storeFailed).toBe(false)
  })

  describe('on a network that has just been lost twice the server decides', () => {
    /** One guest a second. Their tickets are valid and not on the list. Tells how many did not get in. */
    const refused = async (guests: number, first: number, network: (second: number) => void = () => {}) => {
      let refusals = 0
      for (let i = 0; i < guests; i++) {
        network(i)
        await pass(1_000)
        const verdict = await door.check(one(first + i)).catch(() => null)
        if (verdict?.result !== 'Valid') refusals++
      }
      return refusals
    }
    const change = (up: boolean) => {
      if (up) api.up()
      else api.down()
      window.dispatchEvent(new Event(up ? 'online' : 'offline'))
    }
    beforeEach(async () => {
      stop()
      Object.assign(broken, { now: true, unsupported: true })
      await open(failing())
      for (const up of [false, true, false, true]) {
        change(up)
        await pass(1_000)
      }
    })

    test.each(['the store can keep nothing', 'there is a list but nothing can be stored', 'the list never comes'])(
      '3 s down and 5 s up, and %s: everybody who comes while it is up is answered',
      async (why) => {
        if (why !== 'the store can keep nothing') {
          stop()
          Object.assign(broken, { now: false, unsupported: false })
          if (why === 'the list never comes') {
            store = memoryStore()
            api.tickets.mockRejectedValue(new ApiError(400, 'no'))
          }
          await open(failing())
          expect(door.state().list === null).toBe(why === 'the list never comes')
          if (why !== 'the list never comes') Object.assign(broken, { now: true, writes: true })
        }
        let refusals = 0
        for (let i = 0; i < 15; i++) {
          change(false)
          await pass(3_000)
          change(true)
          if (why === 'the list never comes') api.tickets.mockRejectedValue(new ApiError(400, 'no'))
          refusals += await refused(4, 10 + i * 4)
          await pass(1_000)
        }
        expect(refusals).toBe(0)
      },
    )

    test.each([
      ['the list is quick', 300, 2],
      ['the list is as late', 5_000, 6],
    ])('checks are quick, the questions late and %s', async (_name, ms, limit) => {
      const late = <T>(after: number, value: T, signal?: AbortSignal) =>
        new Promise<T>((resolve, reject) => {
          signal!.addEventListener('abort', () => reject(signal!.reason))
          setTimeout(() => resolve(value), after)
        })
      const list = await dayList()
      api.screenings.mockImplementation((_day, signal) => late(5_000, [], signal))
      api.tickets.mockImplementation((_day, signal) => late(ms, list, signal))
      window.dispatchEvent(new Event('online'))
      // Nobody comes until the question is late.
      await pass(CHECK_LIMIT_MS)
      expect(door.state().connected).toBe(false)
      expect(await refused(120, 100)).toBeLessThanOrEqual(limit)
    })

    test('a check that is answered in time tells that there is a connection', async () => {
      api.silent()
      window.dispatchEvent(new Event('online'))
      await pass(CHECK_LIMIT_MS - 1_000)
      let answer!: (verdict: typeof valid) => void
      api.validate.mockImplementation(() => new Promise((resolve) => (answer = resolve)))
      const checking = door.check(one(5))
      await pass(1_000)
      expect(door.state().connected).toBe(false)
      answer(valid)
      expect((await checking).result).toBe('Valid')
      expect(door.state().connected).toBe(true)
    })
  })

  test('a page that can never store says so at once and works with the server', async () => {
    stop()
    Object.assign(broken, { now: true, unsupported: true })
    await open(failing())
    expect(door.state()).toMatchObject({ connected: true, storeFailed: true })
    expect(await result(1)).toBe('Valid')
    api.down()
    await expect(door.check(one(2))).rejects.toBeInstanceOf(DoorStoreError)
    expect(door.state().connected).toBe(false)
    api.up()
    await pass(RETRY_EVERY_MS)
    expect(door.state().connected).toBe(true)
  })
})

describe('what is known of the phone without reading its store', () => {
  test('how many admissions wait, as soon as there is one and until they are sent', async () => {
    expect(waitingHint()).toBe(0)
    api.down()
    await result(1)
    expect(waitingHint()).toBe(1)
    await result(2)
    expect(waitingHint()).toBe(2)
    api.up()
    await pass(RETRY_EVERY_MS)
    expect(await store.waiting()).toEqual([])
    expect(waitingHint()).toBe(0)
  })

  test('a wrong count is put right by the next look, and loses nothing', async () => {
    api.down()
    await result(1)
    localStorage.clear()
    await pass(RETRY_EVERY_MS)
    expect(waitingHint()).toBe(1)
    expect(await door.waiting()).toHaveLength(1)
  })

  test('a browser that does not let it be written lets somebody in all the same', async () => {
    api.down()
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('full', 'QuotaExceededError')
    })
    expect(await result(1)).toBe('Valid')
  })
})

describe('somebody signed out and the page closed before the list was deleted', () => {
  test('it goes when the door opens, before it is shown, and today’s takes its place', async () => {
    api.down()
    await result(1)
    stop()
    markListToForget()
    const lists: (string | undefined)[] = []
    door = createDoorSession(store, api)
    door.subscribe(() => lists.push(door.state().list?.asOf))
    stop = door.start()
    await settle()
    expect(lists.length).toBeGreaterThan(0)
    expect(lists.filter(Boolean)).toEqual([])
    expect(isListToForget()).toBe(false)
    expect(await store.waiting()).toHaveLength(1)
    api.up()
    await pass(RETRY_EVERY_MS)
    await pass(RETRY_EVERY_MS)
    expect(door.state().list).not.toBeNull()
  })

  test('asked for twice at once, it is deleted once', async () => {
    stop()
    const clearList = vi.fn(store.clearList)
    await open({ ...store, clearList })
    await Promise.all([door.forgetList(), door.forgetList()])
    expect(clearList).toHaveBeenCalledTimes(1)
    await door.forgetList()
    expect(clearList).toHaveBeenCalledTimes(2)
  })

  test('if it cannot be deleted, a new one takes its place and is not deleted later', async () => {
    stop()
    markListToForget()
    const clearList = vi.fn(store.clearList).mockRejectedValueOnce(new DoorStoreError('no'))
    await open({ ...store, clearList })
    expect(isListToForget()).toBe(false)
    expect(door.state().list).not.toBeNull()
    api.down()
    await pass(LIST_EVERY_MS)
    expect(clearList).toHaveBeenCalledTimes(1)
    expect(door.state()).toMatchObject({ connected: false })
    expect(door.state().list).not.toBeNull()
    expect(await result(1)).toBe('Valid')
  })

  test('while it cannot be deleted or replaced, it is neither shown nor used, and it is tried again', async () => {
    stop()
    markListToForget()
    api.down()
    const clearList = vi.fn(store.clearList).mockRejectedValueOnce(new DoorStoreError('no'))
    await open({ ...store, clearList })
    expect(await store.readList()).not.toBeNull()
    expect(door.state().list).toBeNull()
    await expect(door.check(one(1))).rejects.toThrow(NoListError)
    expect(isListToForget()).toBe(true)
    await pass(RETRY_EVERY_MS)
    expect(isListToForget()).toBe(false)
    expect(await store.readList()).toBeNull()
  })

  test('a page that closed with the new list stored and the mark still there: the next one keeps the list', async () => {
    stop()
    markListToForget()
    const mark = forgetMark()!
    const { turn } = await store.beginList()
    await store.saveList(await dayList(), 0, turn, undefined, mark)
    api.down()
    await open()
    expect(isListToForget()).toBe(false)
    expect(door.state().list).not.toBeNull()
    expect(await result(1)).toBe('Valid')
  })

  test('the deletion of another tab that comes late does not take the new list away', async () => {
    stop()
    markListToForget()
    let go!: () => void
    const late = new Promise<void>((resolve) => (go = resolve))
    const slow = createDoorSession({ ...store, clearList: (mark) => late.then(() => store.clearList(mark)) }, api)
    const deleting = slow.forgetList()
    await open({ ...store, clearList: () => Promise.reject(new DoorStoreError('no')) })
    expect(door.state().list).not.toBeNull()
    go()
    await deleting
    expect(await store.readList()).not.toBeNull()
    expect(slow.state().list).not.toBeNull()
  })

  test('somebody signs out again during the deletion of the one before: theirs is deleted too', async () => {
    markListToForget()
    let go!: () => void
    const late = new Promise<void>((resolve) => (go = resolve))
    const clearList = vi.fn(store.clearList).mockImplementationOnce(async () => {
      await late
      return false
    })
    const other = createDoorSession({ ...store, clearList }, api)
    const deleting = other.forgetList()
    markListToForget()
    void other.forgetList()
    go()
    await deleting
    expect(isListToForget()).toBe(false)
    expect(await store.readList()).toBeNull()
  })

  test('a list that the phone refuses does not take its place', async () => {
    stop()
    markListToForget()
    api.tickets.mockImplementation(async () => ({ ...(await dayList()), date: '2026-12-24' }))
    await open({ ...store, clearList: () => Promise.reject(new DoorStoreError('no')) })
    expect(api.tickets).toHaveBeenCalledTimes(2)
    expect(isListToForget()).toBe(true)
    expect(door.state().list).toBeNull()
  })

  test('nor does the one on its way when somebody signs out again', async () => {
    stop()
    markListToForget()
    let arrive!: () => void
    api.tickets.mockReturnValueOnce(new Promise((resolve) => (arrive = () => void dayList().then(resolve))))
    await open({ ...store, clearList: () => Promise.reject(new DoorStoreError('no')) })
    markListToForget()
    arrive()
    await settle()
    expect(isListToForget()).toBe(true)
    expect(door.state().list).toBeNull()
  })
})

test('signing out deletes the list, also one on its way, and keeps what waits', async () => {
  api.down()
  await result(1)
  api.up()
  api.sendOfflineScans.mockResolvedValue([])
  let arrive!: () => void
  api.tickets.mockReturnValueOnce(new Promise((resolve) => (arrive = () => void dayList().then(resolve))))
  await pass(RETRY_EVERY_MS)
  stop()
  await door.forgetList()
  arrive()
  await settle()
  expect(await store.readList()).toBeNull()
  expect(door.state().list).toBeNull()
  expect(await door.waiting()).toHaveLength(1)
})

describe('after a reload with admissions to send, the phone cannot read them', () => {
  /** How many of the next reads fail. */
  let failures: number
  const failing = () => ({
    ...store,
    waiting: async () => {
      if (failures-- > 0) throw new DoorStoreError('no')
      return store.waiting()
    },
  })
  beforeEach(async () => {
    api.down()
    await result(1)
    stop()
    api.up()
    api.sendOfflineScans.mockResolvedValue([])
    api.validate.mockClear()
    failures = Infinity
  })

  test('once more when a ticket is checked: it reads again, and a copy of the ticket does not get in', async () => {
    await open(failing())
    failures = 1
    expect(await result(1)).toBe('AlreadyUsed')
    expect(api.validate).not.toHaveBeenCalled()
  })

  test('at all: the server decides, and the staff are told what may not have been sent', async () => {
    await open(failing())
    expect(await result(2)).toBe('Valid')
    expect(api.validate).toHaveBeenCalledTimes(1)
    expect(noticeOf(door.state(), staff.id, PAGE_SAVED)).toMatchObject({
      tone: 'warn',
      note: t.door.offline.mayWait(1),
    })
  })
})

describe('signed out in another tab', () => {
  const stored = (key: string, newValue: string | null) =>
    window.dispatchEvent(new StorageEvent('storage', { key, newValue }))

  test('this one stops and does not store the list again', async () => {
    let arrive!: () => void
    api.tickets.mockReturnValueOnce(new Promise((resolve) => (arrive = () => void dayList().then(resolve))))
    await pass(LIST_EVERY_MS)
    stored('seatline.refreshToken', null)
    arrive()
    await settle()
    const asked = api.tickets.mock.calls.length
    window.dispatchEvent(new Event('online'))
    void door.catchUp()
    for (let i = 0; i < 3; i++) await pass(LIST_EVERY_MS)
    expect(api.tickets).toHaveBeenCalledTimes(asked)
    expect(await store.readList()).toBeNull()
    expect(door.state().list).toBeNull()
  })

  test('if somebody has signed in since, it stops too, and the list is theirs', async () => {
    localStorage.setItem('seatline.refreshToken', 'theirs')
    stored('seatline.refreshToken', null)
    await settle()
    const asked = api.tickets.mock.calls.length
    await pass(LIST_EVERY_MS)
    localStorage.clear()
    expect(api.tickets).toHaveBeenCalledTimes(asked)
    expect(await store.readList()).not.toBeNull()
  })

  test('a renewed session, or anything else stored, does not stop it', async () => {
    stored('seatline.refreshToken', 'new')
    stored('seatline-theme', null)
    await settle()
    expect(await store.readList()).not.toBeNull()
    const asked = api.tickets.mock.calls.length
    await pass(LIST_EVERY_MS)
    expect(api.tickets).toHaveBeenCalledTimes(asked + 1)
  })

  describe('and somebody signs in there', () => {
    const session = (role: string) => ({
      accessToken: 'a',
      accessTokenExpiresAt: new Date(at('20:30')).toISOString(),
      refreshToken: 'newer',
      refreshTokenExpiresAt: new Date(at('23:30')).toISOString(),
      user: { id: 'marcos-id', email: 'marcos@seatline.dev', displayName: 'Marcos', roles: [role] },
    })
    const answers = vi.fn<() => Promise<Response>>()
    const signIn = async () => {
      stored('seatline.refreshToken', null)
      await settle()
      expect(await store.readList()).toBeNull()
      localStorage.setItem('seatline.refreshToken', 'new')
      stored('seatline.refreshToken', 'new')
      await settle()
    }
    beforeEach(() => vi.stubGlobal('fetch', answers))
    afterEach(() => {
      localStorage.clear()
      vi.unstubAllGlobals()
    })

    test('this one goes on, with the new session', async () => {
      answers.mockImplementation(async () => Response.json(session('validator')))
      await signIn()
      expect(await store.readList()).not.toBeNull()
      const asked = api.tickets.mock.calls.length
      await pass(LIST_EVERY_MS)
      expect(api.tickets).toHaveBeenCalledTimes(asked + 1)
    })

    test('also when the renewal has no answer at first', async () => {
      answers.mockRejectedValueOnce(cut()).mockImplementation(async () => Response.json(session('admin')))
      await signIn()
      expect(await store.readList()).toBeNull()
      await pass(RETRY_EVERY_MS)
      expect(await store.readList()).not.toBeNull()
    })

    test('but not if the page is closed while the session is renewed', async () => {
      let arrive!: () => void
      answers.mockReturnValue(new Promise((resolve) => (arrive = () => resolve(Response.json(session('validator'))))))
      await signIn()
      stop()
      arrive()
      await settle()
      expect(await store.readList()).toBeNull()
    })

    test('but not for a customer, nor once the page is closed', async () => {
      answers.mockImplementation(async () => Response.json(session('customer')))
      await signIn()
      await pass(LIST_EVERY_MS)
      expect(await store.readList()).toBeNull()
      stop()
      answers.mockImplementation(async () => Response.json(session('validator')))
      stored('seatline.refreshToken', 'newest')
      await pass(LIST_EVERY_MS)
      expect(await store.readList()).toBeNull()
    })
  })
})
