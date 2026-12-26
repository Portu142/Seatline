import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { ApiError } from '../api'
import type { TicketVerdict } from '../door'
import { checkOffline, checkOnline, whoDecides } from './check'
import { idbStore } from './idbStore'
import { memoryStore } from './memoryStore'
import { MAX_REMEMBERED } from './scanIdentity'
import type { DoorStore } from './store'
import { downloadList, sendWaiting } from './sync'
import { at, codeOf, dayList, EVENING, iso, scan, ticket } from './testKit'
import { DoorStoreError, type DoorTicketList, type OfflineScan } from './types'

const staff = { id: 'sara-id', displayName: 'Sara' }
const NOW = at('19:50')
const check = (n: number) => ({ code: ` ${codeOf(n)} `, screeningId: EVENING, staff })
const verdict = (result: TicketVerdict['result']): TicketVerdict => ({
  result,
  reason: null,
  ticket: { id: 'seat', row: 'A', number: 1 },
  usedAt: null,
  usedBy: null,
  otherScreening: null,
})
const noAnswer = () => new TypeError('Failed to fetch')

/** The API, answering in order; `ids` are the scan ids it was asked with. */
function server(...answers: (TicketVerdict | Error)[]) {
  const ids: string[] = []
  const validate = vi.fn(async (_screening: string, _code: string, scanId: string, _signal?: AbortSignal) => {
    ids.push(scanId)
    const answer = answers.shift()!
    if (answer instanceof Error) throw answer
    return answer
  })
  return { validate, ids }
}

function brokenStore(): DoorStore {
  const fail = async () => {
    throw new DoorStoreError('no space')
  }
  return new Proxy({} as DoorStore, { get: () => fail })
}

let store: DoorStore
const save = async (list: DoorTicketList, offset = 0) =>
  store.saveList(list, offset, (await store.beginList()).turn, NOW)
const idNow = async (n: number) => (await store.scanIdFor(codeOf(n), EVENING)).id
beforeEach(async () => {
  store = memoryStore()
  await save(await dayList())
  vi.spyOn(console, 'warn').mockImplementation(() => {})
})
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('checkOnline', () => {
  test('asks with the trimmed code, the stored id and a limit of 4 seconds', async () => {
    const limit = vi.spyOn(AbortSignal, 'timeout')
    const api = server(noAnswer())
    await expect(checkOnline(store, api, check(1), NOW)).rejects.toThrow('Failed to fetch')
    expect(limit).toHaveBeenCalledWith(4_000)
    const id = await idNow(1)
    expect(api.validate).toHaveBeenCalledWith(EVENING, codeOf(1), id, limit.mock.results[0].value)
  })

  test.each([
    ['no connection', noAnswer()],
    ['a server error', new ApiError(500, '')],
    ['too many requests', new ApiError(429, '')],
    ['a lost session', new ApiError(401, '')],
    ['a screening that is gone', new ApiError(404, '')],
  ])('after %s the same id is used again, until there is a verdict', async (_, failure) => {
    const api = server(failure, verdict('NotValid'), verdict('AlreadyUsed'), verdict('Valid'))
    await expect(checkOnline(store, api, check(1), NOW)).rejects.toBe(failure)
    for (let i = 0; i < 3; i++) await checkOnline(store, api, check(1), NOW)
    expect(api.ids[1]).toBe(api.ids[0])
    expect(new Set(api.ids).size).toBe(3)
  })

  test('valid: the ticket is used on this phone too, so a cut right after does not forget it', async () => {
    expect(await checkOnline(store, server(verdict('Valid')), check(1), NOW)).toEqual(verdict('Valid'))
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({
      result: 'AlreadyUsed',
      usedAt: iso('19:50'),
      usedBy: 'Sara',
    })
    expect(await store.waiting()).toEqual([])
  })

  test('two tabs asking at once with the same ticket: one lets the person in', async () => {
    const api = server(verdict('Valid'), verdict('Valid'))
    const both = [checkOnline(store, api, check(1), NOW), checkOnline(store, api, check(1), NOW)]
    const results = (await Promise.all(both)).map((v) => v.result)
    expect(results.sort()).toEqual(['AlreadyUsed', 'Valid'])
  })

  test('a phone that cannot store still checks online, and repeats a lost check with its id', async () => {
    const broken = brokenStore()
    const api = server(noAnswer(), verdict('AlreadyUsed'), verdict('Valid'))
    await expect(checkOnline(broken, api, check(2), NOW)).rejects.toThrow('Failed to fetch')
    expect(await checkOnline(broken, api, check(2), NOW)).toEqual(verdict('AlreadyUsed'))
    expect(await checkOnline(broken, api, check(2), NOW)).toEqual(verdict('Valid'))
    expect(api.ids[1]).toBe(api.ids[0])
    expect(api.ids[2]).not.toBe(api.ids[0])
  })

  test('without AbortSignal.timeout it still asks the server', async () => {
    vi.stubGlobal(
      'AbortSignal',
      class extends AbortSignal {
        static override timeout = undefined as never
      },
    )
    expect(await checkOnline(store, server(verdict('AlreadyUsed')), check(1), NOW)).toEqual(verdict('AlreadyUsed'))
  })

  test('a copy of a ticket whose admission waits is already used, and the server is not asked', async () => {
    await checkOffline(store, check(1), NOW)
    const [waiting] = await store.waiting()
    const api = server()
    expect(await checkOnline(store, api, check(1), NOW + 60_000)).toMatchObject({
      result: 'AlreadyUsed',
      usedAt: iso('19:50'),
      usedBy: 'Sara',
    })
    expect(api.validate).not.toHaveBeenCalled()
    expect(await store.waiting()).toEqual([waiting])
  })
})

describe('a store that fails once keeps the identity of the scan', () => {
  const failOnce = (method: 'markUsed' | 'noteUsed' | 'scanIdFor') =>
    vi.spyOn(store, method).mockRejectedValueOnce(new DoorStoreError('no space'))

  test.each([
    ['is noted at the next operation', false],
    ['cannot be noted then either', true],
  ])('an admission that could not be noted and %s: a copy does not get in offline', async (_, twice) => {
    failOnce('markUsed')
    if (twice) failOnce('noteUsed')
    expect(await checkOnline(store, server(verdict('Valid')), check(1), NOW)).toEqual(verdict('Valid'))
    expect(await checkOffline(store, check(1), NOW + 60_000)).toMatchObject({
      result: 'AlreadyUsed',
      ticket: { id: 'seat-1' },
      usedAt: iso('19:50'),
      usedBy: 'Sara',
    })
    expect(await store.waiting()).toEqual([])
    // Noted by now: it does not depend on this tab any more.
    await vi.waitFor(async () =>
      expect((await store.readList(NOW))!.tickets[0]).toMatchObject({ status: 'Used', usedBy: 'Sara' }),
    )
  })

  test.each([false, true])('nor online: the server is not asked (note failing again: %s)', async (twice) => {
    failOnce('markUsed')
    if (twice) failOnce('noteUsed')
    const api = server(verdict('Valid'))
    await checkOnline(store, api, check(1), NOW)
    expect(await checkOnline(store, api, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed', usedBy: 'Sara' })
    expect(api.ids).toHaveLength(1)
  })

  test('the id could not be stored and the answer was lost, with a stored id never sent: it is asked again with the one sent', async () => {
    const stored = await idNow(1)
    failOnce('scanIdFor')
    const api = server(noAnswer(), verdict('Valid'))
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    expect(await checkOnline(store, api, check(1), NOW)).toEqual(verdict('Valid'))
    expect(api.ids[0]).not.toBe(stored)
    expect(api.ids[1]).toBe(api.ids[0])
  })

  test('and offline it is queued with that id, so the server does not see a repeat', async () => {
    await idNow(1) // Never sent.
    failOnce('scanIdFor')
    const api = server(noAnswer())
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
    expect((await store.waiting()).map((s) => s.id)).toEqual(api.ids)
  })

  test('that id ends with the admission: once it is sent, a copy is another scan', async () => {
    failOnce('scanIdFor')
    const api = server(noAnswer(), verdict('AlreadyUsed'))
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    await checkOffline(store, check(1), NOW)
    const [{ id, scannedAt }] = await store.waiting()
    const entry = { ticket: null, movieTitle: null, usedAt: null, usedBy: null }
    const sendOfflineScans = async () => [{ id, result: 'Admitted' as const, scannedAt, scannedBy: 'Sara', ...entry }]
    await sendWaiting(store, { sendOfflineScans })
    await checkOnline(store, api, check(1), NOW)
    expect(api.ids[1]).not.toBe(api.ids[0])
  })

  test('the id could not be stored and the server admits: valid, and noted', async () => {
    failOnce('scanIdFor')
    expect(await checkOnline(store, server(verdict('Valid')), check(1), NOW)).toEqual(verdict('Valid'))
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed', usedBy: 'Sara' })
  })

  test('offline, a store that cannot give the id is an error', async () => {
    failOnce('scanIdFor')
    await expect(checkOffline(store, check(1), NOW)).rejects.toBeInstanceOf(DoorStoreError)
  })
})

describe('checkOffline', () => {
  test('without a list it does not decide', async () => {
    expect(await checkOffline(memoryStore(), check(1), NOW)).toBeNull()
  })

  test('valid once: stored with the time of the server and who scanned it, then already used', async () => {
    await save(await dayList(), -3_600_000)
    const phoneClock = NOW + 3_600_000
    expect(await checkOffline(store, check(1), phoneClock)).toMatchObject({ result: 'Valid' })
    const [waiting] = await store.waiting()
    expect(waiting).toEqual(scan(1, waiting.id, { scannedAt: iso('19:50') }))
    expect(await checkOffline(store, check(1), phoneClock)).toMatchObject({
      result: 'AlreadyUsed',
      reason: null,
      ticket: { id: 'seat-1' },
      usedAt: iso('19:50'),
      usedBy: 'Sara',
    })
    expect(await store.waiting()).toHaveLength(1)
  })

  test('two tabs at once: one lets the person in', async () => {
    const results = await Promise.all([checkOffline(store, check(1), NOW), checkOffline(store, check(1), NOW)])
    expect(results.map((v) => v!.result).sort()).toEqual(['AlreadyUsed', 'Valid'])
    expect(await store.waiting()).toHaveLength(1)
  })

  test('an admission that cannot be stored is an error, never valid', async () => {
    vi.spyOn(store, 'admit').mockRejectedValue(new DoorStoreError('no space'))
    await expect(checkOffline(store, check(1), NOW)).rejects.toBeInstanceOf(DoorStoreError)
  })

  test('the lost answer had admitted: the phone sends that same scan, and a copy does not get in', async () => {
    const api = server(noAnswer())
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
    expect((await store.waiting()).map((s) => s.id)).toEqual(api.ids)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  })

  test('a list that shows the scan of the lost answer as used does not turn the person away', async () => {
    const api = server(noAnswer())
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    const entry = { status: 'Used', usedAt: iso('19:50'), usedBy: 'Sara', usedScanId: api.ids[0] } as const
    await save(await dayList({ tickets: [await ticket(1, entry)] }))
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  })

  test('what is not valid stores nothing', async () => {
    expect(await checkOffline(store, { ...check(1), code: 'hello' }, NOW)).toMatchObject({ reason: 'forged' })
    expect(await checkOffline(store, check(3), NOW)).toMatchObject({ reason: 'other_screening' })
    expect(await store.waiting()).toEqual([])
  })
})

/** A server that knows its tickets by scan id, like the real one. `lose` drops the answer of the next check. */
function realServer() {
  const usedBy = new Map<string, string>()
  const server = {
    lose: false,
    ids: [] as string[],
    usedBy: (n: number) => usedBy.get(codeOf(n)),
    validate: async (_screening: string, code: string, scanId: string) => {
      server.ids.push(scanId)
      if (!usedBy.has(code)) usedBy.set(code, scanId)
      if (server.lose) {
        server.lose = false
        throw noAnswer()
      }
      return verdict(usedBy.get(code) === scanId ? 'Valid' : 'AlreadyUsed')
    },
  }
  return server
}

describe('the server admitted the scan, its answer was lost, and then the store fails once', () => {
  const failId = () => vi.spyOn(store, 'scanIdFor').mockRejectedValueOnce(new DoorStoreError('no space'))
  let api: ReturnType<typeof realServer>
  beforeEach(async () => {
    api = realServer()
    api.lose = true
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    expect(api.usedBy(1)).toBe(api.ids[0])
  })

  test('the phone could not decide: the next time the same scan is queued', async () => {
    failId()
    await expect(checkOffline(store, check(1), NOW)).rejects.toBeInstanceOf(DoorStoreError)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
    expect((await store.waiting()).map((s) => s.id)).toEqual([api.usedBy(1)])
  })

  test('and with a newer list that has it as used, its owner still goes in', async () => {
    failId()
    await checkOffline(store, check(1), NOW).catch(() => undefined)
    const entry = { status: 'Used', usedAt: iso('19:50'), usedBy: 'Sara', usedScanId: api.usedBy(1)! } as const
    await save(await dayList({ tickets: [await ticket(1, entry)] }))
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
  })

  test('online it is asked again with the same id, and then a copy does not get in', async () => {
    failId()
    expect(await checkOnline(store, api, check(1), NOW)).toEqual(verdict('Valid'))
    expect(await checkOnline(store, api, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  })

  test('a tab that does not know the id, and could not store its own, asks with the one the server may know', async () => {
    const reloaded = { ...store }
    vi.spyOn(reloaded, 'scanIdFor').mockRejectedValueOnce(new DoorStoreError('no space'))
    api.lose = true
    await checkOnline(reloaded, api, check(1), NOW).catch(() => undefined)
    expect(api.ids[1]).not.toBe(api.ids[0])
    expect(await checkOnline(reloaded, api, check(1), NOW)).toEqual(verdict('Valid'))
    expect(api.ids[2]).toBe(api.ids[0])
  })

  test('once the phone has let the owner in, the id is not used again even if the store fails', async () => {
    await checkOffline(store, check(1), NOW)
    const [{ id, scannedAt }] = await store.waiting()
    const entry = { ticket: null, movieTitle: null, usedAt: null, usedBy: null }
    const sendOfflineScans = async () => [{ id, result: 'Admitted' as const, scannedAt, scannedBy: 'Sara', ...entry }]
    await sendWaiting(store, { sendOfflineScans })
    failId()
    expect(await checkOnline(store, api, check(1), NOW)).toEqual(verdict('AlreadyUsed'))
    expect(api.ids[1]).not.toBe(id)
  })

  test('another tab let the owner in meanwhile: the id has ended there, and a copy here does not get in', async () => {
    const otherTab = { ...store }
    expect(await checkOnline(otherTab, api, check(1), NOW)).toEqual(verdict('Valid'))
    failId()
    expect(await checkOnline(store, api, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed', usedBy: 'Sara' })
    expect(await checkOnline(store, api, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  })
})

describe('which id a check is made with', () => {
  type Stored = 'none' | 'sent' | 'not sent' | 'spent'
  type Last = 'none' | 'same' | 'another, stored' | 'another, never stored'
  type Id = 'stored' | 'last' | 'new'
  test.each<[Stored, Last, Id, Id]>([
    // stored, last given to this tab, when the store works, when it fails
    ['none', 'none', 'new', 'new'],
    ['none', 'same', 'new', 'last'],
    ['none', 'another, stored', 'new', 'last'],
    ['none', 'another, never stored', 'last', 'last'],
    ['sent', 'none', 'stored', 'new'],
    ['sent', 'same', 'stored', 'last'],
    ['sent', 'another, stored', 'stored', 'last'],
    ['sent', 'another, never stored', 'stored', 'last'],
    ['not sent', 'none', 'stored', 'new'],
    ['not sent', 'same', 'stored', 'last'],
    ['not sent', 'another, stored', 'stored', 'last'],
    ['not sent', 'another, never stored', 'last', 'last'],
    ['spent', 'none', 'new', 'new'],
    ['spent', 'same', 'new', 'last'],
    ['spent', 'another, stored', 'new', 'last'],
    ['spent', 'another, never stored', 'new', 'last'],
  ])('stored: %s; last given: %s', async (stored, last, works, fails) => {
    for (const [failing, expected] of [
      [false, works],
      [true, fails],
    ] as const) {
      const phone = memoryStore()
      await phone.saveList(await dayList(), 0, (await phone.beginList()).turn, NOW)
      const fail = () => vi.spyOn(phone, 'scanIdFor').mockRejectedValueOnce(new DoorStoreError('no space'))
      const api = server(noAnswer(), noAnswer(), noAnswer())
      const ask = () => checkOnline(phone, api, check(1), NOW).catch(() => undefined)

      if (stored === 'not sent' && last === 'same') {
        // Given to a check of the phone that could not store its admission.
        vi.spyOn(phone, 'admit').mockRejectedValueOnce(new DoorStoreError('no space'))
        await checkOffline(phone, check(1), NOW).catch(() => undefined)
      } else if (last !== 'none') {
        if (last === 'another, never stored') fail()
        await ask()
      }
      const lastId = api.ids[0] ?? (last === 'same' ? (await phone.scanIdFor(codeOf(1), EVENING)).id : undefined)
      // What follows happens in another tab.
      let storedId: string | null = null
      if (last !== 'same') {
        await phone.forgetScanId(codeOf(1), EVENING)
        if (stored !== 'none') {
          storedId = (await phone.scanIdFor(codeOf(1), EVENING, { sending: stored !== 'not sent' })).id
        }
      } else storedId = lastId
      if (stored === 'none') await phone.forgetScanId(codeOf(1), EVENING)
      if (stored === 'spent') await phone.markUsed(scan(1, storedId!))

      if (failing) fail()
      await ask()
      const id = api.ids.at(-1)
      const which =
        id === lastId && last !== 'none'
          ? last === 'same' && !failing
            ? 'stored'
            : 'last'
          : id === storedId
            ? 'stored'
            : 'new'
      expect([failing, which]).toEqual([failing, expected])
    }
  })
})

test('while an admission cannot be noted, its id stays stored but no copy gets it', async () => {
  const api = realServer()
  vi.spyOn(store, 'noteUsed').mockRejectedValue(new DoorStoreError('no space'))
  vi.spyOn(store, 'markUsed').mockRejectedValue(new DoorStoreError('no space'))
  expect(await checkOnline(store, api, check(1), NOW)).toEqual(verdict('Valid'))
  expect(await store.scanIdFor(codeOf(1), EVENING)).toEqual({ id: api.ids[0] })
  expect(await checkOnline(store, api, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed', usedBy: 'Sara' })
})

test('after a long failure the first check answers before the notes are written, all in one go', async () => {
  const api = realServer()
  const { noteUsed } = store
  const notes = vi.spyOn(store, 'noteUsed').mockRejectedValue(new DoorStoreError('no space'))
  vi.spyOn(store, 'markUsed').mockRejectedValue(new DoorStoreError('no space'))
  for (const n of [1, 2, 3]) await checkOnline(store, api, check(n), NOW)
  await vi.waitFor(() => expect(notes).toHaveBeenCalled())
  await new Promise((resolve) => setTimeout(resolve, 0))

  notes.mockClear()
  let finish!: () => void
  const written = new Promise<void>((resolve) => (finish = resolve))
  notes.mockImplementation(async (scans) => {
    await written
    return noteUsed(scans)
  })
  expect(await checkOnline(store, api, check(2), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  expect((await store.readList(NOW))!.tickets.map((t) => t.status)).toEqual(['Valid', 'Valid', 'Valid'])
  finish()
  await vi.waitFor(async () =>
    expect((await store.readList(NOW))!.tickets.map((t) => t.status)).toEqual(['Used', 'Used', 'Used']),
  )
  expect(notes.mock.calls.map(([scans]) => scans.map((s) => s.code))).toEqual([[codeOf(1), codeOf(2), codeOf(3)]])
})

test('an id first given offline and then sent while the store failed is not replaced by another tab', async () => {
  vi.spyOn(store, 'admit').mockRejectedValueOnce(new DoorStoreError('no space'))
  await checkOffline(store, check(1), NOW).catch(() => undefined)
  vi.spyOn(store, 'scanIdFor').mockRejectedValueOnce(new DoorStoreError('no space'))
  const marks = vi.spyOn(store, 'markSent').mockRejectedValueOnce(new DoorStoreError('no space'))
  const api = realServer()
  api.lose = true
  await checkOnline(store, api, check(1), NOW).catch(() => undefined)
  // The mark failed too. A check of any other code stores it.
  await vi.waitFor(() => expect(marks).toHaveBeenCalledTimes(1))
  await checkOffline(store, check(2), NOW)
  await vi.waitFor(() => expect(marks).toHaveBeenCalledTimes(2))
  await marks.mock.results[1].value
  expect(await store.scanIdFor(codeOf(1), EVENING, { known: 'of-another-tab' })).toEqual({ id: api.usedBy(1) })
  await checkOffline(store, check(2), NOW)
  expect(marks).toHaveBeenCalledTimes(2)
})

test('nor when the phone looks at it again before the mark is stored', async () => {
  const admit = vi.spyOn(store, 'admit').mockRejectedValueOnce(new DoorStoreError('no space'))
  await checkOffline(store, check(1), NOW).catch(() => undefined)
  vi.spyOn(store, 'scanIdFor').mockRejectedValueOnce(new DoorStoreError('no space'))
  const marks = vi.spyOn(store, 'markSent').mockRejectedValueOnce(new DoorStoreError('no space'))
  const api = realServer()
  api.lose = true
  await checkOnline(store, api, check(1), NOW).catch(() => undefined)
  await vi.waitFor(() => expect(marks).toHaveBeenCalledTimes(1))
  admit.mockRejectedValueOnce(new DoorStoreError('no space'))
  await checkOffline(store, check(1), NOW).catch(() => undefined)
  await vi.waitFor(() => expect(marks).toHaveBeenCalledTimes(2))
  await marks.mock.results[1].value
  expect(await store.scanIdFor(codeOf(1), EVENING, { known: 'of-another-tab' })).toEqual({ id: api.usedBy(1) })
})

describe('the page remembers who it let in', () => {
  const METHODS = [
    'readList',
    'scanIdFor',
    'admit',
    'markUsed',
    'noteUsed',
    'markSent',
    'waiting',
    'forgetScanId',
  ] as const
  /** The store stops working, until `vi.restoreAllMocks`. */
  const breakStore = () => {
    for (const method of METHODS) vi.spyOn(store, method).mockRejectedValue(new DoorStoreError('gone'))
  }
  const copy = (n = 1) => checkOnline(store, server(verdict('Valid')), check(n), NOW + 60_000)
  /** Whether the memory has let go of the first ticket. The store fails, or it would know by itself. */
  const serverIsAsked = async () => {
    vi.spyOn(store, 'scanIdFor').mockRejectedValueOnce(new DoorStoreError('no space'))
    const api = server(verdict('AlreadyUsed'))
    await checkOnline(store, api, check(1), NOW)
    return api.ids.length === 1
  }
  const inHere = { result: 'AlreadyUsed', ticket: { id: 'seat-1' }, usedAt: iso('19:50'), usedBy: 'Sara' }
  const send = (result: 'Admitted' | 'Repeated' = 'Admitted') =>
    sendWaiting(store, {
      sendOfflineScans: async (scans: OfflineScan[]) =>
        scans.map(({ id, scannedAt }) => ({
          id,
          result,
          scannedAt,
          scannedBy: 'Sara',
          ticket: null,
          movieTitle: null,
          usedAt: null,
          usedBy: null,
        })),
    })
  const download = async (more: Partial<DoorTicketList> = {}) => {
    const list = await dayList(more)
    await downloadList(store, { tickets: async () => list })
  }
  beforeEach(() => vi.useFakeTimers({ toFake: ['Date'], now: NOW }))
  afterEach(() => vi.useRealTimers())

  test('let in offline and the store fails for good: a copy is already used, without asking', async () => {
    await checkOffline(store, check(1), NOW)
    breakStore()
    const api = server(verdict('Valid'))
    expect(await checkOnline(store, api, check(1), NOW)).toMatchObject(inHere)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject(inHere)
    expect(api.ids).toEqual([])
    // Nobody else gets in for it.
    await expect(checkOffline(store, check(2), NOW)).rejects.toBeInstanceOf(DoorStoreError)
  })

  test('the store fails once: the server is not asked with another id', async () => {
    await checkOffline(store, check(1), NOW)
    vi.spyOn(store, 'scanIdFor').mockRejectedValueOnce(new DoorStoreError('no space'))
    const api = realServer()
    expect(await checkOnline(store, api, check(1), NOW)).toMatchObject(inHere)
    expect(api.usedBy(1)).toBeUndefined()
  })

  test('let in online with a store that fails for good', async () => {
    breakStore()
    expect(await copy()).toEqual(verdict('Valid'))
    expect(await copy()).toMatchObject({ result: 'AlreadyUsed', ticket: { id: 'seat' }, usedBy: 'Sara' })
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'AlreadyUsed' })
  })

  test('the same scan asked twice at once with a store that fails: one goes in', async () => {
    breakStore()
    const api = server(noAnswer(), verdict('Valid'), verdict('Valid'))
    await checkOnline(store, api, check(1), NOW).catch(() => undefined)
    const both = await Promise.all([1, 1].map((n) => checkOnline(store, api, check(n), NOW)))
    expect(both.map((v) => v.result).sort()).toEqual(['AlreadyUsed', 'Valid'])
  })

  test('the browser emptied the store: still already used', async () => {
    await checkOffline(store, check(1), NOW)
    vi.spyOn(store, 'readList').mockResolvedValueOnce(null)
    expect(await checkOffline(store, check(1), NOW)).toMatchObject(inHere)
    vi.spyOn(store, 'readList').mockResolvedValueOnce({ ...(await dayList()), clockOffset: 0 })
    vi.spyOn(store, 'scanIdFor').mockResolvedValueOnce({ id: 'fresh' })
    expect(await checkOffline(store, check(1), NOW)).toMatchObject(inHere)
  })

  test('the server admitted a ticket that is not on the list: a copy is already used, not unknown', async () => {
    await checkOnline(store, server(verdict('Valid')), check(99), NOW)
    expect(await checkOffline(store, check(99), NOW)).toMatchObject({
      result: 'AlreadyUsed',
      ticket: { id: 'seat' },
      usedAt: iso('19:50'),
      usedBy: 'Sara',
    })
    expect(await checkOffline(store, check(98), NOW)).toMatchObject({ result: 'NotValid', reason: 'not_in_list' })
  })

  test('what the list knows of a ticket this page let in still comes first', async () => {
    await checkOnline(store, server(verdict('Valid')), check(1), NOW)
    await save(await dayList({ tickets: [await ticket(1, { status: 'Cancelled' })] }))
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ reason: 'cancelled' })
  })

  test('another tab had let them in: it is not remembered as of this one', async () => {
    vi.spyOn(store, 'markUsed').mockResolvedValueOnce({ admitted: false, usedAt: null, usedBy: 'Leo' })
    expect(await copy()).toMatchObject({ result: 'AlreadyUsed', usedBy: 'Leo' })
    expect(await copy()).toEqual(verdict('Valid'))
  })

  test.each(['Admitted', 'Repeated'] as const)('until it is settled (%s): then the server says', async (result) => {
    await checkOffline(store, check(1), NOW)
    await send(result)
    breakStore()
    expect(await copy()).toEqual(verdict('Valid'))
  })

  test('a sending without an answer, or whose results could not be stored, settles nothing', async () => {
    await checkOffline(store, check(1), NOW)
    vi.spyOn(store, 'settle').mockRejectedValueOnce(new DoorStoreError('no space'))
    await send()
    breakStore()
    expect(await copy()).toMatchObject(inHere)
  })

  test('a new list that still has it as free does not end one that waits; one that has it as used does', async () => {
    await checkOffline(store, check(1), NOW)
    await download()
    expect(await copy()).toMatchObject(inHere)
    await download({ tickets: [await ticket(1, { status: 'Used' })] })
    expect(await serverIsAsked()).toBe(true)
  })

  test('one the server admitted ends with a list asked for later, not with one asked for before', async () => {
    let answer!: (list: DoorTicketList) => void
    const tickets = vi.fn(() => new Promise<DoorTicketList>((resolve) => (answer = resolve)))
    const early = downloadList(store, { tickets })
    await vi.waitFor(() => expect(tickets).toHaveBeenCalled())
    await copy()
    answer(await dayList())
    await early
    expect(await copy()).toMatchObject({ result: 'AlreadyUsed' })
    await download()
    expect(await copy()).toEqual(verdict('Valid'))
  })

  test('one freed by a list of another tab can be let in offline again', async () => {
    await copy()
    await save(await dayList())
    expect(await checkOffline(store, check(1), NOW)).toMatchObject({ result: 'Valid' })
  })

  test("it ends with the day: not while the day's list is in use, but when the next one takes its place", async () => {
    await checkOffline(store, check(1), NOW)
    const nextDay = { date: '2026-12-26', screenings: [], tickets: [] }
    await download({ ...nextDay, asOf: iso('19:51') })
    expect(await copy()).toMatchObject(inHere)
    vi.setSystemTime(at('00:30', '2026-12-26'))
    await download({ ...nextDay, asOf: iso('00:30', '2026-12-26') })
    expect(await serverIsAsked()).toBe(true)
  })

  test('it has a limit: the first to be forgotten is one that the server and the store know', async () => {
    const many = memoryStore()
    const list = await dayList()
    await many.saveList(list, 0, (await many.beginList()).turn, NOW)
    const ask = (n: number) => checkOnline(many, server(verdict('Valid')), check(n), NOW)
    await checkOffline(many, check(1), NOW)
    vi.spyOn(many, 'scanIdFor').mockImplementation(async () => ({ id: 'any' }))
    vi.spyOn(many, 'markUsed').mockImplementation(async () => ({ admitted: true }))
    for (let n = 2; n <= MAX_REMEMBERED + 1; n++) await ask(n)
    expect(await ask(1)).toMatchObject({ result: 'AlreadyUsed' })
    expect(await ask(3)).toMatchObject({ result: 'AlreadyUsed' })
    expect(await ask(2)).toEqual(verdict('Valid'))
  })

  test('and if there is none, the oldest', async () => {
    const broken = brokenStore()
    const ask = (n: number) => checkOnline(broken, server(verdict('Valid')), check(n), NOW)
    for (let n = 1; n <= MAX_REMEMBERED + 1; n++) await ask(n)
    expect(await ask(2)).toMatchObject({ result: 'AlreadyUsed' })
    expect(await ask(1)).toEqual(verdict('Valid'))
  })
})

describe('whoDecides', () => {
  const failing = (error: Error) => ({ ...store, waiting: async () => Promise.reject(error) })

  test('without a connection, the phone', async () => {
    expect(await whoDecides(store, false)).toBe('phone')
    expect(await whoDecides(failing(new DoorStoreError('', null, true)), false)).toBe('phone')
  })

  test('with it, the phone until its admissions are sent, whichever tab they are of', async () => {
    expect(await whoDecides(store, true)).toBe('server')
    await checkOffline(store, check(1), NOW)
    expect(await whoDecides({ ...store }, true)).toBe('phone')
    expect(await whoDecides(store, true)).toBe('phone')
  })

  test('a store that cannot say gives the turn to the server', async () => {
    expect(await whoDecides(failing(new DoorStoreError('gone')), true)).toBe('server')
  })

  test('but one read that fails is only that: it is read again', async () => {
    await checkOffline(store, check(1), NOW)
    const waiting = vi.fn(store.waiting).mockRejectedValueOnce(new DoorStoreError('once'))
    expect(await whoDecides({ ...store, waiting }, true)).toBe('phone')
  })

  test('and so does one that has failed, but only with a connection', async () => {
    // It can still read that something waits, but not store another admission.
    await checkOffline(store, check(1), NOW)
    expect(await whoDecides(store, true, true)).toBe('server')
    expect(await whoDecides(store, false, true)).toBe('phone')
  })

  test('on a page that can never store, nothing waits: the server', async () => {
    vi.stubGlobal('indexedDB', undefined)
    expect(await whoDecides(idbStore(), true)).toBe('server')
  })
})
