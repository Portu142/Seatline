import { ApiError, apiFetch } from './api'
import type { OrderStatus, RefundReason } from './purchase'
import type { PaymentMethod } from './counter'
import type { TicketStatus } from './tickets'

export interface AdminOrderSeat {
  row: string
  number: number
}

/** One seat of an order with its state and what was paid for it. */
export interface AdminOrderTicket {
  id: string
  row: string
  number: number
  status: TicketStatus
  paidPrice: number
}

export const ADMIN_CANCEL_REFUSALS = [
  'not_paid',
  'confirming',
  'ticket_used',
  'screening_cancelled',
  'screening_started',
  'already_cancelled',
] as const

export type AdminCancelRefusal = (typeof ADMIN_CANCEL_REFUSALS)[number]

/** One order as the box office sees it; when it is not cancellable, `notCancellableReason` says why. */
export interface AdminOrder {
  id: string
  /** The short purchase code customers and staff quote. */
  code: string
  channel: 'online' | 'counter'
  /** Set for counter orders only. */
  paymentMethod: PaymentMethod | null
  /** The account email (online), the email given at the counter, or null. */
  email: string | null
  /** Already in the language of the request. */
  movieTitle: string
  startsAt: string
  auditorium: string
  seats: AdminOrderSeat[]
  tickets: AdminOrderTicket[]
  total: number
  /** Sum of every refund record of the order, Pending ones included: not necessarily money already returned. */
  refundedAmount: number
  status: OrderStatus
  refundReason: RefundReason | null
  cancellable: boolean
  notCancellableReason: AdminCancelRefusal | null
  language: string
}

export interface AdminCustomer {
  name: string
  email: string
}

/** The customer behind an email (null when no account has it) and their orders, newest first. */
export interface AdminOrderSearch {
  customer: AdminCustomer | null
  orders: AdminOrder[]
}

export const adminOrderQueryKeys = {
  search: (email: string) => ['admin-orders', email] as const,
  code: (code: string) => ['admin-orders', 'code', code] as const,
}

export const adminOrdersApi = {
  search: (email: string) => apiFetch<AdminOrderSearch>(`/api/admin/orders?email=${encodeURIComponent(email)}`),
  searchByCode: (code: string) => apiFetch<AdminOrderSearch>(`/api/admin/orders?code=${encodeURIComponent(code)}`),
  /** Cancels the given seats (an empty list would mean every seat to the API: callers never send one) or, without ids, the whole purchase. */
  cancel: (id: string, ticketIds?: string[]) =>
    apiFetch<AdminOrder>(`/api/admin/orders/${id}/cancel`, {
      method: 'POST',
      ...(ticketIds && { body: JSON.stringify({ ticketIds }) }),
    }),
}

/** Why the API refused the cancel (409 `reason`), or null for any other failure or an unknown code. */
export function adminCancelRefusal(error: unknown): AdminCancelRefusal | null {
  if (!(error instanceof ApiError)) return null
  const reason = error.body?.reason
  return ADMIN_CANCEL_REFUSALS.includes(reason as AdminCancelRefusal) ? (reason as AdminCancelRefusal) : null
}
