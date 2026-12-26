import { isListToForget, markListToForget } from './marks'

/** The name of the door's database. It is here so that asking whether there is one does not load the door. */
export const DOOR_DATABASE = 'seatline-door'

/** What the door keeps on this phone, loaded only when needed. `null` when it cannot be loaded. */
export const loadPhone = () => import('./thisPhone').then(({ thisPhone }) => thisPhone.session).catch(() => null)

/** Deletes the list of whoever signed out, if that is still to be done. What waits to be sent and the conflicts stay. */
export async function forgetMarkedList(): Promise<void> {
  if (!isListToForget()) return
  const session = await loadPhone()
  // Another tab can have done it while this loaded, and the list be of somebody who signed in since.
  if (isListToForget()) await session?.forgetList().catch(() => undefined)
}

/**
 * Deletes the list when somebody signs out. If the page closes first, the next one does it, unless there was no space to
 * note it.
 */
export async function forgetList(): Promise<void> {
  if (markListToForget()) return forgetMarkedList()
  await (await loadPhone())?.forgetList().catch(() => undefined)
}

/**
 * Deletes the list when the server refuses the session or the person no longer works at the door, as signing out does:
 * nobody is signed in on this phone any more. After a reload nobody knows whose session it was, so a browser that never
 * had the door is told by its databases, and loads nothing.
 */
export async function forgetRefused(): Promise<void> {
  if (typeof indexedDB === 'undefined') return
  // An older browser cannot list them.
  const databases = await indexedDB.databases?.().catch(() => null)
  if (databases && !databases.some(({ name }) => name === DOOR_DATABASE)) return
  await forgetList()
}
