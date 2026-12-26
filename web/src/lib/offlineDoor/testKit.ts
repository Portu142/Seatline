import { codeHash } from './decide'
import type { PageSaver, SavedPage } from './savedPage'
import type { DoorTicketList, ListedScreening, ListedTicket, OfflineScan } from './types'

/** Test data for the offline door: two screenings of 25 December in the cinema's time (UTC+1), doors 45 minutes before. */
export const at = (time: string, day = '2026-12-25') => Date.parse(`${day}T${time}:00+01:00`)
export const iso = (time: string, day?: string) => new Date(at(time, day)).toISOString()

export const EVENING = 'screening-evening'
export const NIGHT = 'screening-night'

/** What the door knows once the page is saved on the phone. */
export const PAGE_SAVED: SavedPage = { page: true, reader: true, tried: true }
export const savedPage = (state = PAGE_SAVED): PageSaver => ({
  state: () => state,
  subscribe: () => () => {},
  start: () => () => {},
})

/** A code as the API writes them, told apart by its number. */
export const codeOf = (n: number) => `SL1.${n.toString(16).padStart(32, '0')}.${'aB3_-'.repeat(9).slice(0, 43)}`

export function screening(id: string, from: string, to: string, more: Partial<ListedScreening> = {}): ListedScreening {
  return {
    id,
    movieTitle: `Film of ${id}`,
    startsAt: iso(from),
    endsAt: iso(to),
    opensAt: new Date(at(from) - 45 * 60_000).toISOString(),
    hallName: 'Hall 1',
    sold: 3,
    inside: 0,
    cancelled: false,
    ...more,
  }
}

export async function ticket(n: number, more: Partial<ListedTicket> = {}): Promise<ListedTicket> {
  return {
    codeHash: await codeHash(codeOf(n)),
    screeningId: EVENING,
    seatId: `seat-${n}`,
    row: 'A',
    number: n,
    status: 'Valid',
    typeName: 'General',
    requiresProof: false,
    usedAt: null,
    usedBy: null,
    usedScanId: null,
    ...more,
  }
}

export async function dayList(more: Partial<DoorTicketList> = {}): Promise<DoorTicketList> {
  return {
    asOf: iso('19:42'),
    date: '2026-12-25',
    screenings: [screening(EVENING, '20:00', '22:00'), screening(NIGHT, '22:30', '23:50')],
    tickets: [await ticket(1), await ticket(2), await ticket(3, { screeningId: NIGHT })],
    ...more,
  }
}

export function scan(n: number, id: string, more: Partial<OfflineScan> = {}): OfflineScan {
  return {
    id,
    screeningId: EVENING,
    code: codeOf(n),
    scannedAt: iso('19:50'),
    scannedById: 'sara-id',
    scannedByName: 'Sara',
    ...more,
  }
}
