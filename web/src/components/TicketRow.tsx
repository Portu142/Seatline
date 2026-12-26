import { Link } from 'react-router'
import { locale, t } from '../i18n'
import { displayStatus, type Ticket } from '../lib/tickets'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

interface TicketRowProps {
  ticket: Ticket
  /** The instant the status is judged at. */
  now: Date
  onShowQr: (ticket: Ticket) => void
  /** False on the purchase's own page, where the link would point back at itself. */
  showPurchaseLink?: boolean
}

/** One seat of a ticket list: seat, status, type and price and, unless cancelled, the button that opens its QR. */
export function TicketRow({ ticket, now, onShowQr, showPurchaseLink = true }: TicketRowProps) {
  const seat = t.tickets.seat(ticket.row, ticket.number)
  const cancelled = ticket.status === 'Cancelled'
  const status = displayStatus(ticket, now)

  return (
    <li className="flex flex-col gap-3 py-3 sm:flex-row sm:items-center sm:justify-between">
      <div className="flex min-w-0 flex-wrap items-baseline gap-x-3 gap-y-1">
        <span className={cancelled ? 'text-ink-soft line-through' : 'font-medium text-ink'}>{seat}</span>
        <span
          className={`rounded-sm px-2 py-0.5 text-xs font-semibold ${
            status === 'Valid' ? 'bg-stub text-[#1c2754]' : 'bg-rule text-ink'
          }`}
        >
          {t.tickets.status[status]}
        </span>
        {ticket.ticketTypeName && (
          <span className="text-sm text-ink-soft">
            {ticket.ticketTypeName}
            {ticket.price != null && ` · ${euro.format(ticket.price)}`}
          </span>
        )}
      </div>
      <div className="flex shrink-0 flex-wrap items-center gap-2 sm:justify-end">
        {showPurchaseLink && (
          <Link to={`/orders/${ticket.orderId}`} className="btn-secondary">
            {t.tickets.viewPurchase}
          </Link>
        )}
        {!cancelled && (
          <button
            type="button"
            className={`${status === 'Valid' ? 'btn-primary' : 'btn-secondary'}`}
            aria-label={t.tickets.showQrFor(seat)}
            onClick={() => onShowQr(ticket)}
          >
            {t.tickets.showQr}
          </button>
        )}
      </div>
    </li>
  )
}
