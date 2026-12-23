import { isPlan } from './planEditor'

/** Changes to a hall that nobody has saved; only what changed is there. */
export interface HallDraft {
  name?: string
  plan?: string[]
  /** The hall as it was when the changes started, to tell whether it has changed since. A new hall has none. */
  base?: { name: string; plan: string[] }
  /** It has just been taken here by Duplicate: nothing was lost, so nothing has to be said. */
  carried?: boolean
}

/** Drafts belong to one person and one address (path and search) of the editor. */
export const draftKey = (userId: string, address: string) => `seatline.hallDraft.${userId}:${address}`

function isBase(value: unknown): value is { name: string; plan: string[] } {
  if (typeof value !== 'object' || value === null) return false
  const { name, plan } = value as Record<string, unknown>
  return typeof name === 'string' && isPlan(plan)
}

/** The draft kept in this tab, or null. What is stored can be anything, so only the parts that are valid count. */
export function readDraft(key: string): HallDraft | null {
  try {
    const stored: unknown = JSON.parse(sessionStorage.getItem(key) ?? 'null')
    if (typeof stored !== 'object' || stored === null) return null
    const { name, plan, base, carried } = stored as Record<string, unknown>
    const draft: HallDraft = {
      ...(typeof name === 'string' ? { name } : {}),
      ...(isPlan(plan) ? { plan } : {}),
      ...(isBase(base) ? { base: { name: base.name, plan: base.plan } } : {}),
      ...(carried === true ? { carried } : {}),
    }
    return draft.name === undefined && draft.plan === undefined ? null : draft
  } catch {
    return null
  }
}

export function clearDraft(key: string) {
  try {
    sessionStorage.removeItem(key)
  } catch {
    // Storage is blocked: there is nothing to clear.
  }
}

/** Whether it could be kept. When it cannot, an older draft goes too: it must not come back as the latest one. */
export function writeDraft(key: string, draft: HallDraft): boolean {
  try {
    sessionStorage.setItem(key, JSON.stringify(draft))
    return true
  } catch {
    clearDraft(key)
    return false
  }
}
