import { t } from '../i18n'
import type { Ticket } from '../lib/tickets'

interface TicketRowProps {
  ticket: Ticket
  onShowQr: (ticket: Ticket) => void
}

/** One seat of a ticket list: seat, status and, unless cancelled, the button that opens its QR. */
export function TicketRow({ ticket, onShowQr }: TicketRowProps) {
  const seat = t.tickets.seat(ticket.row, ticket.number)
  const cancelled = ticket.status === 'Cancelled'

  return (
    <li className="flex flex-wrap items-center justify-between gap-3 py-3">
      <div className="flex items-baseline gap-3">
        <span className={cancelled ? 'text-ink-soft line-through' : 'font-medium text-ink'}>{seat}</span>
        <span
          className={`rounded-sm px-2 py-0.5 text-xs font-semibold ${
            ticket.status === 'Valid' ? 'bg-stub text-[#1c2754]' : 'bg-rule text-ink-soft'
          }`}
        >
          {t.tickets.status[ticket.status]}
        </span>
      </div>
      {!cancelled && (
        <button
          type="button"
          className="btn-primary"
          aria-label={t.tickets.showQrFor(seat)}
          onClick={() => onShowQr(ticket)}
        >
          {t.tickets.showQr}
        </button>
      )}
    </li>
  )
}
