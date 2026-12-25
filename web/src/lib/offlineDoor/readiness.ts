import type { DoorState } from './session'

/** What has to be on the phone before it can work without a connection. */
export type OfflineNeed = 'storage' | 'list'

/**
 * What this phone still lacks to work without a connection; nothing means that it is ready. The saved page and its
 * reader belong here too, once something saves them.
 */
export function missingOffline({ storeFailed, list }: Pick<DoorState, 'storeFailed' | 'list'>): OfflineNeed[] {
  const missing: OfflineNeed[] = []
  if (storeFailed) missing.push('storage')
  if (!list) missing.push('list')
  return missing
}
