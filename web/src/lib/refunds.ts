import type { TicketStatus } from './tickets'

const cents = (amount: number) => Math.round(amount * 100)

/** Sums in whole cents so 1.1 + 2.2 is 3.3. */
export function refundedTotal(refunds: { amount: number }[] | undefined): number {
  return (refunds ?? []).reduce((sum, refund) => sum + cents(refund.amount), 0) / 100
}

/**
 * What cancelling the selected seats refunds: each Valid seat's price, except for the cancel that leaves no seat
 * outside a refund (every other seat already cancelled, none used), which gets the order's remainder so the refunds
 * add up to exactly what was paid.
 */
export function refundPreview(
  order: { amount: number; refunded: number; tickets: { id: string; status: TicketStatus; price: number }[] },
  selected: ReadonlySet<string>,
): number {
  const picked = order.tickets.filter((ticket) => ticket.status === 'Valid' && selected.has(ticket.id))
  if (picked.length === 0) return 0
  const closes = order.tickets.every((ticket) => ticket.status === 'Cancelled' || picked.includes(ticket))
  if (closes) return (cents(order.amount) - cents(order.refunded)) / 100
  return picked.reduce((sum, ticket) => sum + cents(ticket.price), 0) / 100
}
