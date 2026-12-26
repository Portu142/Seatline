/** The name of the door's database. It is here so that asking whether there is one does not load the door. */
export const DOOR_DATABASE = 'seatline-door'

/** What the door keeps on this phone, loaded only when needed. `null` when it cannot be loaded. */
export const loadPhone = () => import('./thisPhone').then(({ thisPhone }) => thisPhone.session).catch(() => null)

/**
 * Deletes the list when the server refuses the session or the person no longer works at the door, as signing out does: nobody is signed in on this phone any more.
 * What waits to be sent and the conflicts stay. After a reload nobody knows whose session it was, so a browser that never
 * had the door is told by its databases, and loads nothing.
 */
export async function forgetRefused(): Promise<void> {
  if (typeof indexedDB === 'undefined') return
  // An older browser cannot list them.
  const databases = await indexedDB.databases?.().catch(() => null)
  if (databases && !databases.some(({ name }) => name === DOOR_DATABASE)) return
  await (await loadPhone())?.forgetList().catch(() => undefined)
}
