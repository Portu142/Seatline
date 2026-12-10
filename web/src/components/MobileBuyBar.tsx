import { useId, useState, type ReactNode } from 'react'
import { t } from '../i18n'
import { formatCountdown } from '../lib/countdown'
import type { SeatRef } from '../lib/purchase'

interface MobileBuyBarProps {
  seats: SeatRef[]
  /** Formatted total for the chosen seats. */
  total: string
  /** Seconds left on the live hold, when the chosen seats are exactly the held ones. */
  remaining: number | null
  /** Ticket types and coupon, shown in an expandable sheet; absent until the seats are held. */
  details?: ReactNode
  /** The main action, the same element the desktop panel shows. */
  action: ReactNode
}

/**
 * Phone purchase bar: pinned to the bottom of the viewport while the screening is on screen, resting above the
 * footer at the end of the page (sticky, so nothing is ever hidden behind it). Only with a seat chosen; from `lg` up
 * the sidebar HoldPanel takes over.
 */
export function MobileBuyBar({ seats, total, remaining, details, action }: MobileBuyBarProps) {
  const sheetId = useId()
  const [open, setOpen] = useState(false)
  if (seats.length === 0) return null
  const held = remaining !== null && remaining > 0
  const lastMinute = held && remaining <= 60
  return (
    <section
      aria-label={t.screening.summary}
      className="sticky bottom-0 z-10 -mx-4 mt-6 border-t border-rule bg-paper px-4 py-3 sm:-mx-6 sm:px-6 lg:hidden"
    >
      <div className="mb-2 flex items-center justify-between gap-4">
        <ul className="flex min-w-0 gap-1.5 overflow-x-auto">
          {seats.map((seat) => (
            <li
              key={seat.id}
              className="shrink-0 rounded-sm bg-ticket px-1.5 py-0.5 font-display text-lg text-on-ticket"
            >
              {t.screening.seatName(seat.row, seat.number)}
            </li>
          ))}
        </ul>
        <p className="flex shrink-0 items-baseline gap-3">
          {held && (
            <span
              role="timer"
              aria-label={t.screening.countdownLabel(formatCountdown(remaining))}
              className={`font-display text-lg ${lastMinute ? 'text-alert' : 'text-ink-soft'}`}
            >
              {formatCountdown(remaining)}
            </span>
          )}
          <span className="sr-only">{t.screening.total}</span>
          <span className="font-display text-2xl">{total}</span>
        </p>
      </div>
      {details && (
        <div className="mb-2">
          <button
            type="button"
            aria-expanded={open}
            aria-controls={sheetId}
            onClick={() => setOpen((value) => !value)}
            className="w-full py-1 text-left text-sm font-medium underline underline-offset-4"
          >
            {t.pricing.details}
          </button>
          {open && (
            <div id={sheetId} className="mt-2 max-h-[50vh] overflow-y-auto overscroll-contain pr-1">
              {details}
            </div>
          )}
        </div>
      )}
      {action}
    </section>
  )
}
