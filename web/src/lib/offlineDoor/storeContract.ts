import { describe, expect, test } from 'vitest'
import type { DoorStore } from './store'
import { at, codeOf, dayList, EVENING, iso, NIGHT, scan, screening, ticket } from './testKit'
import type { OfflineScan } from './types'

const NOW = at('19:45')
const used = (by: OfflineScan) => ({ admitted: false, usedAt: by.scannedAt, usedBy: by.scannedByName })

/**
 * What any store of the door does. `openPhone` gives a phone with nothing stored; each call to what it returns is
 * another tab of that phone (or the same one after a reload).
 */
export function storeContract(name: string, openPhone: () => Promise<() => DoorStore>): void {
  const ticketIn = async (store: DoorStore, n: number, now = NOW) =>
    (await store.readList(now))!.tickets.find((t) => t.number === n)!
  const insideOf = async (store: DoorStore, id = EVENING) =>
    (await store.readList(NOW))!.screenings.find((s) => s.id === id)!.inside
  const idsWaiting = async (store: DoorStore) => (await store.waiting()).map((s) => s.id)

  describe(`${name}: the list`, () => {
    test('there is none until one is saved, and it survives a reload', async () => {
      const openTab = await openPhone()
      const store = openTab()
      expect(await store.readList(NOW)).toBeNull()
      const list = await dayList()
      await store.saveList(list, -3_600_000, await store.beginList())
      expect(await openTab().readList(NOW)).toEqual({ ...list, clockOffset: -3_600_000 })
    })

    test('the one asked for earlier never replaces the later one, in whatever order they arrive', async () => {
      const store = (await openPhone())()
      const [early, late] = [await store.beginList(), await store.beginList()]
      await store.saveList(await dayList({ asOf: iso('19:43') }), 0, late)
      await store.saveList(await dayList({ asOf: iso('19:44') }), 0, early)
      expect((await store.readList(NOW))!.asOf).toBe(iso('19:43'))
      await store.saveList(await dayList({ asOf: iso('19:42') }), 0, await store.beginList())
      expect((await store.readList(NOW))!.asOf).toBe(iso('19:42'))
    })

    test('it stays after midnight until its last screening ends, by the clock of the server', async () => {
      const openTab = await openPhone()
      const store = openTab()
      const late = screening(NIGHT, '23:00', '23:50', { endsAt: iso('01:10', '2026-12-26') })
      const hour = 3_600_000
      // This phone is an hour ahead.
      const list = await dayList({ screenings: [screening(EVENING, '20:00', '22:00'), late] })
      await store.saveList(list, -hour, await store.beginList())
      await store.markUsed(scan(1, 'scan-1'))
      const openCheck = await store.scanIdFor(codeOf(2), EVENING)
      expect((await store.readList(at('00:30', '2026-12-26') + hour))!.date).toBe('2026-12-25')
      expect((await store.readList(at('01:09', '2026-12-26') + hour))!.date).toBe('2026-12-25')
      expect(await store.readList(at('01:10', '2026-12-26') + hour)).toBeNull()
      // Deleted, not only hidden, with everything that came with it.
      expect(await openTab().readList(NOW)).toBeNull()
      expect((await store.scanIdFor(codeOf(2), EVENING)) === openCheck).toBe(false)
    })

    test('the one of a day without screenings lasts that day of the cinema', async () => {
      const store = (await openPhone())()
      await store.saveList(await dayList({ screenings: [], tickets: [] }), 0, await store.beginList())
      expect((await store.readList(at('23:59')))!.date).toBe('2026-12-25')
      expect(await store.readList(at('00:00', '2026-12-26'))).toBeNull()
    })

    test("the next day's list replaces it and keeps what waits", async () => {
      const store = (await openPhone())()
      await store.saveList(await dayList(), 0, await store.beginList())
      await store.admit(scan(1, 'scan-1'))
      const tomorrow = await dayList({ date: '2026-12-26', tickets: [await ticket(9)] })
      await store.saveList(tomorrow, 0, await store.beginList())
      const stored = (await store.readList(NOW))!
      expect(stored.date).toBe('2026-12-26')
      expect(stored.tickets).toEqual(tomorrow.tickets)
      expect(await idsWaiting(store)).toEqual(['scan-1'])
    })

    test('deleting it keeps what waits, and a list asked for before does not bring it back', async () => {
      const store = (await openPhone())()
      await store.saveList(await dayList(), 0, await store.beginList())
      await store.admit(scan(1, 'scan-1'))
      await store.markUsed(scan(2, 'scan-2'))
      const onItsWay = await store.beginList()
      await store.clearList()
      await store.saveList(await dayList(), 0, onItsWay)
      expect(await store.readList(NOW)).toBeNull()
      expect(await store.waiting()).toEqual([scan(1, 'scan-1')])

      await store.saveList(await dayList(), 0, await store.beginList())
      expect((await ticketIn(store, 1)).status).toBe('Used')
      expect((await ticketIn(store, 2)).status).toBe('Valid')
    })
  })

  describe(`${name}: admissions`, () => {
    test('one marks the ticket, counts as inside and waits to be sent', async () => {
      const openTab = await openPhone()
      const store = openTab()
      await store.saveList(await dayList(), 0, await store.beginList())
      expect(await store.admit(scan(1, 'scan-1'))).toEqual({ admitted: true })

      const reloaded = openTab()
      expect(await ticketIn(reloaded, 1)).toEqual({
        ...(await ticket(1)),
        status: 'Used',
        usedAt: iso('19:50'),
        usedBy: 'Sara',
        usedScanId: 'scan-1',
      })
      expect(await insideOf(reloaded)).toBe(1)
      expect(await insideOf(reloaded, NIGHT)).toBe(0)
      expect(await reloaded.waiting()).toEqual([scan(1, 'scan-1')])
    })

    test('a ticket is let in once, whatever the scan', async () => {
      const store = (await openPhone())()
      await store.saveList(await dayList(), 0, await store.beginList())
      const first = scan(1, 'scan-1')
      await store.admit(first)
      expect(await store.admit(scan(1, 'scan-2', { scannedAt: iso('19:59') }))).toEqual(used(first))
      expect(await store.admit(first)).toEqual(used(first))
      expect(await store.waiting()).toEqual([first])
    })

    test('two tabs with the same ticket at once: one is let in', async () => {
      const openTab = await openPhone()
      const [one, two] = [openTab(), openTab()]
      await one.saveList(await dayList(), 0, await one.beginList())
      const results = await Promise.all([one.admit(scan(1, 'scan-1')), two.admit(scan(1, 'scan-1'))])
      expect(results.filter((r) => r.admitted)).toHaveLength(1)
      expect(await two.waiting()).toHaveLength(1)
    })

    test('one the list says another scan used is not let in; one it says this scan used is', async () => {
      const store = (await openPhone())()
      const entry = { status: 'Used', usedAt: iso('19:30'), usedBy: 'Leo', usedScanId: 'scan-1' } as const
      await store.saveList(await dayList({ tickets: [await ticket(1, entry)] }), 0, await store.beginList())
      expect(await store.admit(scan(1, 'scan-2'))).toEqual({ admitted: false, usedAt: iso('19:30'), usedBy: 'Leo' })
      expect(await store.waiting()).toEqual([])
      expect(await store.admit(scan(1, 'scan-1'))).toEqual({ admitted: true })
    })

    test('they wait in the order they were made, whatever the clock says', async () => {
      const store = (await openPhone())()
      await store.admit(scan(2, 'scan-b', { scannedAt: iso('19:55') }))
      await store.admit(scan(1, 'scan-a', { scannedAt: iso('19:51') }))
      await store.admit(scan(3, 'scan-c', { scannedAt: iso('19:53') }))
      expect(await idsWaiting(store)).toEqual(['scan-b', 'scan-a', 'scan-c'])
    })

    test('settling takes off only what has a result, and the ticket stays used', async () => {
      const store = (await openPhone())()
      await store.saveList(await dayList(), 0, await store.beginList())
      for (const n of [1, 2, 3]) await store.admit(scan(n, `scan-${n}`))
      await store.settle([{ id: 'scan-3' }, { id: 'unknown' }, { id: 'scan-1' }])
      expect(await idsWaiting(store)).toEqual(['scan-2'])
      await store.settle([])
      expect(await idsWaiting(store)).toEqual(['scan-2'])
      expect((await ticketIn(store, 1)).status).toBe('Used')
      expect(await store.admit(scan(1, 'scan-9'))).toEqual(used(scan(1, 'scan-1')))
    })
  })

  describe(`${name}: a new list and this phone's admissions`, () => {
    test('one that waits is never freed', async () => {
      const store = (await openPhone())()
      await store.admit(scan(1, 'scan-1'))
      for (let i = 0; i < 2; i++) await store.saveList(await dayList(), 0, await store.beginList())
      expect((await ticketIn(store, 1)).status).toBe('Used')
      expect(await insideOf(store)).toBe(1)
    })

    test('one the server admitted is freed only by a list asked for after its answer, whatever the times say', async () => {
      const store = (await openPhone())()
      const before = await store.beginList()
      expect(await store.markUsed(scan(1, 'scan-1', { scannedAt: iso('19:40') }))).toEqual({ admitted: true })
      expect(await store.waiting()).toEqual([])
      await store.saveList(await dayList({ asOf: iso('19:55') }), 0, before)
      expect((await ticketIn(store, 1)).usedScanId).toBe('scan-1')
      await store.saveList(await dayList({ asOf: iso('19:30') }), 0, await store.beginList())
      expect((await ticketIn(store, 1)).status).toBe('Valid')
      expect(await insideOf(store)).toBe(0)
    })

    test('one that was sent is freed only by a list asked for after its result', async () => {
      const store = (await openPhone())()
      await store.admit(scan(1, 'scan-1'))
      const before = await store.beginList()
      await store.settle([{ id: 'scan-1' }])
      await store.saveList(await dayList(), 0, before)
      expect((await ticketIn(store, 1)).status).toBe('Used')
      await store.saveList(await dayList(), 0, await store.beginList())
      expect((await ticketIn(store, 1)).status).toBe('Valid')
    })

    test('a list that already has it is not counted twice, and what it says of the ticket stands', async () => {
      const store = (await openPhone())()
      await store.admit(scan(1, 'scan-1'))
      await store.admit(scan(2, 'scan-2'))
      const entry = await ticket(1, { status: 'Used', usedAt: iso('19:49'), usedBy: 'Leo', usedScanId: 'scan-1' })
      const cancelled = await ticket(2, { status: 'Cancelled' })
      const screenings = [screening(EVENING, '20:00', '22:00', { inside: 1 })]
      await store.saveList(await dayList({ screenings, tickets: [entry, cancelled] }), 0, await store.beginList())
      expect(await ticketIn(store, 1)).toEqual(entry)
      expect(await ticketIn(store, 2)).toEqual(cancelled)
      expect(await insideOf(store)).toBe(1)
    })
  })

  describe(`${name}: what the server admitted`, () => {
    test('two tabs asked with one scan id: only the first answer lets somebody in', async () => {
      const store = (await openPhone())()
      expect(await store.markUsed(scan(1, 'scan-1'))).toEqual({ admitted: true })
      expect(await store.markUsed(scan(1, 'scan-1', { scannedByName: 'Leo' }))).toEqual(used(scan(1, 'scan-1')))
    })

    test('it does not take off one that waits to be sent', async () => {
      const store = (await openPhone())()
      await store.admit(scan(1, 'scan-1'))
      expect(await store.markUsed(scan(1, 'scan-2'))).toEqual(used(scan(1, 'scan-1')))
      expect(await store.waiting()).toEqual([scan(1, 'scan-1')])
    })

    test('a ticket admitted again by the server, with another scan, goes in', async () => {
      const store = (await openPhone())()
      await store.markUsed(scan(1, 'scan-1'))
      expect(await store.markUsed(scan(1, 'scan-2'))).toEqual({ admitted: true })
    })
  })

  describe(`${name}: scan ids`, () => {
    test('the same for a code and a screening until it is forgotten, also after a reload', async () => {
      const openTab = await openPhone()
      const store = openTab()
      const id = await store.scanIdFor(codeOf(1), EVENING)
      expect(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(id)).toBe(true)
      expect(await openTab().scanIdFor(` ${codeOf(1)}\n`, EVENING)).toBe(id)
      const others = [await store.scanIdFor(codeOf(1), NIGHT), await store.scanIdFor(codeOf(2), EVENING)]
      expect(new Set([id, ...others]).size).toBe(3)
      await store.forgetScanId(codeOf(1), EVENING)
      expect((await store.scanIdFor(codeOf(1), EVENING)) === id).toBe(false)
      expect(await store.scanIdFor(codeOf(1), NIGHT)).toBe(others[0])
    })

    test('two tabs asking at once get the same one', async () => {
      const openTab = await openPhone()
      const ids = await Promise.all([openTab().scanIdFor(codeOf(1), EVENING), openTab().scanIdFor(codeOf(1), EVENING)])
      expect(ids[0]).toBe(ids[1])
    })

    test('an admission ends it: the next scan of the ticket is another one', async () => {
      const store = (await openPhone())()
      const id = await store.scanIdFor(codeOf(1), EVENING)
      await store.admit(scan(1, id))
      expect((await store.scanIdFor(codeOf(1), EVENING)) === id).toBe(false)
      const online = await store.scanIdFor(codeOf(2), EVENING)
      await store.markUsed(scan(2, online))
      expect((await store.scanIdFor(codeOf(2), EVENING)) === online).toBe(false)
    })
  })
}
