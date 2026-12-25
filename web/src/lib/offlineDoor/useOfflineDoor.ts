import { useEffect, useState, useSyncExternalStore } from 'react'
import type { DoorSession, DoorState } from './session'
import { thisPhone } from './thisPhone'

/** The door's session, at work while the page is mounted, and its state. */
export function useOfflineDoor(): { session: DoorSession; state: DoorState } {
  const [session] = useState(() => thisPhone.session)
  useEffect(() => session.start(), [session])
  return { session, state: useSyncExternalStore(session.subscribe, session.state) }
}
