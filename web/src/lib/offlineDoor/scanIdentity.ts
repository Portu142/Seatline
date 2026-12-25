import { newScanId, type DoorStore } from './store'
import type { OfflineScan } from './types'

/**
 * What this tab knows of its scans because the store failed when it had to be written. A reload, or a check of the same
 * ticket in another tab before the note is stored, does not have it. In that small gap a copy of a ticket whose
 * admission could not be noted would be taken for the same scan, and let in.
 */
interface Unstored {
  /** Ids already used for a check that has no verdict yet. */
  ids: Map<string, string>
  /** Scans that the server admitted: their ids are spent. */
  admissions: Map<string, OfflineScan>
}

const unstoredOf = new WeakMap<DoorStore, Unstored>()

function unstored(store: DoorStore): Unstored {
  let found = unstoredOf.get(store)
  if (!found) unstoredOf.set(store, (found = { ids: new Map(), admissions: new Map() }))
  return found
}

const keyOf = (code: string, screeningId: string) => `${screeningId} ${code}`

/** Tries again to store the admissions that could not be noted. */
export async function noteAdmissions(store: DoorStore): Promise<void> {
  const { admissions } = unstored(store)
  for (const [key, scan] of admissions) {
    try {
      await store.noteUsed(scan)
    } catch {
      return
    }
    if (admissions.get(key) === scan) admissions.delete(key)
  }
}

/** Keeps an admission of the server that could not be stored, for `noteAdmissions`. */
export function rememberAdmission(store: DoorStore, scan: OfflineScan): void {
  unstored(store).admissions.set(keyOf(scan.code, scan.screeningId), scan)
}

/** To be called with a verdict of the server: the next check of the code is another scan. */
export function endScan(store: DoorStore, code: string, screeningId: string): void {
  unstored(store).ids.delete(keyOf(code, screeningId))
}

/** The scan to check a code with, or who had already been let in with it. */
export type StartedScan =
  | {
      id: string
      /** Why the id is only in memory, or `null` if it is stored. */
      failure: unknown
      /** The admission of this code that the server gave and could not be noted, if there is one. */
      unnoted: OfflineScan | null
    }
  | { id: null; usedAt: string; usedBy: string }

/**
 * The one way to get the id of a scan, online and offline. The same id is given until there is a verdict, also when the
 * store failed in between, and never one that already let somebody in.
 */
export async function startScan(store: DoorStore, code: string, screeningId: string): Promise<StartedScan> {
  await noteAdmissions(store)
  const { ids, admissions } = unstored(store)
  const key = keyOf(code, screeningId)
  const unnoted = admissions.get(key) ?? null
  try {
    let scan = await store.scanIdFor(code, screeningId, ids.get(key))
    // The note that would have ended this id could not be stored.
    if (unnoted && scan.id === unnoted.id) scan = await store.scanIdFor(code, screeningId, newScanId())
    ids.delete(key)
    return scan.id === null ? scan : { id: scan.id, failure: null, unnoted }
  } catch (failure) {
    const id = ids.get(key) ?? newScanId()
    ids.set(key, id)
    return { id, failure, unnoted }
  }
}
