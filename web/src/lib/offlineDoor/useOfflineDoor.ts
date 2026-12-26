import { useEffect, useState, useSyncExternalStore } from 'react'
import type { SavedPage } from './savedPage'
import type { DoorSession, DoorState } from './session'
import { thisPhone } from './thisPhone'

/** The door's session, at work while the page is mounted, its state, and what is saved of the page itself. */
export function useOfflineDoor(): { session: DoorSession; state: DoorState; saved: SavedPage } {
  const [{ session, pageSaver }] = useState(() => ({ ...thisPhone }))
  useEffect(() => session.start(), [session])
  useEffect(() => pageSaver.start(), [pageSaver])
  return {
    session,
    state: useSyncExternalStore(session.subscribe, session.state),
    saved: useSyncExternalStore(pageSaver.subscribe, pageSaver.state),
  }
}
