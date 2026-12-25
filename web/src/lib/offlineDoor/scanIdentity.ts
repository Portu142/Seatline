import { newScanId, type DoorStore } from './store'
import type { OfflineScan } from './types'

/**
 * What this tab knows of its scans, for when the store fails. A reload, or a check of the same ticket in another tab
 * before the note is stored, does not have it. In that small gap a copy of a ticket whose admission could not be noted
 * would be taken for the same scan, and let in.
 */
interface Remembered {
  /**
   * The last id given for a code and a screening, until there is a verdict. While the store works it is the one to say
   * which id it is; this one is for when it fails. `stored`: the store has had it, so if it no longer does the id has
   * ended, maybe in another tab.
   */
  ids: Map<string, { id: string; stored: boolean }>
  /** Scans that the server admitted and could not be noted: their ids are spent. */
  admissions: Map<string, OfflineScan>
}

const rememberedOf = new WeakMap<DoorStore, Remembered>()

function remembered(store: DoorStore): Remembered {
  let found = rememberedOf.get(store)
  if (!found) rememberedOf.set(store, (found = { ids: new Map(), admissions: new Map() }))
  return found
}

const keyOf = (code: string, screeningId: string) => `${screeningId} ${code}`

/** Tries again to store admissions that could not be noted: all of them, or that of one check. It never rejects. */
export async function noteAdmissions(store: DoorStore, only?: { code: string; screeningId: string }): Promise<void> {
  const { admissions } = remembered(store)
  const key = only && keyOf(only.code, only.screeningId)
  const scans = [...admissions].filter(([k]) => key === undefined || k === key)
  if (scans.length === 0) return
  try {
    await store.noteUsed(scans.map(([, scan]) => scan))
  } catch {
    return
  }
  for (const [k, scan] of scans) if (admissions.get(k) === scan) admissions.delete(k)
}

/** Keeps an admission of the server that could not be stored, for `noteAdmissions`. */
export function rememberAdmission(store: DoorStore, scan: OfflineScan): void {
  remembered(store).admissions.set(keyOf(scan.code, scan.screeningId), scan)
}

/** To be called just before asking the server with an id that could not be stored. */
export function rememberSent(store: DoorStore, code: string, screeningId: string, id: string): void {
  const { ids } = remembered(store)
  const key = keyOf(code, screeningId)
  if (ids.get(key)?.id !== id) ids.set(key, { id, stored: false })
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
      /** The admission of this code that the server gave and could not be noted, if there is one. */
      unnoted: OfflineScan | null
    }
  | { id: null; usedAt: string; usedBy: string }

/**
 * The one way to get the id of a scan, online (`sending`) and offline. The same id is given until there is a verdict, also
 * when the store failed in between, and never one that already let somebody in, as far as this tab can know.
 */
export async function startScan(
  store: DoorStore,
  code: string,
  screeningId: string,
  sending: boolean,
): Promise<StartedScan> {
  await noteAdmissions(store, { code, screeningId })
  const { ids, admissions } = remembered(store)
  const key = keyOf(code, screeningId)
  const unnoted = admissions.get(key) ?? null
  const last = ids.get(key)
  try {
    const known = last && !last.stored ? last.id : undefined
    const scan = await store.scanIdFor(code, screeningId, { sending, known, spent: unnoted?.id })
    if (scan.id === null) {
      ids.delete(key)
      return scan
    }
    ids.set(key, { id: scan.id, stored: true })
    return { id: scan.id, stored: true, failure: null, unnoted }
  } catch (failure) {
    return { id: last?.id ?? newScanId(), stored: last?.stored ?? false, failure, unnoted }
  }
}
