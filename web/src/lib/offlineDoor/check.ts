import type { User } from '../api'
import type { doorApi, TicketVerdict } from '../door'
import { timeLimit } from '../timeLimit'
import { decide, serverNow } from './decide'
import { endScan, noteAdmissions, rememberAdmission, rememberSent, startScan } from './scanIdentity'
import type { AdmitResult, DoorStore } from './store'
import type { LocalVerdict } from './types'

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

/**
 * Asks the server about a code, always with the id of the scan, and notes on the phone the admission it answers. The id
 * is stored before asking and is the same until there is a verdict, so repeating a check whose answer was lost admits
 * the same person again. A ticket this phone let in, whose admission waits to be sent, is already used without asking.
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
    // The admissions of other codes that could not be noted: nobody at the door waits for them.
    void noteAdmissions(store)
  }
}

async function askServer(
  store: DoorStore,
  api: Pick<typeof doorApi, 'validate'>,
  { code: text, screeningId, staff }: DoorCheck,
  now: number,
): Promise<TicketVerdict> {
  const code = text.trim()
  const started = await startScan(store, code, screeningId, true)
  if (started.id === null) {
    const { usedAt, usedBy } = started
    return { result: 'AlreadyUsed', reason: null, ticket: null, usedAt, usedBy, otherScreening: null }
  }
  const { id, stored } = started
  if (!stored) rememberSent(store, code, screeningId, id)
  const verdict = await api.validate(screeningId, code, id, timeLimit(CHECK_LIMIT_MS))
  endScan(store, code, screeningId)

  if (verdict.result !== 'Valid') {
    // Nothing was admitted with the id, so it does no harm if it stays.
    await store.forgetScanId(code, screeningId).catch(() => undefined)
    return verdict
  }
  const scan = {
    id,
    screeningId,
    code,
    scannedAt: new Date(now).toISOString(),
    scannedById: staff.id,
    scannedByName: staff.displayName,
  }
  try {
    const result = stored ? await store.markUsed(scan) : (await store.noteUsed([scan]))[0]
    return unlessUsed(verdict, result)
  } catch (error) {
    // The server has the admission, so the person goes in. It is noted at the next operation.
    console.warn('An admission is not noted on this phone yet.', error)
    rememberAdmission(store, scan)
    return verdict
  }
}

/**
 * The phone's verdict for a code, `null` without a list in use. Valid means that the admission is stored and waits to be
 * sent. If the phone cannot read or store, it throws a `DoorStoreError` and nobody is let in. `now` is this phone's
 * clock.
 */
export async function checkOffline(
  store: DoorStore,
  check: DoorCheck,
  now: number = Date.now(),
): Promise<LocalVerdict | null> {
  try {
    return await decideHere(store, check, now)
  } finally {
    void noteAdmissions(store)
  }
}

async function decideHere(
  store: DoorStore,
  { code: text, screeningId, staff }: DoorCheck,
  now: number,
): Promise<LocalVerdict | null> {
  const code = text.trim()
  const list = await store.readList(now)
  if (!list) return null
  const at = serverNow(list, now)
  const verdict = await decide(list, code, screeningId, at)
  if (verdict.result === 'NotValid') return verdict

  const started = await startScan(store, code, screeningId, false)
  if (started.id === null) return unlessUsed(verdict, { admitted: false, ...started })
  const { id, failure, unnoted } = started
  if (failure) throw failure
  if (unnoted) {
    return unlessUsed(verdict, { admitted: false, usedAt: unnoted.scannedAt, usedBy: unnoted.scannedByName })
  }

  // The list may say it was used by this very scan, admitted by a check whose answer was lost.
  const own = await decide(list, code, screeningId, at, id)
  if (own.result !== 'Valid') return own
  const scannedAt = new Date(at).toISOString()
  const scan = { id, screeningId, code, scannedAt, scannedById: staff.id, scannedByName: staff.displayName }
  const result = await store.admit(scan)
  endScan(store, code, screeningId)
  return unlessUsed(own, result)
}
