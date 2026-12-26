import { cinemaDate } from '../door'
import { codeHash } from './decide'
import type { DoorConflict, DoorTicketList, ListedTicket, OfflineScan, OfflineScanResult, StoredList } from './types'

/** Whether a ticket was still free for a scan, or else who had used it. */
export type AdmitResult = { admitted: true } | { admitted: false; usedAt: string | null; usedBy: string | null }

export interface ScanIdOptions {
  /** The server is about to be asked with the id, and from then on it may know it. */
  sending?: boolean
  /**
   * An id the server was asked with and that could not be stored. It is taken unless the store has one the server may
   * know, or this phone has let somebody in with the ticket since.
   */
  known?: string
}

/** The id to check a code with, or who was let in with that ticket when the admission still waits to be sent. */
export type ScanIdResult = { id: string } | { id: null; usedAt: string; usedBy: string }

/**
 * What the door keeps on the phone, shared by its tabs. Every operation is one transaction that is over when its
 * promise resolves; when it rejects (with a `DoorStoreError` of ./types), it stored nothing.
 */
export interface DoorStore {
  /**
   * The day's list with this phone's admissions in it: their tickets are used, and they count in the `inside` of their
   * screening when the server's list did not have them. `null` without a list, or when its last screening has
   * ended. `now` is this phone's clock, here and in the other operations.
   */
  readList(now?: number): Promise<StoredList | null>
  /**
   * To be called just before asking for the list. Gives the turn that `saveList` needs and the day to ask for: the one
   * of the list in use until its last screening ends, also after midnight, and `null`, the server's today, without one.
   */
  beginList(now?: number): Promise<{ turn: number; date: string | null }>
  /**
   * Stores the list asked for in `turn`, unless one of a later turn is stored or the list was deleted since. It frees
   * what this phone admitted before that turn, which it has if the server did. What waits to be sent is never freed.
   * A list of another day is refused while the stored one is in use, except for the clock; when it takes its place, the
   * ids of checks at screenings that it does not have are deleted. `mark` is the one that said, before asking for it, that
   * the list of then had to be deleted: this one takes its place. Returns whether it was stored.
   */
  saveList(
    list: DoorTicketList,
    clockOffset: number,
    turn: number,
    now?: number,
    mark?: string | null,
  ): Promise<boolean>
  /**
   * Lets somebody in without the server: marks the ticket used and queues the scan to be sent. Not if this phone had let
   * somebody in with it, the list says that another scan used it, or the id is no longer the one of `scanIdFor`.
   */
  admit(scan: OfflineScan): Promise<AdmitResult>
  /**
   * Notes that the server admitted a scan. It is not admitted if its id is no longer the one of `scanIdFor`, because
   * another tab asked with it at the same time and was first, or if somebody was let in with a scan that waits to be sent.
   */
  markUsed(scan: OfflineScan): Promise<AdmitResult>
  /**
   * Like `markUsed`, all in one transaction, for scans whose person is already in or whose id could not be stored: their
   * ids are not looked at. It does not take the place of a later admission of the ticket.
   */
  noteUsed(scans: OfflineScan[]): Promise<AdmitResult[]>
  /**
   * The id for checking a code at a screening. It is stored before it is given, and is the same until the scan ends:
   * with `admit`, `markUsed` or `forgetScanId`. There is none while an admission of the ticket to that screening waits
   * to be sent: the server would take it for unused, and then the admission for a repeat.
   */
  scanIdFor(code: string, screeningId: string, options?: ScanIdOptions): Promise<ScanIdResult>
  /** Notes that the server may know these ids, if they still are the stored ones. */
  markSent(scans: Pick<OfflineScan, 'id' | 'code' | 'screeningId'>[]): Promise<void>
  forgetScanId(code: string, screeningId: string): Promise<void>
  /** The admissions to send, in the order they were made. */
  waiting(): Promise<OfflineScan[]>
  /**
   * Stops sending the scans that have a result and deletes their codes. Any result but Admitted is kept as a conflict,
   * in the same transaction. The scans without a result keep waiting.
   */
  settle(results: OfflineScanResult[]): Promise<void>
  /** The conflicts nobody has closed yet, of any tab and any account, in the order of the admissions. */
  conflicts(): Promise<DoorConflict[]>
  /** Closes the conflict of a scan, by its id. */
  closeConflict(id: string): Promise<void>
  /**
   * Deletes the list, for signing out. What waits to be sent and the conflicts stay. With the `mark` that asked for it, a
   * list that has taken the place of the marked one is not deleted. Returns whether there is no list now.
   */
  clearList(mark?: string | null): Promise<boolean>
}

export const DOOR_TABLES = ['state', 'admissions', 'scanIds', 'conflicts'] as const
export type DoorTable = (typeof DOOR_TABLES)[number]

/** A transaction over the tables. Between its operations nothing else may be awaited: IndexedDB would close it. */
export interface DoorTransaction {
  get<T>(table: DoorTable, key: string): Promise<T | undefined>
  getAll<T>(table: DoorTable): Promise<T[]>
  getAllKeys(table: DoorTable): Promise<string[]>
  put(table: DoorTable, key: string, value: unknown): Promise<unknown>
  delete(table: DoorTable, key: string): Promise<unknown>
}

/** Runs `work` in one transaction and resolves once it is committed. If anything fails, nothing of it is stored. */
export type RunTransaction = <T>(
  mode: IDBTransactionMode,
  work: (transaction: DoorTransaction) => Promise<T>,
) => Promise<T>

/** Table `state`, key `list`: the server's list, untouched. */
interface ListRow {
  list: DoorTicketList
  clockOffset: number
}

/**
 * Table `admissions`, by code hash: somebody this phone let in. `code` is there only while the scan waits to be sent.
 * `turn` puts in order, whatever the clocks say, admissions, answers and requests for the list.
 */
interface AdmissionRow extends Omit<OfflineScan, 'code'> {
  codeHash: string
  code: string | null
  turn: number
}

/** Table `conflicts`, by scan id. */
interface ConflictRow {
  conflict: DoorConflict
  turn: number
}

/** Table `scanIds`, by code hash and screening. `sent`: the server may know the id, so no other can take its place. */
interface ScanIdRow {
  id: string
  sent: boolean
}

const scanKey = (hash: string, screeningId: string) => `${hash} ${screeningId}`

/**
 * Counts turns in table `state`: `turn` is the last one given and `listTurn` the one of the list stored or deleted. Its
 * other keys are `day`, the day of the last list stored, which stays when that is deleted, and `replaced`, the last mark
 * whose list was replaced.
 */
async function nextTurn(tx: DoorTransaction): Promise<number> {
  const turn = ((await tx.get<number>('state', 'turn')) ?? 0) + 1
  await tx.put('state', 'turn', turn)
  return turn
}

/** A random id for a scan. `crypto.randomUUID` is missing on pages that are not secure. */
export function newScanId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  bytes[6] = (bytes[6] & 0x0f) | 0x40
  bytes[8] = (bytes[8] & 0x3f) | 0x80
  const hex = Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('')
  return hex.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5')
}

/** Whether the last screening of the list has ended or, if it has none, its day. `now` is the server's time. */
function isOver({ list, clockOffset }: ListRow, phoneNow: number): boolean {
  const now = phoneNow + clockOffset
  return list.screenings.length > 0
    ? list.screenings.every((s) => Date.parse(s.endsAt) <= now)
    : cinemaDate(new Date(now)) > list.date
}

/** The server's list with this phone's admissions. What the server says of a ticket that is not free stands. */
function withAdmissions({ list, clockOffset }: ListRow, admissions: AdmissionRow[]): StoredList {
  const own = new Map(admissions.map((row) => [row.codeHash, row]))
  const added = new Map<string, number>()
  const tickets = list.tickets.map((ticket): ListedTicket => {
    const admission = own.get(ticket.codeHash)
    if (!admission || ticket.status !== 'Valid') return ticket
    added.set(ticket.screeningId, (added.get(ticket.screeningId) ?? 0) + 1)
    return {
      ...ticket,
      status: 'Used',
      usedAt: admission.scannedAt,
      usedBy: admission.scannedByName,
      usedScanId: admission.id,
    }
  })
  const screenings = list.screenings.map((s) => ({ ...s, inside: s.inside + (added.get(s.id) ?? 0) }))
  return { ...list, screenings, tickets, clockOffset }
}

const usedBy = (row: AdmissionRow): AdmitResult => ({
  admitted: false,
  usedAt: row.scannedAt,
  usedBy: row.scannedByName,
})

/** Who used a ticket, for a scan that comes late: this phone, or else what the list says. */
async function usedEntry(tx: DoorTransaction, hash: string): Promise<AdmitResult> {
  const own = await tx.get<AdmissionRow>('admissions', hash)
  if (own) return usedBy(own)
  const ticket = (await tx.get<ListRow>('state', 'list'))?.list.tickets.find((t) => t.codeHash === hash)
  return { admitted: false, usedAt: ticket?.usedAt ?? null, usedBy: ticket?.usedBy ?? null }
}

/** Ends the id of a scan if it still is the one stored for its code, and says so. */
async function consumeId(tx: DoorTransaction, hash: string, scan: OfflineScan): Promise<boolean> {
  const key = scanKey(hash, scan.screeningId)
  if ((await tx.get<ScanIdRow>('scanIds', key))?.id !== scan.id) return false
  await tx.delete('scanIds', key)
  return true
}

/** Marks the ticket of a scan that the server admitted, unless an admission with it waits to be sent. */
async function markInside(tx: DoorTransaction, hash: string, scan: OfflineScan): Promise<AdmitResult> {
  const own = await tx.get<AdmissionRow>('admissions', hash)
  if (own && own.code !== null) return usedBy(own)
  const admission: AdmissionRow = { ...scan, code: null, codeHash: hash, turn: await nextTurn(tx) }
  await tx.put('admissions', hash, admission)
  return { admitted: true }
}

/** The rules of the store, over whatever runs its transactions. */
export function createDoorStore(run: RunTransaction): DoorStore {
  return {
    readList: (now = Date.now()) =>
      run('readonly', async (tx) => {
        const row = await tx.get<ListRow>('state', 'list')
        return row && !isOver(row, now) ? withAdmissions(row, await tx.getAll('admissions')) : null
      }),

    beginList: (now = Date.now()) =>
      run('readwrite', async (tx) => {
        const row = await tx.get<ListRow>('state', 'list')
        return { turn: await nextTurn(tx), date: row && !isOver(row, now) ? row.list.date : null }
      }),

    saveList: (list, clockOffset, turn, now = Date.now(), mark = null) =>
      run('readwrite', async (tx) => {
        if (turn <= ((await tx.get<number>('state', 'listTurn')) ?? 0)) return false
        const stored = await tx.get<ListRow>('state', 'list')
        if (stored && stored.list.date !== list.date) {
          // By the newer difference between the clocks: the stored one may be why the wrong day was asked for.
          const corrected: ListRow = { ...stored, clockOffset }
          if (!isOver(corrected, now)) {
            await tx.put('state', 'list', corrected)
            return false
          }
        }
        const day = await tx.get<string>('state', 'day')
        if (day && day !== list.date) {
          const screenings = new Set(list.screenings.map((s) => s.id))
          for (const key of await tx.getAllKeys('scanIds')) {
            // One of a screening on the new list can be of a check that is waiting for its answer right now.
            if (!screenings.has(key.slice(key.indexOf(' ') + 1))) await tx.delete('scanIds', key)
          }
        }
        await tx.put('state', 'day', list.date)
        await tx.put('state', 'list', { list, clockOffset } satisfies ListRow)
        await tx.put('state', 'listTurn', turn)
        if (mark !== null) await tx.put('state', 'replaced', mark)
        // The browser may have emptied the store since the turn was given: the next ones still have to be later.
        if (turn > ((await tx.get<number>('state', 'turn')) ?? 0)) await tx.put('state', 'turn', turn)
        for (const row of await tx.getAll<AdmissionRow>('admissions')) {
          if (row.code === null && row.turn < turn) await tx.delete('admissions', row.codeHash)
        }
        return true
      }),

    async admit(scan) {
      const hash = await codeHash(scan.code)
      return run('readwrite', async (tx): Promise<AdmitResult> => {
        const own = await tx.get<AdmissionRow>('admissions', hash)
        if (own) return usedBy(own)
        const row = await tx.get<ListRow>('state', 'list')
        const ticket = row?.list.tickets.find((t) => t.codeHash === hash)
        if (ticket?.status === 'Used' && ticket.usedScanId !== scan.id) {
          return { admitted: false, usedAt: ticket.usedAt, usedBy: ticket.usedBy }
        }
        if (!(await consumeId(tx, hash, scan))) return usedEntry(tx, hash)
        const admission: AdmissionRow = { ...scan, code: scan.code.trim(), codeHash: hash, turn: await nextTurn(tx) }
        await tx.put('admissions', hash, admission)
        return { admitted: true }
      })
    },

    async markUsed(scan) {
      const hash = await codeHash(scan.code)
      return run('readwrite', async (tx) =>
        (await consumeId(tx, hash, scan)) ? markInside(tx, hash, scan) : usedEntry(tx, hash),
      )
    },

    async noteUsed(scans) {
      const hashed = await Promise.all(scans.map(async (scan) => ({ scan, hash: await codeHash(scan.code) })))
      return run('readwrite', async (tx) => {
        const results: AdmitResult[] = []
        for (const { scan, hash } of hashed) {
          await consumeId(tx, hash, scan)
          const own = await tx.get<AdmissionRow>('admissions', hash)
          // Both times are of this phone and by the server's clock. The same scan noted twice counts from the first time.
          const later =
            own?.code === null && (own.id === scan.id || Date.parse(own.scannedAt) > Date.parse(scan.scannedAt))
          results.push(later ? { admitted: true } : await markInside(tx, hash, scan))
        }
        return results
      })
    },

    async scanIdFor(code, screeningId, { sending = false, known } = {}) {
      const hash = await codeHash(code)
      const key = scanKey(hash, screeningId)
      return run('readwrite', async (tx): Promise<ScanIdResult> => {
        const own = await tx.get<AdmissionRow>('admissions', hash)
        if (own && own.code !== null && own.screeningId === screeningId) {
          return { id: null, usedAt: own.scannedAt, usedBy: own.scannedByName }
        }
        const stored = await tx.get<ScanIdRow>('scanIds', key)
        let next: ScanIdRow
        if (stored?.sent) next = stored
        else if (known && !own) next = { id: known, sent: true }
        else next = { id: stored?.id ?? newScanId(), sent: sending }
        if (next !== stored) await tx.put('scanIds', key, next)
        return { id: next.id }
      })
    },

    async markSent(scans) {
      const keyed = await Promise.all(
        scans.map(async ({ id, code, screeningId }) => ({ id, key: scanKey(await codeHash(code), screeningId) })),
      )
      await run('readwrite', async (tx) => {
        for (const { id, key } of keyed) {
          if ((await tx.get<ScanIdRow>('scanIds', key))?.id === id) await tx.put('scanIds', key, { id, sent: true })
        }
      })
    },

    async forgetScanId(code, screeningId) {
      const key = scanKey(await codeHash(code), screeningId)
      await run('readwrite', (tx) => tx.delete('scanIds', key))
    },

    waiting: () =>
      run('readonly', async (tx) =>
        (await tx.getAll<AdmissionRow>('admissions'))
          .sort((a, b) => a.turn - b.turn)
          .flatMap(({ id, screeningId, code, scannedAt, scannedById, scannedByName }) =>
            code === null ? [] : [{ id, screeningId, code, scannedAt, scannedById, scannedByName }],
          ),
      ),

    settle: (results) =>
      run('readwrite', async (tx) => {
        const resultOf = new Map(results.map((result) => [result.id, result]))
        const list = (await tx.get<ListRow>('state', 'list'))?.list
        const rows = await tx.getAll<AdmissionRow>('admissions')
        for (const row of rows.sort((a, b) => a.turn - b.turn)) {
          const answer = resultOf.get(row.id)
          if (row.code === null || !answer) continue
          const turn = await nextTurn(tx)
          // Still used on this phone until a list asked for after this answer says so itself.
          await tx.put('admissions', row.codeHash, { ...row, code: null, turn })
          const { result } = answer
          if (result === 'Admitted') continue
          // The server names no ticket when it does not know the code. The phone may still know which seat it was.
          const listed = list?.tickets.find((t) => t.codeHash === row.codeHash)
          const conflict: DoorConflict = {
            ...answer,
            result,
            screeningId: row.screeningId,
            ticket: answer.ticket ?? (listed ? { id: listed.seatId, row: listed.row, number: listed.number } : null),
            movieTitle: answer.movieTitle ?? list?.screenings.find((s) => s.id === row.screeningId)?.movieTitle ?? null,
          }
          await tx.put('conflicts', row.id, { conflict, turn } satisfies ConflictRow)
        }
      }),

    conflicts: () =>
      run('readonly', async (tx) =>
        (await tx.getAll<ConflictRow>('conflicts')).sort((a, b) => a.turn - b.turn).map((row) => row.conflict),
      ),

    closeConflict: async (id) => {
      await run('readwrite', (tx) => tx.delete('conflicts', id))
    },

    clearList: (mark = null) =>
      run('readwrite', async (tx) => {
        if (mark !== null && (await tx.get<string>('state', 'replaced')) === mark) return false
        await tx.delete('state', 'list')
        await tx.put('state', 'listTurn', await nextTurn(tx))
        for (const row of await tx.getAll<AdmissionRow>('admissions')) {
          if (row.code === null) await tx.delete('admissions', row.codeHash)
        }
        return true
      }),
  }
}
