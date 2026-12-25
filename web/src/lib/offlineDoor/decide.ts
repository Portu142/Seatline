import type { TicketVerdict } from '../door'
import { DoorStoreError, type DoorTicketList, type LocalVerdict, type StoredList } from './types'

/** What the API writes in a ticket's QR: version, ticket id and signature. Lower case only, like the original. */
const TICKET_CODE = /^SL1\.[0-9a-f]{32}\.[A-Za-z0-9_-]{43}$/

/**
 * The name of a code on the list: the lower-case hex SHA-256 of the trimmed code, its case kept. Browsers only hash on
 * secure pages; on any other this fails like a missing store, because the phone cannot decide without it.
 */
export async function codeHash(code: string): Promise<string> {
  const subtle = (globalThis.crypto as Partial<Crypto> | undefined)?.subtle
  if (!subtle) throw new DoorStoreError('This page cannot hash ticket codes: it is not a secure one.')
  const digest = await subtle.digest('SHA-256', new TextEncoder().encode(code.trim()))
  return Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, '0')).join('')
}

/** The server's time now, in milliseconds, by this phone's clock and the difference noted with the list. */
export function serverNow(list: Pick<StoredList, 'clockOffset'>, now: number = Date.now()): number {
  return now + list.clockOffset
}

const nothing = {
  ticket: null,
  usedAt: null,
  usedBy: null,
  otherScreening: null,
  opensAt: null,
  ticketType: null,
} satisfies Partial<TicketVerdict>

/**
 * The phone's verdict for a code, with the server's rules in the server's order: cancelled, other screening, already
 * used, door not open yet, valid. `now` is the server's time (see `serverNow`). `scanId` is the id of this scan: a ticket
 * used by it was admitted by a check whose answer was lost, so it is valid. It changes nothing: somebody is let in only
 * once `DoorStore.admit` has stored it.
 */
export async function decide(
  list: DoorTicketList,
  code: string,
  screeningId: string,
  now: number,
  scanId: string | null = null,
): Promise<LocalVerdict> {
  if (!TICKET_CODE.test(code.trim())) return { ...nothing, result: 'NotValid', reason: 'forged' }

  const hash = await codeHash(code)
  const listed = list.tickets.find((t) => t.codeHash === hash)
  const screening = list.screenings.find((s) => s.id === listed?.screeningId)
  if (!listed || !screening) return { ...nothing, result: 'NotValid', reason: 'not_in_list', listAt: list.asOf }

  const ticket = { id: listed.seatId, row: listed.row, number: listed.number }
  if (listed.status === 'Cancelled' || screening.cancelled) {
    return { ...nothing, result: 'NotValid', reason: 'cancelled', ticket }
  }
  if (listed.screeningId !== screeningId) {
    const { movieTitle, startsAt, hallName } = screening
    return {
      ...nothing,
      result: 'NotValid',
      reason: 'other_screening',
      ticket,
      otherScreening: { movieTitle, startsAt, hallName },
    }
  }
  const usedByThisScan = scanId !== null && listed.usedScanId === scanId
  if (listed.status === 'Used' && !usedByThisScan) {
    return { ...nothing, result: 'AlreadyUsed', reason: null, ticket, usedAt: listed.usedAt, usedBy: listed.usedBy }
  }
  if (listed.status === 'Valid' && now < Date.parse(screening.opensAt)) {
    return { ...nothing, result: 'NotValid', reason: 'not_open_yet', ticket, opensAt: screening.opensAt }
  }
  return {
    ...nothing,
    result: 'Valid',
    reason: null,
    ticket,
    ticketType: { name: listed.typeName, requiresProof: listed.requiresProof },
  }
}
