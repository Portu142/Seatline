import type { User } from '../api'
import type { doorApi, TicketVerdict } from '../door'
import { timeLimit } from '../timeLimit'
import { decide, serverNow } from './decide'
import {
  endScan,
  forgetInside,
  insideWith,
  rememberInside,
  rememberSent,
  startScan,
  storePending,
} from './scanIdentity'
import type { AdmitResult, DoorStore } from './store'
import type { LocalVerdict, StoredList } from './types'

/** Without an answer in this time the phone decides. */
export const CHECK_LIMIT_MS = 4_000

/** A code read at the door of a screening by the signed-in person. */
export interface DoorCheck {
  code: string
  screeningId: string
  staff: Pick<User, 'id' | 'displayName'>
}

function unlessUsed<T extends LocalVerdict>(verdict: T, result: AdmitResult): T | TicketVerdict {
  if (result.admitted) return verdict
  const { usedAt, usedBy } = result
  return { ...verdict, result: 'AlreadyUsed', reason: null, usedAt, usedBy, ticketType: null }
}

type Entry = Pick<TicketVerdict, 'ticket' | 'usedAt' | 'usedBy'>

const alreadyUsed = ({ ticket, usedAt, usedBy }: Entry): TicketVerdict => ({
  result: 'AlreadyUsed',
  reason: null,
  ticket,
  usedAt,
  usedBy,
  otherScreening: null,
})

/** The entry of somebody this page let in with the code. */
function entryHere(store: DoorStore, code: string, screeningId: string): Entry | null {
  const inside = insideWith(store, code, screeningId)
  return inside && { ticket: inside.ticket, usedAt: inside.scan.scannedAt, usedBy: inside.scan.scannedByName }
}

/** Who checks the tickets: the phone with its list, or the server. */
export type Decider = 'phone' | 'server'

/**
 * Who decides now, to be asked before each check. The phone decides without a connection, and with one until its own
 * admissions are sent, whichever tab they are of. With a store that cannot be read, or has failed (`storeFailed`, see
 * `StoreHealth`), the phone could let nobody in, so the server decides although something may wait: `checkOnline` still
 * refuses the copies of whom this page let in. A read that fails is tried once more before that.
 */
export async function whoDecides(store: DoorStore, connected: boolean, storeFailed = false): Promise<Decider> {
  if (!connected) return 'phone'
  if (storeFailed) return 'server'
  try {
    const waiting = await store.waiting().catch(() => store.waiting())
    return waiting.length > 0 ? 'phone' : 'server'
  } catch {
    return 'server'
  }
}

/**
 * Asks the server about a code, always with the id of the scan, and notes on the phone the admission it answers. The id
 * is stored before asking and is the same until there is a verdict, so repeating a check whose answer was lost admits
 * the same person again. A ticket this page let in, or whose admission waits to be sent, is already used without asking.
 * It throws what the request threw: with `isNoAnswer`, `checkOffline` decides instead. `now` is the server's time.
 */
export async function checkOnline(
  store: DoorStore,
  api: Pick<typeof doorApi, 'validate'>,
  check: DoorCheck,
  now: number,
): Promise<TicketVerdict> {
  try {
    return await askServer(store, api, check, now)
  } finally {
    // Nobody at the door waits for this.
    void storePending(store)
  }
}

async function askServer(
  store: DoorStore,
  api: Pick<typeof doorApi, 'validate'>,
  { code: text, screeningId, staff }: DoorCheck,
  now: number,
): Promise<TicketVerdict> {
  const code = text.trim()
  const here = entryHere(store, code, screeningId)
  if (here) return alreadyUsed(here)
  const started = await startScan(store, code, screeningId, true)
  if (started.id === null) return alreadyUsed({ ticket: null, ...started })
  const { id, stored } = started
  if (started.failure) rememberSent(store, started, code, screeningId)
  const verdict = await api.validate(screeningId, code, id, timeLimit(CHECK_LIMIT_MS))
  endScan(store, code, screeningId)

  if (verdict.result !== 'Valid') {
    // Nothing was admitted with the id, so it does no harm if it stays.
    await store.forgetScanId(code, screeningId).catch(() => undefined)
    return verdict
  }
  // The same scan was asked twice at once, or the phone decided meanwhile.
  const first = entryHere(store, code, screeningId)
  if (first) return alreadyUsed(first)
  const scan = {
    id,
    screeningId,
    code,
    scannedAt: new Date(now).toISOString(),
    scannedById: staff.id,
    scannedByName: staff.displayName,
  }
  const inside = rememberInside(store, scan, verdict.ticket, 'noting')
  try {
    const result = stored ? await store.markUsed(scan) : (await store.noteUsed([scan]))[0]
    if (result.admitted) inside.state = 'noted'
    else forgetInside(store, inside)
    return unlessUsed(verdict, result)
  } catch (error) {
    // The server has the admission, so the person goes in. It is noted at the next operation.
    console.warn('An admission is not noted on this phone yet.', error)
    inside.state = 'unnoted'
    return verdict
  }
}

/**
 * The phone's verdict for a code, `null` without a list in use. Valid means that the admission is stored and waits to be
 * sent. If the phone cannot read or store, it throws a `DoorStoreError` and nobody is let in, unless this page knows that
 * the ticket is already used. `now` is this phone's clock.
 */
export async function checkOffline(
  store: DoorStore,
  check: DoorCheck,
  now: number = Date.now(),
): Promise<LocalVerdict | null> {
  try {
    return await decideHere(store, check, now)
  } finally {
    void storePending(store)
  }
}

async function decideHere(
  store: DoorStore,
  { code: text, screeningId, staff }: DoorCheck,
  now: number,
): Promise<LocalVerdict | null> {
  const code = text.trim()
  const here = entryHere(store, code, screeningId)
  let list: StoredList | null
  try {
    list = await store.readList(now)
  } catch (error) {
    if (here) return alreadyUsed(here)
    throw error
  }
  if (!list) return here && alreadyUsed(here)
  const at = serverNow(list, now)
  const verdict = await decide(list, code, screeningId, at)
  // The server let them in, and this list is from before their ticket was sold.
  if (here && verdict.reason === 'not_in_list') return alreadyUsed(here)
  if (verdict.result === 'NotValid') return verdict
  // One the store knows can be free again by a newer list of another tab.
  if (here && insideWith(store, code, screeningId)?.state !== 'noted') {
    return unlessUsed(verdict, { admitted: false, usedAt: here.usedAt, usedBy: here.usedBy })
  }

  const started = await startScan(store, code, screeningId, false)
  if (started.id === null) return unlessUsed(verdict, { admitted: false, ...started })
  const { id, failure } = started
  if (failure) throw failure

  // The list may say it was used by this very scan, admitted by a check whose answer was lost.
  const own = await decide(list, code, screeningId, at, id)
  if (own.result !== 'Valid') return own
  const scannedAt = new Date(at).toISOString()
  const scan = { id, screeningId, code, scannedAt, scannedById: staff.id, scannedByName: staff.displayName }
  const result = await store.admit(scan)
  endScan(store, code, screeningId)
  if (result.admitted) rememberInside(store, scan, own.ticket, 'waiting')
  return unlessUsed(own, result)
}
