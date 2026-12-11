import { ApiError, apiFetch } from './api'
import type { OrderStatus, RefundReason } from './purchase'

export interface AdminOrderSeat {
  row: string
  number: number
}

export const ADMIN_CANCEL_REFUSALS = [
  'not_paid',
  'confirming',
  'ticket_used',
  'screening_cancelled',
  'screening_started',
] as const

export type AdminCancelRefusal = (typeof ADMIN_CANCEL_REFUSALS)[number]

/** One order as the box office sees it; when it is not cancellable, `notCancellableReason` says why. */
export interface AdminOrder {
  id: string
  /** Already in the language of the request. */
  movieTitle: string
  startsAt: string
  auditorium: string
  seats: AdminOrderSeat[]
  total: number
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
}

export const adminOrdersApi = {
  search: (email: string) => apiFetch<AdminOrderSearch>(`/api/admin/orders?email=${encodeURIComponent(email)}`),
  cancel: (id: string) => apiFetch<AdminOrder>(`/api/admin/orders/${id}/cancel`, { method: 'POST' }),
}

/** Why the API refused the cancel (409 `reason`), or null for any other failure or an unknown code. */
export function adminCancelRefusal(error: unknown): AdminCancelRefusal | null {
  if (!(error instanceof ApiError)) return null
  const reason = error.body?.reason
  return ADMIN_CANCEL_REFUSALS.includes(reason as AdminCancelRefusal) ? (reason as AdminCancelRefusal) : null
}
