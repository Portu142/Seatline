import type { User } from '../api'
import type { doorApi, TicketVerdict } from '../door'
import { decide, serverNow } from './decide'
import { newScanId, type AdmitResult, type DoorStore } from './store'
import type { LocalVerdict } from './types'

/** Without an answer in this time the phone decides. */
export const CHECK_LIMIT_MS = 4_000

/** A code read at the door of a screening by the signed-in person. */
export interface DoorCheck {
  code: string
  screeningId: string
  staff: Pick<User, 'id' | 'displayName'>
}

/** Ids for when the store does not work: the door still checks online, and repeats an unanswered check with its id. */
const unstoredIds = new Map<string, string>()
/** Ids whose scan ended with an admission that could not be stored, so the store may give them again. */
const spentIds = new Set<string>()

async function scanIdFor(store: DoorStore, code: string, screeningId: string): Promise<string> {
  const key = `${screeningId} ${code}`
  try {
    const id = await store.scanIdFor(code, screeningId)
    if (!spentIds.has(id)) return id
  } catch (error) {
    console.warn('The id of this scan is only in memory.', error)
  }
  const id = unstoredIds.get(key) ?? newScanId()
  unstoredIds.set(key, id)
  return id
}

function unlessUsed<T extends LocalVerdict>(verdict: T, result: AdmitResult): T | TicketVerdict {
  if (result.admitted) return verdict
  const { usedAt, usedBy } = result
  return { ...verdict, result: 'AlreadyUsed', reason: null, usedAt, usedBy, ticketType: null }
}

/**
 * Asks the server about a code, always with the id of the scan, and notes on the phone the admission it answers. The id
 * is stored before asking and is the same until there is a verdict, so repeating a check whose answer was lost admits
 * the same person again. It throws what the request threw: with `isNoAnswer`, `checkOffline` decides instead. `now` is
 * the server's time.
 */
export async function checkOnline(
  store: DoorStore,
  api: Pick<typeof doorApi, 'validate'>,
  { code: text, screeningId, staff }: DoorCheck,
  now: number,
): Promise<TicketVerdict> {
  const code = text.trim()
  const id = await scanIdFor(store, code, screeningId)
  const verdict = await api.validate(screeningId, code, id, AbortSignal.timeout(CHECK_LIMIT_MS))
  unstoredIds.delete(`${screeningId} ${code}`)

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
    return unlessUsed(verdict, await store.markUsed(scan))
  } catch (error) {
    // The server has the admission, so the person goes in. The id must not let in the next one with a copy.
    console.warn('An admission was not noted on this phone.', error)
    spentIds.add(id)
    return verdict
  }
}

/**
 * The phone's verdict for a code, `null` without a list for today. Valid means that the admission is stored and waits
 * to be sent. If the phone cannot read or store, it throws a `DoorStoreError` and nobody is let in. `now` is this
 * phone's clock.
 */
export async function checkOffline(
  store: DoorStore,
  { code, screeningId, staff }: DoorCheck,
  now: number = Date.now(),
): Promise<LocalVerdict | null> {
  const list = await store.readList(now)
  if (!list) return null
  const at = serverNow(list, now)
  const verdict = await decide(list, code, screeningId, at)
  if (verdict.result === 'NotValid') return verdict

  // The list may say it was used by this very scan, admitted by a check whose answer was lost.
  const id = await store.scanIdFor(code, screeningId)
  const own = await decide(list, code, screeningId, at, id)
  if (own.result !== 'Valid') return own
  const scannedAt = new Date(at).toISOString()
  return unlessUsed(
    own,
    await store.admit({
      id,
      screeningId,
      code,
      scannedAt,
      scannedById: staff.id,
      scannedByName: staff.displayName,
    }),
  )
}
