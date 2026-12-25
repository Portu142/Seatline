import { useEffect, useRef, useState, type RefObject } from 'react'
import { t } from '../i18n'
import { formatCinemaTime, formatShortDate } from '../lib/dates'
import { cinemaDate } from '../lib/door'
import type { DoorConflict } from '../lib/offlineDoor/types'

interface Props {
  /** Where the notice at the top of the page leads. */
  headingRef: RefObject<HTMLHeadingElement | null>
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
export function DoorConflicts({ headingRef, conflicts, onClose }: Props) {
  const rootRef = useRef<HTMLDivElement>(null)
  const closing = useRef<{ id: string; index: number } | null>(null)
  const [failedId, setFailedId] = useState<string | null>(null)

  const close = async (id: string, index: number) => {
    setFailedId(null)
    closing.current = { id, index }
    try {
      await onClose(id)
    } catch {
      closing.current = null
      setFailedId(id)
    }
  }

  // The button that had the focus is gone with its conflict. The one that takes its place gets it, or the last one.
  useEffect(() => {
    if (!closing.current || conflicts.some(({ id }) => id === closing.current?.id)) return
    const buttons = rootRef.current?.querySelectorAll<HTMLElement>('li button')
    const next = buttons?.[Math.min(closing.current.index, buttons.length - 1)]
    closing.current = null
    ;(next ?? rootRef.current)?.focus({ preventScroll: true })
    next?.scrollIntoView?.({ block: 'nearest' })
  }, [conflicts])

  const heading = conflicts.length > 0 ? t.door.conflicts.heading(conflicts.length) : ''
  return (
    <div ref={rootRef} tabIndex={-1} className="outline-none">
      {/* Always in the page: what appears together with its region is not read out. */}
      <p role="status" className="sr-only">
        {heading}
      </p>
      <section aria-label={t.door.conflicts.label} hidden={conflicts.length === 0} className="mt-6">
        <h2 ref={headingRef} tabIndex={-1} className="scroll-mt-4 font-display text-2xl">
          {heading}
        </h2>
        <ul className="mt-2 divide-y divide-rule border-y border-rule">
          {conflicts.map((conflict, index) => {
            const seat = conflict.ticket && t.door.seat(conflict.ticket.row, conflict.ticket.number)
            const what = [conflict.movieTitle, seat].filter(Boolean).join(' · ') || t.door.conflicts.unknownTicket
            return (
              <li key={conflict.id} className="py-3">
                <div className="flex items-center gap-3">
                  <div className="min-w-0 flex-1 text-sm">
                    <p className="text-base font-semibold">{t.door.conflicts.results[conflict.result]}</p>
                    <p className="font-medium">{what}</p>
                    <p className="text-ink-soft">{entriesOf(conflict)}</p>
                    {conflict.result === 'Rejected' && <p className="text-ink-soft">{t.door.conflicts.rejected}</p>}
                  </div>
                  <button
                    type="button"
                    onClick={() => void close(conflict.id, index)}
                    aria-label={t.door.conflicts.closeOne(what)}
                    className="btn-secondary min-h-11 shrink-0"
                  >
                    {t.door.conflicts.close}
                  </button>
                </div>
                {failedId === conflict.id && (
                  <p role="alert" className="mt-2 alert">
                    {t.door.conflicts.closeFailed}
                  </p>
                )}
              </li>
            )
          })}
        </ul>
      </section>
    </div>
  )
}
