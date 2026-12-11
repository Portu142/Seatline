import { locale, t } from '../i18n'
import { formatShortDate, formatTime } from '../lib/dates'
import type { OrderRefund } from '../lib/purchase'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

const seatOrder = (a: OrderRefund['seats'][number], b: OrderRefund['seats'][number]) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

/** The money that went back to the customer, one row per refund: when, which seats, how much, and why. */
export function RefundList({ refunds }: { refunds: OrderRefund[] }) {
  if (refunds.length === 0) return null
  return (
    <section className="mt-10" aria-labelledby="order-refunds-heading">
      <h2 id="order-refunds-heading" className="font-display text-3xl">
        {t.order.refunds.heading}
      </h2>
      <ul className="mt-3 divide-y divide-rule border-y border-rule text-sm">
        {refunds.map((refund) => {
          const seats = [...refund.seats]
            .sort(seatOrder)
            .map((seat) => t.screening.seatName(seat.row, seat.number))
            .join(', ')
          const date = `${formatShortDate(refund.createdAt)}, ${formatTime(refund.createdAt)}`
          // A reason key with no copy (a backfilled "unknown") leaves the reason out rather than dangling a separator.
          const reason = (t.order.refunds.reasons as Partial<Record<string, string>>)[refund.reason]
          return (
            <li key={refund.id} className="py-2">
              <p className="font-medium">{t.order.refunds.row(date, seats || null, euro.format(refund.amount))}</p>
              <p className="text-ink-soft">
                {refund.status === 'Pending' ? t.order.refunds.pending : t.order.refunds.done}
                {reason && ` · ${reason}`}
              </p>
            </li>
          )
        })}
      </ul>
    </section>
  )
}
