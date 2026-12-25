import { cinemaDate } from '../door'
import { codeHash } from './decide'
import type { DoorTicketList, ListedTicket, OfflineScan, OfflineScanResult, StoredList } from './types'

/** Whether a ticket was still free for a scan, or else who had used it. */
export type AdmitResult = { admitted: true } | { admitted: false; usedAt: string | null; usedBy: string | null }

/**
 * What the door keeps on the phone, shared by its tabs. Every operation is one transaction that is over when its
 * promise resolves; when it rejects (with a `DoorStoreError` of ./types), it stored nothing.
 */
export interface DoorStore {
  /**
   * The day's list with this phone's admissions in it: their tickets are used, and they count in the `inside` of their
   * screening when the server's list did not have them. `null` without a list. One whose last screening has ended is
   * deleted. `now` is this phone's clock.
   */
  readList(now?: number): Promise<StoredList | null>
  /** To be called just before asking for the list: gives the turn that `saveList` needs. */
  beginList(): Promise<number>
  /**
   * Stores the list asked for in `turn`, unless one of a later turn is stored or the list was deleted since. It frees
   * what this phone admitted before that turn, which it has if the server did. What waits to be sent is never freed.
   */
  saveList(list: DoorTicketList, clockOffset: number, turn: number): Promise<void>
  /**
   * Lets somebody in without the server: marks the ticket used and queues the scan to be sent. Not if this phone had let
   * somebody in with it, or the list says that another scan used it.
   */
  admit(scan: OfflineScan): Promise<AdmitResult>
  /**
   * Notes that the server admitted a scan. It is not admitted if this phone had already let somebody in with that very
   * scan (another tab asked at the same time) or with one that waits to be sent.
   */
  markUsed(scan: OfflineScan): Promise<AdmitResult>
  /**
   * The id for checking a code at a screening. It is stored before it is given, and is the same until the scan ends:
   * with `admit`, `markUsed` or `forgetScanId`.
   */
  scanIdFor(code: string, screeningId: string): Promise<string>
  forgetScanId(code: string, screeningId: string): Promise<void>
  /** The admissions to send, in the order they were made. */
  waiting(): Promise<OfflineScan[]>
  /** Stops sending the scans that have a result, whichever it is, and deletes their codes. The others keep waiting. */
  settle(results: Pick<OfflineScanResult, 'id'>[]): Promise<void>
  /** Deletes the list, for signing out. What waits to be sent stays. */
  clearList(): Promise<void>
}

export const DOOR_TABLES = ['state', 'admissions', 'scanIds'] as const
export type DoorTable = (typeof DOOR_TABLES)[number]

/** A transaction over the tables. Between its operations nothing else may be awaited: IndexedDB would close it. */
export interface DoorTransaction {
  get<T>(table: DoorTable, key: string): Promise<T | undefined>
  getAll<T>(table: DoorTable): Promise<T[]>
  put(table: DoorTable, key: string, value: unknown): Promise<unknown>
  delete(table: DoorTable, key: string): Promise<unknown>
  clear(table: DoorTable): Promise<unknown>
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

/** Counts turns in table `state`: `turn` is the last one given, `listTurn` the one of the list stored or deleted. */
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

async function deleteList(tx: DoorTransaction): Promise<void> {
  await tx.delete('state', 'list')
  await tx.put('state', 'listTurn', await nextTurn(tx))
  for (const row of await tx.getAll<AdmissionRow>('admissions')) {
    if (row.code === null) await tx.delete('admissions', row.codeHash)
  }
}

const usedBy = (row: AdmissionRow): AdmitResult => ({
  admitted: false,
  usedAt: row.scannedAt,
  usedBy: row.scannedByName,
})

const scanKey = (hash: string, screeningId: string) => `${hash} ${screeningId}`

/** The rules of the store, over whatever runs its transactions. */
export function createDoorStore(run: RunTransaction): DoorStore {
  return {
    async readList(now = Date.now()) {
      const stored = await run('readonly', async (tx) => {
        const row = await tx.get<ListRow>('state', 'list')
        return row && { over: isOver(row, now), list: withAdmissions(row, await tx.getAll('admissions')) }
      })
      if (!stored?.over) return stored?.list ?? null
      await run('readwrite', async (tx) => {
        const row = await tx.get<ListRow>('state', 'list')
        if (!row || !isOver(row, now)) return
        await deleteList(tx)
        await tx.clear('scanIds')
      })
      return null
    },

    beginList: () => run('readwrite', nextTurn),

    saveList: (list, clockOffset, turn) =>
      run('readwrite', async (tx) => {
        if (turn <= ((await tx.get<number>('state', 'listTurn')) ?? 0)) return
        await tx.put('state', 'list', { list, clockOffset } satisfies ListRow)
        await tx.put('state', 'listTurn', turn)
        // The browser may have emptied the store since the turn was given: the next ones still have to be later.
        if (turn > ((await tx.get<number>('state', 'turn')) ?? 0)) await tx.put('state', 'turn', turn)
        for (const row of await tx.getAll<AdmissionRow>('admissions')) {
          if (row.code === null && row.turn < turn) await tx.delete('admissions', row.codeHash)
        }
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
        const admission: AdmissionRow = { ...scan, code: scan.code.trim(), codeHash: hash, turn: await nextTurn(tx) }
        await tx.put('admissions', hash, admission)
        await tx.delete('scanIds', scanKey(hash, scan.screeningId))
        return { admitted: true }
      })
    },

    async markUsed(scan) {
      const hash = await codeHash(scan.code)
      return run('readwrite', async (tx): Promise<AdmitResult> => {
        const own = await tx.get<AdmissionRow>('admissions', hash)
        await tx.delete('scanIds', scanKey(hash, scan.screeningId))
        if (own && (own.code !== null || own.id === scan.id)) return usedBy(own)
        const admission: AdmissionRow = { ...scan, code: null, codeHash: hash, turn: await nextTurn(tx) }
        await tx.put('admissions', hash, admission)
        return { admitted: true }
      })
    },

    async scanIdFor(code, screeningId) {
      const key = scanKey(await codeHash(code), screeningId)
      return run('readwrite', async (tx) => {
        const known = await tx.get<string>('scanIds', key)
        if (known) return known
        const id = newScanId()
        await tx.put('scanIds', key, id)
        return id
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
        const settled = new Set(results.map((result) => result.id))
        for (const row of await tx.getAll<AdmissionRow>('admissions')) {
          if (row.code === null || !settled.has(row.id)) continue
          // Still used on this phone until a list asked for after this answer says so itself.
          await tx.put('admissions', row.codeHash, { ...row, code: null, turn: await nextTurn(tx) })
        }
      }),

    clearList: () => run('readwrite', deleteList),
  }
}
