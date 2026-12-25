import { idbStore } from './idbStore'
import { createDoorSession } from './session'

/**
 * The one session of the door on this page. It outlives the door page, because it remembers who this phone let in. Tests
 * put another one in its place.
 */
export const thisPhone = { session: createDoorSession(idbStore()) }
