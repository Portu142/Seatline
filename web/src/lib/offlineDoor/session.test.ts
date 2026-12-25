// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { ApiError } from '../api'
import type { TicketVerdict } from '../door'
import { CHECK_LIMIT_MS } from './check'
import { memoryStore } from './memoryStore'
import { ALL_SENT_MS, createDoorSession, LIST_EVERY_MS, NoListError, RETRY_EVERY_MS, type DoorSession } from './session'
import type { DoorStore } from './store'
import { STORE_PATIENCE_MS } from './storeHealth'
import { at, codeOf, dayList, EVENING, scan, ticket } from './testKit'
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
    validate: vi.fn(async (_screening: string, _code: string, _id: string, _signal?: AbortSignal) => valid),
    tickets: vi.fn(async (_date: string | null, _signal?: AbortSignal) => dayList()),
    sendOfflineScans: vi.fn(async (scans: OfflineScan[], _signal?: AbortSignal) => scans.map((s) => resultOf(s))),
  }
  const down = (error: () => unknown = cut) => {
    for (const request of [api.validate, api.tickets, api.sendOfflineScans]) {
      request.mockImplementation(async () => {
        throw error()
      })
    }
  }
  const up = () => {
    api.validate.mockImplementation(async () => valid)
    api.tickets.mockImplementation(async () => dayList())
    api.sendOfflineScans.mockImplementation(async (scans) => scans.map((s) => resultOf(s)))
  }
  return { ...api, down, up }
}

let api: ReturnType<typeof server>
let store: ReturnType<typeof memoryStore>
let door: DoorSession
let stop: () => void

const realTimeout = setTimeout
/** Lets everything under way end: the timers are not real, but hashing a code is. */
const settle = () => new Promise<void>((resolve) => void realTimeout(resolve, 15))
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
  api = server()
  store = memoryStore()
  await open()
})
afterEach(() => {
  stop()
  vi.useRealTimers()
  vi.restoreAllMocks()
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
    vi.spyOn(AbortSignal, 'timeout').mockImplementation((ms) => {
      const controller = new AbortController()
      setTimeout(() => controller.abort(new DOMException('', 'TimeoutError')), ms)
      return controller.signal
    })
    api.validate.mockImplementation(
      (_screening, _code, _id, signal) =>
        new Promise((_, reject) => signal!.addEventListener('abort', () => reject(signal!.reason))),
    )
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
    const asked = () => api.sendOfflineScans.mock.calls.length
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
    for (let i = 0; i < 3; i++) {
      await pass(RETRY_EVERY_MS / 2)
      await result(2)
    }
    expect(api.sendOfflineScans).toHaveBeenCalled()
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

  test('the online event during a try is followed by another one', async () => {
    api.down()
    await result(1)
    let fail!: () => void
    api.sendOfflineScans.mockReturnValueOnce(new Promise((_, reject) => (fail = () => reject(cut()))))
    await pass(RETRY_EVERY_MS)
    window.dispatchEvent(new Event('online'))
    api.up()
    fail()
    await settle()
    expect(door.state()).toMatchObject({ connected: true, waiting: [] })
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

  test.each([false, true])(
    'with a connection and an admission waiting, after 30 s the server decides again (only writes fail: %s)',
    async (writes) => {
      api.down()
      await result(1)
      await settle()
      api.up()
      Object.assign(broken, { now: true, writes })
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
    },
  )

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
    broken.now = true
    await expect(door.check(one(2))).rejects.toBeInstanceOf(DoorStoreError)
    vi.setSystemTime(Date.now() + 60_000)
    await expect(door.check(one(2))).rejects.toBeInstanceOf(DoorStoreError)
    await settle()
    expect(door.state().storeFailed).toBe(false)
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
