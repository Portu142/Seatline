import { useRef, useState } from 'react'
import { t } from '../i18n'
import { formatCinemaTime, formatShortDate } from '../lib/dates'
import { cinemaDate } from '../lib/door'
import type { DoorConflict } from '../lib/offlineDoor/types'

interface Props {
  conflicts: DoorConflict[]
  /** Rejects when the phone could not note it, and then the conflict stays. */
  onClose: (scanId: string) => Promise<void>
}

/** "19:50", with the day when it was not today: conflicts stay until somebody closes them. */
function moment(iso: string): string {
  const instant = new Date(iso)
  const time = formatCinemaTime(iso)
  return cinemaDate(instant) === cinemaDate(new Date()) ? time : `${time} (${formatShortDate(iso)})`
}

/** Who let somebody in with the ticket and when, in order: once, or twice when the server has another entry. */
function entriesOf({ scannedAt, scannedBy, usedAt, usedBy }: DoorConflict): string {
  const entry = (at: string, by: string | null) => ({ at, time: moment(at), name: by && by !== '?' ? by : null })
  const scanned = entry(scannedAt, scannedBy)
  if (!usedAt) return t.door.conflicts.once(scanned)
  const [first, second] = [scanned, entry(usedAt, usedBy)].sort((a, b) => Date.parse(a.at) - Date.parse(b.at))
  return t.door.conflicts.twice(first, second)
}

/** The admissions made without a connection that the server could not simply record, until the staff close them. */
export function DoorConflicts({ conflicts, onClose }: Props) {
  const headingRef = useRef<HTMLHeadingElement>(null)
  const [failed, setFailed] = useState(false)

  const close = async (id: string) => {
    setFailed(false)
    try {
      await onClose(id)
      // The button that had the focus is gone. Without conflicts left the heading goes too, and there is nothing to read.
      headingRef.current?.focus()
    } catch {
      setFailed(true)
    }
  }

  return (
    <section aria-label={t.door.conflicts.label} hidden={conflicts.length === 0} className="mt-6">
      <div role="status">
        {conflicts.length > 0 && (
          <h2 ref={headingRef} tabIndex={-1} className="font-display text-2xl">
            {t.door.conflicts.heading(conflicts.length)}
          </h2>
        )}
      </div>
      {failed && (
        <p role="alert" className="mt-2 alert">
          {t.door.conflicts.closeFailed}
        </p>
      )}
      <ul className="mt-2 divide-y divide-rule border-y border-rule">
        {conflicts.map((conflict) => {
          const seat = conflict.ticket && t.door.seat(conflict.ticket.row, conflict.ticket.number)
          const what = [conflict.movieTitle, seat].filter(Boolean).join(' · ') || t.door.conflicts.unknownTicket
          return (
            <li key={conflict.id} className="flex items-center gap-3 py-3">
              <div className="min-w-0 flex-1 text-sm">
                <p className="text-base font-semibold">{t.door.conflicts.results[conflict.result]}</p>
                <p className="font-medium">{what}</p>
                <p className="text-ink-soft">{entriesOf(conflict)}</p>
                {conflict.result === 'Rejected' && <p className="text-ink-soft">{t.door.conflicts.rejected}</p>}
              </div>
              <button
                type="button"
                onClick={() => void close(conflict.id)}
                aria-label={t.door.conflicts.closeOne(what)}
                className="btn-secondary min-h-11 shrink-0"
              >
                {t.door.conflicts.close}
              </button>
            </li>
          )
        })}
      </ul>
    </section>
  )
}
