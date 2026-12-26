import { locale, t } from '../../i18n'
import { formatCinemaTime } from '../dates'
import { missingOffline } from './readiness'
import type { SavedPage } from './savedPage'
import type { DoorState } from './session'
import type { OfflineScan } from './types'

export interface Notice {
  /** `warn` is amber: the staff member works differently now. */
  tone: 'warn' | 'done' | 'plain'
  /** Read out when it changes, so it carries nothing that changes by itself, such as a count or the time of the list. */
  text: string
  note?: string
}

const names = new Intl.ListFormat(locale, { type: 'conjunction' })

/** "3 admissions to send", with everybody's names as soon as one is not of `staffId`. */
function waitingNote(waiting: OfflineScan[], staffId: string): string | undefined {
  if (waiting.length === 0) return undefined
  const others = waiting.some((scan) => scan.scannedById !== staffId)
  const people = others ? names.format(new Set(waiting.map((scan) => scan.scannedByName))) : null
  return t.door.offline.waiting(waiting.length, people)
}

/** What the door says of the connection. */
export function noticeOf(state: DoorState, staffId: string, saved: SavedPage): Notice {
  const { connected, storeFailed, list, waiting, prepared } = state
  const copy = t.door.offline
  // It is the server that decides then, and it does not know them.
  const unread = connected && storeFailed && state.unread > 0
  const note = unread ? copy.mayWait(state.unread) : waitingNote(waiting, staffId)
  const listNote = list ? copy.listOf(formatCinemaTime(list.asOf)) : undefined
  const both = [listNote, note].filter(Boolean).join(' ')
  if (!connected) {
    if (storeFailed) return { tone: 'warn', text: copy.withoutStore, note }
    return { tone: 'warn', text: list ? copy.withList : copy.withoutList, note: both }
  }
  if (storeFailed) return { tone: 'warn', text: copy.cannotSave, note }
  if (waiting.length > 0 && !state.answered) return { tone: 'plain', text: copy.looking, note }
  if (waiting.length > 0) return { tone: 'plain', text: state.unsent ? copy.unsent : copy.returning, note }
  if (state.allSent) return { tone: 'done', text: copy.allSent, note: listNote }
  const missing = missingOffline(state, saved)
  if (missing.length === 0) return { tone: 'done', text: copy.ready, note: listNote }
  if (!prepared || !saved.tried) return { tone: 'plain', text: copy.preparing }
  return { tone: 'plain', text: copy.notReady(names.format(missing.map((need) => copy.missing[need]))) }
}
