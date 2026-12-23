import { locale, t } from '../i18n'
import type { Order } from '../lib/purchase'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

interface OrderLinesProps {
  lines: Order['lines']
  discount: number | undefined
  couponCode: string | null | undefined
}

/**
 * One line per seat (type and list price) and, when a coupon took something off, the discount with its code: the
 * lines add up to the subtotal and subtotal − discount is the order's amount.
 */
export function OrderLines({ lines, discount, couponCode }: OrderLinesProps) {
  if (!lines || lines.length === 0) return null
  return (
    <ul className="mt-4 divide-y divide-rule border-y border-rule text-sm">
      {lines.map((line) => (
        <li key={line.seatId} className="flex items-baseline justify-between gap-3 py-2">
          <span className="min-w-0 break-words">
            <span className="font-medium">{t.screening.seatName(line.row, line.number)}</span>
            <span className="text-ink-soft"> · {line.ticketTypeName}</span>
          </span>
          <span className="shrink-0 tabular-nums">{euro.format(line.listPrice)}</span>
        </li>
      ))}
      {discount != null && discount > 0 && (
        <li className="flex items-baseline justify-between gap-3 py-2">
          <span className="text-ink-soft">
            {couponCode ? t.pricing.discountWithCode(couponCode) : t.pricing.discount}
          </span>
          <span className="shrink-0 tabular-nums">−{euro.format(discount)}</span>
        </li>
      )}
    </ul>
  )
}
