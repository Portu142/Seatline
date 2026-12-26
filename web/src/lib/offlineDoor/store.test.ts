import { afterEach, describe, expect, test, vi } from 'vitest'
import { createDoorStore, DOOR_TABLES, newScanId, type RunTransaction } from './store'
import { idbStore, OPEN_LIMIT_MS, REOPEN_AFTER_MS } from './idbStore'
import { memoryStore } from './memoryStore'
import { at, codeOf, dayList, EVENING, scan } from './testKit'
import { DoorStoreError, type OfflineScan } from './types'

afterEach(() => {
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('a phone that cannot store', () => {
  const everyCall = (store: ReturnType<typeof idbStore>) => [
    store.readList(),
    store.beginList(),
    dayList().then((list) => store.saveList(list, 0, 1)),
    store.admit(scan(1, 'scan-1')),
    store.markUsed(scan(1, 'scan-1')),
    store.scanIdFor(codeOf(1), EVENING),
    store.forgetScanId(codeOf(1), EVENING),
    store.waiting(),
    store.settle([]),
    store.noteUsed([scan(1, 'scan-1')]),
    store.markSent([scan(1, 'scan-1')]),
    store.conflicts(),
    store.closeConflict('scan-1'),
    store.clearList(),
  ]

  test('without IndexedDB every operation is rejected', async () => {
    vi.stubGlobal('indexedDB', undefined)
    for (const result of await Promise.allSettled(everyCall(idbStore()))) {
      expect(result).toMatchObject({ status: 'rejected', reason: expect.any(DoorStoreError) })
    }
  })

  test('on a page that is not secure it is the same, although it has IndexedDB', async () => {
    const list = dayList()
    await list
    const open = vi.fn()
    vi.stubGlobal('indexedDB', { open })
    vi.stubGlobal('crypto', { getRandomValues: crypto.getRandomValues.bind(crypto) })
    const store = idbStore()
    for (const call of [store.readList(), store.beginList(), store.waiting(), store.admit(scan(1, 'scan-1'))]) {
      await expect(call).rejects.toBeInstanceOf(DoorStoreError)
    }
    expect(open).not.toHaveBeenCalled()
  })

  test.each(['error', 'blocked', 'throws'])(
    'a database that does not open (%s) rejects, and is tried again',
    async (how) => {
      const open = vi.fn(() => {
        if (how === 'throws') throw new DOMException('Denied', 'SecurityError')
        const request: Record<string, unknown> = { error: new DOMException('No', 'UnknownError') }
        queueMicrotask(() => (request[`on${how}`] as () => void)())
        return request
      })
      vi.stubGlobal('indexedDB', { open })
      const store = idbStore()
      await expect(store.waiting()).rejects.toBeInstanceOf(DoorStoreError)
      await expect(store.waiting()).rejects.toBeInstanceOf(DoorStoreError)
      expect(open).toHaveBeenCalledTimes(2)
    },
  )
})

test('a database that never opens: the first operation waits 2 seconds, the next ones do not, and it is asked again', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'performance'] })
  const open = vi.fn(() => ({}))
  vi.stubGlobal('indexedDB', { open })
  const store = idbStore()
  const outcome = vi.fn()
  store.waiting().catch(outcome)
  await vi.advanceTimersByTimeAsync(OPEN_LIMIT_MS - 1)
  expect(outcome).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(1)
  expect(outcome).toHaveBeenCalledWith(expect.any(DoorStoreError))

  store.waiting().catch(outcome)
  await vi.advanceTimersByTimeAsync(0)
  expect(outcome).toHaveBeenCalledTimes(2)
  expect(open).toHaveBeenCalledTimes(1)

  await vi.advanceTimersByTimeAsync(REOPEN_AFTER_MS - OPEN_LIMIT_MS)
  store.waiting().catch(outcome)
  await vi.advanceTimersByTimeAsync(OPEN_LIMIT_MS)
  expect(open).toHaveBeenCalledTimes(2)
  expect(outcome).toHaveBeenCalledTimes(3)
})

test('memoryStore refuses to write in a read-only transaction, like IndexedDB', async () => {
  const phone = memoryStore()
  for (const write of ['put', 'delete'] as const) {
    await expect(phone.run('readonly', (tx) => tx[write]('state', 'turn', 1))).rejects.toBeInstanceOf(DoorStoreError)
  }
})

test('an admission whose transaction fails leaves nothing behind', async () => {
  const phone = memoryStore()
  await phone.saveList(await dayList(), 0, (await phone.beginList()).turn)
  await phone.scanIdFor(codeOf(1), EVENING, { known: 'scan-1' })
  let writes = 0
  // Marks the ticket and then fails, before the end of the transaction.
  const failing = createDoorStore(((mode, work) =>
    phone.run(mode, (tx) =>
      work({
        ...tx,
        put: async (table, key, value) => {
          await tx.put(table, key, value)
          if (table !== 'admissions') return
          writes++
          throw new Error('disk full')
        },
      }),
    )) satisfies RunTransaction)
  await expect(failing.admit(scan(1, 'scan-1'))).rejects.toBeInstanceOf(DoorStoreError)
  expect(writes).toBe(1)
  expect(await phone.waiting()).toEqual([])
  expect((await phone.readList(at('19:45')))!.tickets[0].status).toBe('Valid')
})

test('the browser empties the store while a list is on its way: later lists still get in', async () => {
  const before = memoryStore()
  for (let i = 0; i < 5; i++) await before.beginList()
  const { turn } = await before.beginList()
  const emptied = memoryStore()
  await emptied.saveList(await dayList(), 0, turn)
  const next = await dayList({ asOf: '2026-12-25T18:43:00Z' })
  await emptied.saveList(next, 0, (await emptied.beginList()).turn)
  expect((await emptied.readList(at('19:45')))!.asOf).toBe(next.asOf)
})

test('the code of a ticket is kept only while its admission waits', async () => {
  const phone = memoryStore()
  const everything = () =>
    phone.run('readonly', async (tx) => JSON.stringify(await Promise.all(DOOR_TABLES.map((table) => tx.getAll(table)))))
  await phone.saveList(await dayList(), 0, (await phone.beginList()).turn)
  await phone.scanIdFor(codeOf(1), EVENING, { known: 'scan-1' })
  await phone.noteUsed([scan(2, 'scan-2')])
  expect(await everything()).not.toContain('SL1.')
  const waiting: OfflineScan = scan(1, 'scan-1')
  await phone.admit(waiting)
  expect(await everything()).toContain(waiting.code)
  await phone.settle([
    {
      id: 'scan-1',
      result: 'Repeated',
      ticket: null,
      movieTitle: null,
      scannedAt: waiting.scannedAt,
      scannedBy: 'Sara',
      usedAt: null,
      usedBy: null,
    },
  ])
  expect(await phone.conflicts()).toHaveLength(1)
  expect(await everything()).not.toContain('SL1.')
})

test('newScanId does not need a secure page', () => {
  vi.stubGlobal('crypto', { getRandomValues: crypto.getRandomValues.bind(crypto) })
  expect(newScanId()).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/)
})
