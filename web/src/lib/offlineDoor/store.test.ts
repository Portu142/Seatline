import { afterEach, describe, expect, test, vi } from 'vitest'
import { createDoorStore, newScanId, type RunTransaction } from './store'
import { idbStore } from './idbStore'
import { memoryStore } from './memoryStore'
import { at, codeOf, dayList, EVENING, scan } from './testKit'
import { DoorStoreError, type OfflineScan } from './types'

afterEach(() => void vi.unstubAllGlobals())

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

test('an admission whose transaction fails leaves nothing behind', async () => {
  const phone = memoryStore()
  await phone.saveList(await dayList(), 0, await phone.beginList())
  let writes = 0
  // Marks the ticket and then fails, before the end of the transaction.
  const failing = createDoorStore(((mode, work) =>
    phone.run(mode, (tx) =>
      work({
        ...tx,
        delete: async () => {
          writes++
          throw new Error('disk full')
        },
      }),
    )) satisfies RunTransaction)
  await expect(failing.admit(scan(1, 'scan-1'))).rejects.toThrow('disk full')
  expect(writes).toBe(1)
  expect(await phone.waiting()).toEqual([])
  expect((await phone.readList(at('19:45')))!.tickets[0].status).toBe('Valid')
})

test('the browser empties the store while a list is on its way: later lists still get in', async () => {
  const before = memoryStore()
  for (let i = 0; i < 5; i++) await before.beginList()
  const turn = await before.beginList()
  const emptied = memoryStore()
  await emptied.saveList(await dayList(), 0, turn)
  const next = await dayList({ asOf: '2026-12-25T18:43:00Z' })
  await emptied.saveList(next, 0, await emptied.beginList())
  expect((await emptied.readList(at('19:45')))!.asOf).toBe(next.asOf)
})

test('the code of a ticket is kept only while its admission waits', async () => {
  const phone = memoryStore()
  const everything = () =>
    phone.run('readonly', async (tx) =>
      JSON.stringify([await tx.getAll('state'), await tx.getAll('admissions'), await tx.getAll('scanIds')]),
    )
  await phone.saveList(await dayList(), 0, await phone.beginList())
  await phone.scanIdFor(codeOf(1), EVENING)
  await phone.markUsed(scan(2, 'scan-2'))
  expect(await everything()).not.toContain('SL1.')
  const waiting: OfflineScan = scan(1, 'scan-1')
  await phone.admit(waiting)
  expect(await everything()).toContain(waiting.code)
  await phone.settle([{ id: 'scan-1' }])
  expect(await everything()).not.toContain('SL1.')
})

test('newScanId does not need a secure page', () => {
  vi.stubGlobal('crypto', { getRandomValues: crypto.getRandomValues.bind(crypto) })
  expect(newScanId()).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/)
})
