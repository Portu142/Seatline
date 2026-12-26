// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { doorApi, doorKeys, type DoorScreening } from '../lib/door'
import { memoryStore } from '../lib/offlineDoor/memoryStore'
import { createDoorSession } from '../lib/offlineDoor/session'
import { savedPage } from '../lib/offlineDoor/testKit'
import { thisPhone } from '../lib/offlineDoor/thisPhone'
import { mountAdmin, setValue } from './admin/adminTestKit'
import { DoorPage } from './DoorPage'
import { person, signedIn } from './doorTestKit'

vi.mock('../components/QrScanner', () => ({ QrScanner: () => null }))
vi.mock('../lib/useOccupancyUpdates', () => ({ useOccupancyUpdates: () => {} }))

const DAY = '2026-12-04'
/** 4 December in Madrid (UTC+1). */
const at = (time: string) => new Date(`${DAY}T${time}:00+01:00`)

function screening(id: string, hallName: string, from: string, to: string): DoorScreening {
  const startsAt = at(from).toISOString()
  const opensAt = new Date(at(from).getTime() - 45 * 60_000).toISOString()
  return { id, movieTitle: id, startsAt, endsAt: at(to).toISOString(), opensAt, hallName, sold: 0, inside: 0 }
}
// The halls overlap: Hall 3 always starts an hour after Hall 2.
const early2 = screening('early2', 'Hall 2', '17:00', '19:00')
const early3 = screening('early3', 'Hall 3', '18:00', '20:00')
const late2 = screening('late2', 'Hall 2', '20:00', '22:00')
const late3 = screening('late3', 'Hall 3', '21:00', '23:00')

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] })
  // Only the choice of the screening is tested here: the phone has no list and none arrives.
  thisPhone.session = createDoorSession(memoryStore())
  thisPhone.pageSaver = savedPage()
  vi.spyOn(doorApi, 'tickets').mockReturnValue(new Promise(() => {}))
  vi.spyOn(doorApi, 'screenings').mockReturnValue(new Promise(() => {}))
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.useRealTimers()
  vi.restoreAllMocks()
})

function open(time: string, list: DoorScreening[]) {
  vi.setSystemTime(at(time))
  kit.client.setQueryData(doorKeys.screenings(DAY), list)
  kit.render(signedIn(person('Sara'), <DoorPage />))
}
const select = () => kit.container.querySelector('select')!
async function settle() {
  for (let i = 0; i < 3; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}
/** The page looks at the clock once a minute. */
function clock(time: string) {
  act(() => void vi.advanceTimersByTime(at(time).getTime() - Date.now()))
  return select().value
}

test('the automatic choice stays in the hall it started in and moves on only inside it', () => {
  open('16:30', [early2, early3, late2, late3])
  expect(select().value).toBe('early2')
  // Hall 3 opens its doors, and the latecomers of Hall 2 are still coming.
  expect(clock('17:15')).toBe('early2')
  expect(clock('18:30')).toBe('early2')
  expect(clock('19:15')).toBe('late2')
  expect(clock('20:15')).toBe('late2')
  // Hall 2 has nothing more: it stays on its last one, with Hall 3 still running.
  expect(clock('22:30')).toBe('late2')
})

test('with a single hall it moves on as it always did', () => {
  open('16:30', [early2, late2])
  expect(select().value).toBe('early2')
  expect(clock('18:59')).toBe('early2')
  expect(clock('19:00')).toBe('late2')
})

test('a choice made by hand stays, whatever the hall', () => {
  open('16:30', [early2, early3, late2, late3])
  setValue(select(), 'early3')
  expect(clock('17:30')).toBe('early3')
  expect(clock('20:30')).toBe('early3')
})

test('when the screening chosen by hand goes, the page stays at its hall', async () => {
  open('16:30', [early2, early3, late2, late3])
  setValue(select(), 'early3')
  kit.client.setQueryData(doorKeys.screenings(DAY), [early2, late2, late3])
  await settle()
  expect(select().value).toBe('late3')
})

test('a hall without screenings on the new day leaves the choice open again', async () => {
  const tomorrow = { ...early3, id: 'tomorrow' }
  vi.spyOn(doorApi, 'screenings').mockResolvedValue([tomorrow])
  open('23:59', [late2])
  expect(select().value).toBe('late2')
  act(() => void vi.advanceTimersByTime(60_000))
  await settle()
  expect(select().value).toBe('tomorrow')
})
