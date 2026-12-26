import type { DoorScreening, TicketVerdict } from '../door'

/** A screening of the day's list, which includes the cancelled ones. */
export interface ListedScreening extends DoorScreening {
  cancelled: boolean
}

/** A ticket of the day's list. Of its code it has only the hash (see `codeHash`), and nothing of the customer. */
export interface ListedTicket {
  codeHash: string
  screeningId: string
  seatId: string
  row: string
  number: number
  /** One of a cancelled screening can still say Valid while its refund is on the way. */
  status: 'Valid' | 'Used' | 'Cancelled'
  typeName: string
  requiresProof: boolean
  usedAt: string | null
  usedBy: string | null
  /** The scan that used it, if it had an id. */
  usedScanId: string | null
}

/** What the phone needs to check a day's tickets by itself. `asOf` is the server's time when it was read. */
export interface DoorTicketList {
  asOf: string
  /** The cinema's day, yyyy-MM-dd. */
  date: string
  screenings: ListedScreening[]
  tickets: ListedTicket[]
}

/** The list as the phone has it, with this phone's own admissions in it. */
export interface StoredList extends DoorTicketList {
  /** Milliseconds to add to this phone's clock to get the server's (see `serverNow`). */
  clockOffset: number
}

/** Somebody let in by this phone, in the shape the server receives. */
export interface OfflineScan {
  /** The id its online checks carried (see `DoorStore.scanIdFor`). */
  id: string
  screeningId: string
  code: string
  /** In the server's time. */
  scannedAt: string
  scannedById: string
  scannedByName: string
}

/** What the server made of a scan. Only a scan with a result is settled: an answer can have fewer than were sent. */
export interface OfflineScanResult {
  id: string
  result: 'Admitted' | 'Repeated' | 'Cancelled' | 'Rejected'
  ticket: { id: string; row: string; number: number } | null
  movieTitle: string | null
  scannedAt: string
  scannedBy: string
  /** The entry the ticket already had: always with Repeated, sometimes with Cancelled. */
  usedAt: string | null
  usedBy: string | null
}

/** An admission that the server could not simply record. The door shows it until somebody closes it. */
export interface DoorConflict extends Omit<OfflineScanResult, 'result'> {
  result: Exclude<OfflineScanResult['result'], 'Admitted'>
  screeningId: string
}

/** A code with the shape of a ticket that is not on the phone's list, which is of `listAt`. It admits nobody. */
export interface NotInListVerdict extends Omit<TicketVerdict, 'result' | 'reason'> {
  result: 'NotValid'
  reason: 'not_in_list'
  listAt: string
}

/**
 * This phone cannot keep the door's data (no IndexedDB, a page that is not secure, no space left...) or could not this
 * time. Nothing was stored.
 */
export class DoorStoreError extends Error {
  /** This page can never store anything, so nothing of the door waits in it either. */
  readonly unsupported: boolean

  constructor(message: string, cause?: unknown, unsupported = false) {
    super(message, { cause })
    this.unsupported = unsupported
    this.name = 'DoorStoreError'
  }
}

/** The phone's own answer for a code. */
export type LocalVerdict = TicketVerdict | NotInListVerdict
