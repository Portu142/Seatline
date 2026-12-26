import type { SavedPage } from './savedPage'
import type { DoorState } from './session'

/** What has to be on the phone before it can work without a connection. */
export type OfflineNeed = 'storage' | 'list' | 'page' | 'reader'

/** What this phone still lacks to work without a connection, also after a reload; nothing means that it is ready. */
export function missingOffline(
  { storeFailed, list }: Pick<DoorState, 'storeFailed' | 'list'>,
  saved: Pick<SavedPage, 'page' | 'reader'>,
): OfflineNeed[] {
  const missing: OfflineNeed[] = []
  if (storeFailed) missing.push('storage')
  if (!list) missing.push('list')
  if (!saved.page) missing.push('page')
  if (!saved.reader) missing.push('reader')
  return missing
}
