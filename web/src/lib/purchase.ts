import type { Language } from '../i18n'
import { ApiError, apiFetch } from './api'
import type { SeatTypeChoice } from './pricing'
import type { TicketStatus } from './tickets'

export type SeatState = 'available' | 'held' | 'sold'

export interface SeatMapSeat {
  id: string
  row: string
  number: number
  line: number
  column: number
  kind: string
  state: SeatState
  heldByMe: boolean
}

export interface SeatMap {
  screeningId: string
  auditoriumId: string
  lines: number
  columns: number
  seats: SeatMapSeat[]
}

export interface SeatRef {
  id: string
  row: string
  number: number
}

export interface Hold {
  holdId: string
  screeningId: string
  seats: SeatRef[]
  expiresAt: string
  /** The server's clock when it created the hold; lets the countdown ignore a wrong device clock. */
  serverNow: string
}

export interface MyHold {
  holdId: string
  seats: SeatRef[]
  expiresAt: string
  pendingOrderId: string | null
  pendingPaymentUrl: string | null
}

export type OrderStatus = 'Pending' | 'Paid' | 'Expired' | 'Refunding' | 'Refunded'

export type RefundReason =
  | 'seats_taken'
  | 'screening_cancelled'
  | 'screening_started'
  | 'duplicate_payment'
  | 'email_undeliverable'
  | 'customer_cancelled'
  | 'box_office_cancelled'

export interface OrderTicket {
  id: string
  seatId: string
  row: string
  number: number
  status: TicketStatus
  /** Paid after the coupon's share: what cancelling this seat refunds. */
  price: number
}

export interface OrderRefund {
  id: string
  createdAt: string
  amount: number
  status: 'Pending' | 'Refunded'
  /** "unknown" for an old refund the migration backfilled without a reason: it has no copy. */
  reason: RefundReason | 'unknown'
  /** Empty for a refund made at payment time (no seat of the order was cancelled). */
  seats: { row: string; number: number }[]
}

export interface Order {
  id: string
  status: OrderStatus
  amount: number
  currency: string
  /** `hallName` is as stored (`hallName()` gives the one to show); absent from an older API. */
  screening: { id: string; movieTitle: string; startsAt: string; endsAt: string; hallName?: string }
  seats: SeatRef[]
  refundReason: RefundReason | null
  /** The last instant the customer can cancel; null when a cancel could not succeed now. Absent from an older API. */
  cancellableUntil?: string | null
  /** Taken off by the coupon; absent from an older API. */
  discount?: number
  couponCode?: string | null
  /** One line per seat in seat order, with the type name in the request language; null on orders from before ticket types. */
  lines?: OrderLine[] | null
  /** Every ticket of the order, in seat order; absent from an older API. */
  tickets?: OrderTicket[]
  /** Every refund of the order, oldest first; absent from an older API. */
  refunds?: OrderRefund[]
}

export const CANCEL_REFUSALS = [
  'not_paid',
  'confirming',
  'too_late',
  'ticket_used',
  'already_cancelled',
  'screening_cancelled',
] as const

export type CancelRefusal = (typeof CANCEL_REFUSALS)[number]

/** Why the API refused a cancellation (409 `reason`), or null for any other failure or an unknown code. */
export function cancelRefusal(error: unknown): CancelRefusal | null {
  if (!(error instanceof ApiError)) return null
  const reason = error.body?.reason
  return CANCEL_REFUSALS.includes(reason as CancelRefusal) ? (reason as CancelRefusal) : null
}

export interface OrderLine {
  seatId: string
  row: string
  number: number
  ticketTypeName: string
  /** Paid after the coupon's share. */
  price: number
  /** Before the coupon: the lines' list prices add up to the subtotal, and subtotal − discount = amount. */
  listPrice: number
}

export interface Checkout {
  orderId: string
  paymentUrl: string
}

export interface PublicScreening {
  id: string
  movieId: string
  movieTitle: string
  auditoriumId: string
  hallName: string
  startsAt: string
  endsAt: string
  price: number
  status: 'Scheduled' | 'Cancelled'
  /** Label only: the price shown is already the day's price. */
  isSpectatorDay: boolean
}

/** The screening page's view: the listing fields plus the film's details. */
export interface ScreeningDetail extends PublicScreening {
  synopsis: string
  durationMinutes: number
  ageRating: string
  posterUrl: string | null
}

export const purchaseApi = {
  screenings: () => apiFetch<PublicScreening[]>('/api/screenings'),
  screening: (id: string) => apiFetch<ScreeningDetail>(`/api/screenings/${id}`),
  seatMap: (id: string) => apiFetch<SeatMap>(`/api/screenings/${id}/seats`),
  hold: (screeningId: string, seatIds: string[]) =>
    apiFetch<Hold>(`/api/screenings/${screeningId}/holds`, {
      method: 'POST',
      body: JSON.stringify({ seatIds }),
    }),
  release: (holdId: string) => apiFetch<void>(`/api/holds/${holdId}`, { method: 'DELETE' }),
  /** Resolves to null when the user has no active hold (the API answers 204). */
  myHold: async (screeningId: string): Promise<MyHold | null> =>
    (await apiFetch<MyHold | undefined>(`/api/screenings/${screeningId}/my-hold`)) ?? null,
  /** The language goes on the order: the confirmation email and the PDF are written in it. */
  checkout: (
    holdId: string,
    language: Language,
    selection: { seats?: SeatTypeChoice[]; couponCode?: string | null } = {},
  ) =>
    apiFetch<Checkout>(`/api/holds/${holdId}/checkout`, {
      method: 'POST',
      body: JSON.stringify({ language, seats: selection.seats, couponCode: selection.couponCode ?? undefined }),
    }),
  order: (id: string) => apiFetch<Order>(`/api/orders/${id}`),
  /** Without `ticketIds` every remaining seat is cancelled. Never pass an empty list: the API reads it as "all". */
  cancelOrder: (id: string, ticketIds?: string[]) =>
    apiFetch<Order>(
      `/api/orders/${id}/cancel`,
      ticketIds ? { method: 'POST', body: JSON.stringify({ ticketIds }) } : { method: 'POST' },
    ),
  simulatedPay: (orderId: string) => apiFetch<Order>(`/api/payments/simulated/${orderId}/pay`, { method: 'POST' }),
  simulatedCancel: (orderId: string) => apiFetch<void>(`/api/payments/simulated/${orderId}/cancel`, { method: 'POST' }),
}
