import type { TicketVerdict } from '../door'
import { codeHash } from './decide'
import { newScanId, type DoorStore } from './store'
import type { DoorTicketList, OfflineScan, OfflineScanResult } from './types'

/** The most admissions a page remembers: more than the tickets of a day. */
export const MAX_REMEMBERED = 5_000

/** Somebody this page let in. */
interface Inside {
  scan: OfflineScan
  ticket: TicketVerdict['ticket']
  /**
   * `waiting`: decided by the phone, and the server does not know yet. The others were admitted by the server, and the
   * store is being told (`noting`), could not be (`unnoted`) or knows (`noted`).
   */
  state: 'waiting' | 'noting' | 'unnoted' | 'noted'
}

/**
 * The last id given for a code and a screening, until there is a verdict. While the store works it is the one to say which
 * id it is; this one is for when it fails.
 */
interface LastId {
  scan: Pick<OfflineScan, 'id' | 'code' | 'screeningId'>
  /** The store has had it, so if it no longer does the id has ended, maybe in another tab. */
  stored: boolean
  /** The server was asked with it while the store could not note that. */
  unmarked: boolean
}

/** What this tab knows of its scans, for when the store fails. A reload, or another tab, does not have it. */
interface Remembered {
  ids: Map<string, LastId>
  inside: Map<string, Inside>
}

const rememberedOf = new WeakMap<DoorStore, Remembered>()

function remembered(store: DoorStore): Remembered {
  let found = rememberedOf.get(store)
  if (!found) rememberedOf.set(store, (found = { ids: new Map(), inside: new Map() }))
  return found
}

const keyOf = (code: string, screeningId: string) => `${screeningId} ${code}`

/** Tries again to store what could not be: admissions of the server and ids it was asked with. It never rejects. */
export async function storePending(store: DoorStore): Promise<void> {
  const { ids, inside } = remembered(store)
  const notes = [...inside.values()].filter((one) => one.state === 'unnoted')
  const marks = [...ids.values()].filter((last) => last.unmarked)
  try {
    if (notes.length > 0) await store.noteUsed(notes.map((one) => one.scan))
    for (const one of notes) one.state = 'noted'
    if (marks.length > 0) await store.markSent(marks.map((last) => last.scan))
    for (const last of marks) last.unmarked = false
  } catch {
    // The next operation tries again.
  }
}

/** Who this page let in with a code, whatever the store says. It only ever makes a ticket already used. */
export function insideWith(store: DoorStore, code: string, screeningId: string): Inside | null {
  return remembered(store).inside.get(keyOf(code, screeningId)) ?? null
}

/** Remembers an admission. Over the limit it forgets the oldest one, of those that the store and the server know if any. */
export function rememberInside(
  store: DoorStore,
  scan: OfflineScan,
  ticket: Inside['ticket'],
  state: Inside['state'],
): Inside {
  const { inside } = remembered(store)
  const one: Inside = { scan, ticket, state }
  if (inside.size >= MAX_REMEMBERED) {
    const entries = [...inside]
    const [oldest] = entries.find(([, { state }]) => state === 'noted') ?? entries[0]
    inside.delete(oldest)
  }
  inside.set(keyOf(scan.code, scan.screeningId), one)
  return one
}

function forgetWhere(store: DoorStore, over: (one: Inside) => boolean): void {
  const { inside } = remembered(store)
  for (const [key, one] of inside) if (over(one)) inside.delete(key)
}

export function forgetInside(store: DoorStore, one: Inside): void {
  forgetWhere(store, (other) => other === one)
}

/** To be called with the results of a sending, once they are stored. */
export function forgetSettled(store: DoorStore, results: OfflineScanResult[]): void {
  const settled = new Set(results.map((result) => result.id))
  forgetWhere(store, ({ scan, state }) => state === 'waiting' && settled.has(scan.id))
}

/**
 * To be called before asking for a list. What it returns, called once the list is stored, forgets the admissions that the
 * list makes unnecessary: those the server knew before it was asked for, those it no longer has as free, and those of
 * screenings of a day that is over.
 */
export function beforeList(store: DoorStore): (list: DoorTicketList) => Promise<void> {
  const known = new Set([...remembered(store).inside.values()].filter((one) => one.state === 'noted'))
  return async (list) => {
    const taken = new Set(list.tickets.filter((t) => t.status !== 'Valid').map((t) => t.codeHash))
    const screenings = new Set(list.screenings.map((s) => s.id))
    const over = new Set(known)
    try {
      // The list of a day is not stored while the one of the day before is in use.
      const inUse = (await store.readList())?.date === list.date
      for (const one of remembered(store).inside.values()) {
        if (one.state !== 'waiting') continue
        const ended = inUse && !screenings.has(one.scan.screeningId)
        if (ended || taken.has(await codeHash(one.scan.code))) over.add(one)
      }
    } catch {
      // They stay until the next list.
    }
    forgetWhere(store, (one) => over.has(one))
  }
}

/** To be called just before asking the server with an id that the store could not give. */
export function rememberSent(
  store: DoorStore,
  { id, stored }: { id: string; stored: boolean },
  code: string,
  screeningId: string,
): void {
  const last: LastId = { scan: { id, code, screeningId }, stored, unmarked: stored }
  remembered(store).ids.set(keyOf(code, screeningId), last)
}

/** To be called with a verdict of the server, or once the phone has decided: the next check of the code is another scan. */
export function endScan(store: DoorStore, code: string, screeningId: string): void {
  remembered(store).ids.delete(keyOf(code, screeningId))
}

/** The scan to check a code with, or who had already been let in with it. */
export type StartedScan =
  | {
      id: string
      /** Whether the store has, or has had, the id: then it also says if it has ended. */
      stored: boolean
      /** Why the store could not give the id now, or `null`. */
      failure: unknown
    }
  | { id: null; usedAt: string; usedBy: string }

/**
 * The one way to get the id of a scan, online (`sending`) and offline. The same id is given until there is a verdict, also
 * when the store failed in between.
 */
export async function startScan(
  store: DoorStore,
  code: string,
  screeningId: string,
  sending: boolean,
): Promise<StartedScan> {
  const { ids } = remembered(store)
  const key = keyOf(code, screeningId)
  const last = ids.get(key)
  try {
    const known = last && !last.stored ? last.scan.id : undefined
    const scan = await store.scanIdFor(code, screeningId, { sending, known })
    if (scan.id === null) {
      ids.delete(key)
      return scan
    }
    const unmarked = !sending && last?.scan.id === scan.id && last.unmarked
    ids.set(key, { scan: { id: scan.id, code, screeningId }, stored: true, unmarked })
    return { id: scan.id, stored: true, failure: null }
  } catch (failure) {
    return { id: last?.scan.id ?? newScanId(), stored: last?.stored ?? false, failure }
  }
}
