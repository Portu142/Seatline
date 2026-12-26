import { describe, expect, test } from 'vitest'
import type { DoorStore } from './store'
import { at, codeOf, dayList, EVENING, iso, NIGHT, scan, screening, ticket } from './testKit'
import type { DoorTicketList, OfflineScan, OfflineScanResult } from './types'

const NOW = at('19:45')
const result = (id: string, more: Partial<OfflineScanResult> = {}): OfflineScanResult => ({
  id,
  result: 'Admitted',
  ticket: { id: 'seat-1', row: 'A', number: 1 },
  movieTitle: 'Film',
  scannedAt: iso('19:50'),
  scannedBy: 'Sara',
  usedAt: null,
  usedBy: null,
  ...more,
})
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
  const save = async (store: DoorStore, list: DoorTicketList, clockOffset = 0, now = NOW) =>
    store.saveList(list, clockOffset, (await store.beginList(now)).turn, now)
  /** A scan as the checks do it: its id is stored first. */
  const admit = async (store: DoorStore, by: OfflineScan) => {
    await store.scanIdFor(by.code, by.screeningId, { known: by.id })
    return store.admit(by)
  }
  const markUsed = async (store: DoorStore, by: OfflineScan) => {
    await store.scanIdFor(by.code, by.screeningId, { known: by.id })
    return store.markUsed(by)
  }

  const lateList = async () =>
    dayList({
      screenings: [
        screening(EVENING, '20:00', '22:00'),
        screening(NIGHT, '23:00', '23:50', { endsAt: iso('01:10', '2026-12-26') }),
      ],
    })

  describe(`${name}: the list`, () => {
    test('there is none until one is saved, and it survives a reload', async () => {
      const openTab = await openPhone()
      const store = openTab()
      expect(await store.readList(NOW)).toBeNull()
      const list = await dayList()
      await save(store, list, -3_600_000)
      expect(await openTab().readList(NOW)).toEqual({ ...list, clockOffset: -3_600_000 })
    })

    test('the one asked for earlier never replaces the later one, in whatever order they arrive', async () => {
      const store = (await openPhone())()
      const [early, late] = [(await store.beginList()).turn, (await store.beginList()).turn]
      expect(await store.saveList(await dayList({ asOf: iso('19:43') }), 0, late)).toBe(true)
      expect(await store.saveList(await dayList({ asOf: iso('19:44') }), 0, early)).toBe(false)
      expect((await store.readList(NOW))!.asOf).toBe(iso('19:43'))
      await save(store, await dayList({ asOf: iso('19:42') }))
      expect((await store.readList(NOW))!.asOf).toBe(iso('19:42'))
    })

    test('it stays after midnight until its last screening ends, by the clock of the server', async () => {
      const store = (await openPhone())()
      const hour = 3_600_000
      // This phone is an hour ahead.
      await save(store, await lateList(), -hour, at('19:45') + hour)
      const stillOn = at('01:09', '2026-12-26') + hour
      expect((await store.readList(stillOn))!.date).toBe('2026-12-25')
      expect((await store.beginList(stillOn)).date).toBe('2026-12-25')
      const over = at('01:10', '2026-12-26') + hour
      expect(await store.readList(over)).toBeNull()
      expect((await store.beginList(over)).date).toBeNull()
      // Only hidden: a clock that was wrong for a moment does not lose it.
      expect((await store.readList(stillOn))!.date).toBe('2026-12-25')
    })

    test('the first list is asked for without a day', async () => {
      const store = (await openPhone())()
      expect((await store.beginList(NOW)).date).toBeNull()
    })

    test('the one of a day without screenings lasts that day of the cinema', async () => {
      const store = (await openPhone())()
      await save(store, await dayList({ screenings: [], tickets: [] }))
      expect((await store.readList(at('23:59')))!.date).toBe('2026-12-25')
      expect(await store.readList(at('00:00', '2026-12-26'))).toBeNull()
    })

    test("another day's list does not replace one still in use, and does when that one is over", async () => {
      const store = (await openPhone())()
      await save(store, await lateList())
      await admit(store, scan(1, 'scan-1'))
      await markUsed(store, scan(2, 'scan-2'))
      const ended = await store.scanIdFor(codeOf(5), EVENING)
      const next = 'screening-next'
      const onNext = await store.scanIdFor(codeOf(9), next)
      const tomorrow = await dayList({
        date: '2026-12-26',
        screenings: [screening(next, '23:58', '23:59')],
        tickets: [await ticket(9, { screeningId: next })],
      })
      expect(await save(store, tomorrow, 0, at('00:30', '2026-12-26'))).toBe(false)
      expect((await store.readList(at('00:30', '2026-12-26')))!.date).toBe('2026-12-25')
      expect(await store.scanIdFor(codeOf(5), EVENING)).toEqual(ended)

      await save(store, tomorrow, 0, at('01:10', '2026-12-26'))
      const stored = (await store.readList(NOW))!
      expect(stored.date).toBe('2026-12-26')
      expect(stored.tickets).toEqual(tomorrow.tickets)
      expect(await idsWaiting(store)).toEqual(['scan-1'])
      // The checks of the day before are over. One made while this list was on its way is not.
      expect((await store.scanIdFor(codeOf(5), EVENING)).id === ended.id).toBe(false)
      expect(await store.scanIdFor(codeOf(9), next)).toEqual(onNext)
    })

    test('refusing it still corrects the clock, so a list hidden by a wrong one is back', async () => {
      const store = (await openPhone())()
      await save(store, await lateList())
      // At 00:30 somebody puts the clock of the phone two hours ahead.
      const phone = at('02:30', '2026-12-26')
      expect(await store.readList(phone)).toBeNull()
      await save(store, await dayList({ date: '2026-12-26' }), -7_200_000, phone)
      const stored = (await store.readList(phone))!
      expect([stored.date, stored.clockOffset]).toEqual(['2026-12-25', -7_200_000])
    })

    test('deleting it keeps what waits, and a list asked for before does not bring it back', async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      await admit(store, scan(1, 'scan-1'))
      await markUsed(store, scan(2, 'scan-2'))
      const { turn: onItsWay } = await store.beginList()
      await store.clearList()
      await store.saveList(await dayList(), 0, onItsWay)
      expect(await store.readList(NOW)).toBeNull()
      expect(await store.waiting()).toEqual([scan(1, 'scan-1')])

      await save(store, await dayList())
      expect((await ticketIn(store, 1)).status).toBe('Used')
      expect((await ticketIn(store, 2)).status).toBe('Valid')
    })
  })

  describe(`${name}: a list marked to be deleted`, () => {
    test('one that has taken its place stays, whoever comes late to delete it; the next mark is for it', async () => {
      const openTab = await openPhone()
      const store = openTab()
      await save(store, await dayList())
      const { turn } = await store.beginList()
      expect(await store.saveList(await dayList(), 0, turn, NOW, 'mark-1')).toBe(true)
      expect(await openTab().clearList('mark-1')).toBe(false)
      expect(await store.readList(NOW)).not.toBeNull()
      expect(await openTab().clearList('mark-2')).toBe(true)
      expect(await store.readList(NOW)).toBeNull()
    })

    test('without a mark it is always deleted', async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      expect(await store.clearList()).toBe(true)
      expect(await store.readList(NOW)).toBeNull()
    })
  })

  describe(`${name}: admissions`, () => {
    test('one marks the ticket, counts as inside and waits to be sent', async () => {
      const openTab = await openPhone()
      const store = openTab()
      await save(store, await dayList())
      expect(await admit(store, scan(1, 'scan-1'))).toEqual({ admitted: true })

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
      await save(store, await dayList())
      const first = scan(1, 'scan-1')
      await admit(store, first)
      expect(await admit(store, scan(1, 'scan-2', { scannedAt: iso('19:59') }))).toEqual(used(first))
      expect(await admit(store, first)).toEqual(used(first))
      expect(await store.waiting()).toEqual([first])
    })

    test('two tabs with the same ticket at once: one is let in', async () => {
      const openTab = await openPhone()
      const [one, two] = [openTab(), openTab()]
      await save(one, await dayList())
      await one.scanIdFor(codeOf(1), EVENING, { known: 'scan-1' })
      const results = await Promise.all([one.admit(scan(1, 'scan-1')), two.admit(scan(1, 'scan-1'))])
      expect(results.filter((r) => r.admitted)).toHaveLength(1)
      expect(await two.waiting()).toHaveLength(1)
    })

    test('one the list says another scan used is not let in; one it says this scan used is', async () => {
      const store = (await openPhone())()
      const entry = { status: 'Used', usedAt: iso('19:30'), usedBy: 'Leo', usedScanId: 'scan-1' } as const
      await save(store, await dayList({ tickets: [await ticket(1, entry)] }))
      expect(await admit(store, scan(1, 'scan-2'))).toEqual({ admitted: false, usedAt: iso('19:30'), usedBy: 'Leo' })
      expect(await store.waiting()).toEqual([])
      await store.forgetScanId(codeOf(1), EVENING)
      expect(await admit(store, scan(1, 'scan-1'))).toEqual({ admitted: true })
    })

    test('they wait in the order they were made, whatever the clock says', async () => {
      const store = (await openPhone())()
      await admit(store, scan(2, 'scan-b', { scannedAt: iso('19:55') }))
      await admit(store, scan(1, 'scan-a', { scannedAt: iso('19:51') }))
      await admit(store, scan(3, 'scan-c', { scannedAt: iso('19:53') }))
      expect(await idsWaiting(store)).toEqual(['scan-b', 'scan-a', 'scan-c'])
    })

    test('settling takes off only what has a result, and the ticket stays used', async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      for (const n of [1, 2, 3]) await admit(store, scan(n, `scan-${n}`))
      await store.settle([result('scan-3'), result('unknown'), result('scan-1')])
      expect(await idsWaiting(store)).toEqual(['scan-2'])
      await store.settle([])
      expect(await idsWaiting(store)).toEqual(['scan-2'])
      expect((await ticketIn(store, 1)).status).toBe('Used')
      expect(await admit(store, scan(1, 'scan-9'))).toEqual(used(scan(1, 'scan-1')))
    })
  })

  describe(`${name}: a new list and this phone's admissions`, () => {
    test('one that waits is never freed', async () => {
      const store = (await openPhone())()
      await admit(store, scan(1, 'scan-1'))
      for (let i = 0; i < 2; i++) await save(store, await dayList())
      expect((await ticketIn(store, 1)).status).toBe('Used')
      expect(await insideOf(store)).toBe(1)
    })

    test('one the server admitted is freed only by a list asked for after its answer, whatever the times say', async () => {
      const store = (await openPhone())()
      const { turn: before } = await store.beginList()
      expect(await markUsed(store, scan(1, 'scan-1', { scannedAt: iso('19:40') }))).toEqual({ admitted: true })
      expect(await store.waiting()).toEqual([])
      await store.saveList(await dayList({ asOf: iso('19:55') }), 0, before)
      expect((await ticketIn(store, 1)).usedScanId).toBe('scan-1')
      await save(store, await dayList({ asOf: iso('19:30') }))
      expect((await ticketIn(store, 1)).status).toBe('Valid')
      expect(await insideOf(store)).toBe(0)
    })

    test('one that was sent is freed only by a list asked for after its result', async () => {
      const store = (await openPhone())()
      await admit(store, scan(1, 'scan-1'))
      const { turn: before } = await store.beginList()
      await store.settle([result('scan-1')])
      await store.saveList(await dayList(), 0, before)
      expect((await ticketIn(store, 1)).status).toBe('Used')
      await save(store, await dayList())
      expect((await ticketIn(store, 1)).status).toBe('Valid')
    })

    test('a list that already has it is not counted twice, and what it says of the ticket stands', async () => {
      const store = (await openPhone())()
      await admit(store, scan(1, 'scan-1'))
      await admit(store, scan(2, 'scan-2'))
      const entry = await ticket(1, { status: 'Used', usedAt: iso('19:49'), usedBy: 'Leo', usedScanId: 'scan-1' })
      const cancelled = await ticket(2, { status: 'Cancelled' })
      const screenings = [screening(EVENING, '20:00', '22:00', { inside: 1 })]
      await save(store, await dayList({ screenings, tickets: [entry, cancelled] }))
      expect(await ticketIn(store, 1)).toEqual(entry)
      expect(await ticketIn(store, 2)).toEqual(cancelled)
      expect(await insideOf(store)).toBe(1)
    })
  })

  describe(`${name}: what the server admitted`, () => {
    test('two tabs asked with one scan id: only the first answer lets somebody in, also after a new list', async () => {
      const store = (await openPhone())()
      const first = scan(1, 'scan-1')
      expect(await markUsed(store, first)).toEqual({ admitted: true })
      expect(await store.markUsed(scan(1, 'scan-1', { scannedByName: 'Leo' }))).toEqual(used(first))
      const entry = { status: 'Used', usedAt: iso('19:51'), usedBy: 'Sara', usedScanId: 'scan-1' } as const
      await save(store, await dayList({ tickets: [await ticket(1, entry)] }))
      const late = { admitted: false, usedAt: iso('19:51'), usedBy: 'Sara' }
      expect(await store.markUsed(first)).toEqual(late)
      expect(await store.admit(first)).toEqual(late)
    })

    test('a scan whose id is another one now, or none, lets nobody in and leaves that id', async () => {
      const store = (await openPhone())()
      const nobody = { admitted: false, usedAt: null, usedBy: null }
      expect(await store.admit(scan(1, 'scan-1'))).toEqual(nobody)
      await store.scanIdFor(codeOf(1), EVENING, { known: 'scan-2' })
      expect(await store.markUsed(scan(1, 'scan-1'))).toEqual(nobody)
      expect(await store.admit(scan(1, 'scan-1'))).toEqual(nobody)
      expect(await store.waiting()).toEqual([])
      expect(await store.scanIdFor(codeOf(1), EVENING)).toEqual({ id: 'scan-2' })
    })

    test('it does not take off one that waits to be sent', async () => {
      const store = (await openPhone())()
      await admit(store, scan(1, 'scan-1'))
      expect(await store.markUsed(scan(1, 'scan-2'))).toEqual(used(scan(1, 'scan-1')))
      expect(await store.noteUsed([scan(1, 'scan-2')])).toEqual([used(scan(1, 'scan-1'))])
      expect(await store.waiting()).toEqual([scan(1, 'scan-1')])
    })

    test('a ticket admitted again by the server, with another scan, goes in', async () => {
      const store = (await openPhone())()
      await markUsed(store, scan(1, 'scan-1'))
      const { id } = await store.scanIdFor(codeOf(1), EVENING)
      expect(await store.markUsed(scan(1, id!))).toEqual({ admitted: true })
    })

    test('one noted late does not take the place of a later one', async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      await markUsed(store, scan(1, 'scan-2', { scannedAt: iso('20:10'), scannedByName: 'Leo' }))
      expect(await store.noteUsed([scan(1, 'scan-1', { scannedAt: iso('19:50') })])).toEqual([{ admitted: true }])
      expect(await ticketIn(store, 1)).toEqual({
        ...(await ticket(1)),
        status: 'Used',
        usedAt: iso('20:10'),
        usedBy: 'Leo',
        usedScanId: 'scan-2',
      })
      // But of an earlier one it does.
      await store.noteUsed([scan(1, 'scan-3', { scannedAt: iso('20:20') })])
      expect((await ticketIn(store, 1)).usedScanId).toBe('scan-3')
    })

    test('one noted twice counts from the first time', async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      await store.noteUsed([scan(1, 'scan-1')])
      const { turn } = await store.beginList()
      await store.noteUsed([scan(1, 'scan-1')])
      await store.saveList(await dayList(), 0, turn, at('19:50'))
      expect((await ticketIn(store, 1)).status).toBe('Valid')
    })

    test('one noted late is used whatever its id is now, and ends only its own id', async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      await store.scanIdFor(codeOf(1), EVENING, { known: 'scan-2' })
      expect(await store.noteUsed([scan(1, 'scan-1')])).toEqual([{ admitted: true }])
      expect((await ticketIn(store, 1)).usedScanId).toBe('scan-1')
      expect(await store.scanIdFor(codeOf(1), EVENING)).toEqual({ id: 'scan-2' })
      await store.noteUsed([scan(1, 'scan-2')])
      expect((await store.scanIdFor(codeOf(1), EVENING)).id === 'scan-2').toBe(false)
    })
  })

  describe(`${name}: scan ids`, () => {
    const idFor = async (store: DoorStore, n: number, screeningId = EVENING) =>
      (await store.scanIdFor(codeOf(n), screeningId)).id!

    test('the same for a code and a screening until it is forgotten, also after a reload', async () => {
      const openTab = await openPhone()
      const store = openTab()
      const id = await idFor(store, 1)
      expect(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(id)).toBe(true)
      expect(await openTab().scanIdFor(` ${codeOf(1)}\n`, EVENING)).toEqual({ id })
      const others = [await idFor(store, 1, NIGHT), await idFor(store, 2)]
      expect(new Set([id, ...others]).size).toBe(3)
      await store.forgetScanId(codeOf(1), EVENING)
      expect((await idFor(store, 1)) === id).toBe(false)
      expect(await idFor(store, 1, NIGHT)).toBe(others[0])
    })

    test('one that could not be stored is taken, but not over one that the server may know', async () => {
      const store = (await openPhone())()
      const withKnown = (n: number) => store.scanIdFor(codeOf(n), EVENING, { known: 'in-memory' })
      expect(await withKnown(1)).toEqual({ id: 'in-memory' })
      expect(await idFor(store, 1)).toBe('in-memory')
      // Stored by a check that never asked the server.
      await idFor(store, 2)
      expect(await withKnown(2)).toEqual({ id: 'in-memory' })
      const { id: sent } = await store.scanIdFor(codeOf(3), EVENING, { sending: true })
      expect(await withKnown(3)).toEqual({ id: sent })
      // Stored first and sent later.
      const later = await idFor(store, 4)
      await store.scanIdFor(codeOf(4), EVENING, { sending: true })
      expect(await withKnown(4)).toEqual({ id: later })
    })

    test('nor once this phone has let somebody in with the ticket', async () => {
      const store = (await openPhone())()
      await markUsed(store, scan(1, 'scan-1'))
      expect((await store.scanIdFor(codeOf(1), EVENING, { known: 'in-memory' })).id === 'in-memory').toBe(false)
    })

    test('one the server was asked with later on is marked, if it still is the one', async () => {
      const store = (await openPhone())()
      const id = await idFor(store, 1)
      await idFor(store, 2)
      const sent = (n: number, id: string) => ({ id, code: codeOf(n), screeningId: EVENING })
      await store.markSent([sent(1, id), sent(2, 'one before'), sent(3, 'unknown')])
      const withKnown = (n: number) => store.scanIdFor(codeOf(n), EVENING, { known: 'in-memory' })
      expect(await withKnown(1)).toEqual({ id })
      expect(await withKnown(2)).toEqual({ id: 'in-memory' })
      expect(await withKnown(3)).toEqual({ id: 'in-memory' })
    })

    test("those of the day before go with the new day's list, also when somebody signed out in between", async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      const id = await idFor(store, 1)
      await store.clearList()
      await save(store, await dayList({ date: '2026-12-26', screenings: [], tickets: [] }))
      expect((await idFor(store, 1)) === id).toBe(false)
    })

    test('two tabs asking at once get the same one', async () => {
      const openTab = await openPhone()
      const ids = await Promise.all([idFor(openTab(), 1), idFor(openTab(), 1)])
      expect(ids[0]).toBe(ids[1])
    })

    test('an admission ends it: the next scan of the ticket is another one', async () => {
      const store = (await openPhone())()
      const online = await idFor(store, 2)
      await store.markUsed(scan(2, online))
      expect((await idFor(store, 2)) === online).toBe(false)
    })

    test('none while an admission of that ticket and screening waits: it is already used', async () => {
      const store = (await openPhone())()
      const id = await idFor(store, 1)
      await store.admit(scan(1, id))
      const already = { id: null, usedAt: iso('19:50'), usedBy: 'Sara' }
      expect(await store.scanIdFor(codeOf(1), EVENING)).toEqual(already)
      expect(await store.scanIdFor(codeOf(1), EVENING, { known: 'in-memory' })).toEqual(already)
      expect((await store.scanIdFor(codeOf(1), NIGHT)).id === null).toBe(false)
      await store.settle([result(id)])
      const next = await idFor(store, 1)
      expect(next === id).toBe(false)
    })

    test('signing out does not end the ones without a verdict', async () => {
      const store = (await openPhone())()
      const id = await idFor(store, 1)
      await store.clearList()
      expect(await idFor(store, 1)).toBe(id)
    })
  })

  describe(`${name}: conflicts`, () => {
    const repeated = result('scan-1', { result: 'Repeated', usedAt: iso('19:48'), usedBy: 'Leo' })

    test('each is kept with its result, without the code, until somebody closes it', async () => {
      const openTab = await openPhone()
      const store = openTab()
      for (const n of [1, 2, 3]) await admit(store, scan(n, `scan-${n}`))
      const cancelled = result('scan-2', { result: 'Cancelled' })
      await store.settle([cancelled, repeated, result('scan-3')])
      const kept = [
        { ...repeated, screeningId: EVENING },
        { ...cancelled, screeningId: EVENING },
      ]
      expect(await openTab().conflicts()).toEqual(kept)
      await store.clearList()
      await store.closeConflict('scan-1')
      expect(await openTab().conflicts()).toEqual([kept[1]])
      await store.closeConflict('scan-2')
      expect(await store.conflicts()).toEqual([])
    })

    test('one that is closed does not come back with a repeated answer', async () => {
      const store = (await openPhone())()
      await admit(store, scan(1, 'scan-1'))
      await store.settle([repeated])
      await store.closeConflict('scan-1')
      await store.settle([repeated])
      expect(await store.conflicts()).toEqual([])
    })

    test('a rejected one, of no ticket for the server, says the seat and film of the list', async () => {
      const store = (await openPhone())()
      await save(store, await dayList())
      await admit(store, scan(2, 'scan-2'))
      await store.settle([result('scan-2', { result: 'Rejected', ticket: null, movieTitle: null })])
      const [conflict] = await store.conflicts()
      expect(conflict.ticket).toEqual({ id: 'seat-2', row: 'A', number: 2 })
      expect(conflict.movieTitle).toBe(`Film of ${EVENING}`)
    })
  })
}
