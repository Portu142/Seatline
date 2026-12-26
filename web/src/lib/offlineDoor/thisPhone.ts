import { idbStore } from './idbStore'
import { createPageSaver } from './savedPage'
import { createDoorSession } from './session'

/**
 * The one session of the door on this page, and what keeps the page itself on the phone. They outlive the door page:
 * the session remembers who this phone let in. Tests put others in their place.
 */
export const thisPhone = { session: createDoorSession(idbStore()), pageSaver: createPageSaver() }
