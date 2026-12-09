import { t } from '../i18n'
import { apiFetch } from './api'

export interface TicketTypeOption {
  id: string
  /** Already in the request language. */
  name: string
  discountPercent: number
  requiresProof: boolean
  isDefault: boolean
}

export interface SeatTypeChoice {
  seatId: string
  ticketTypeId: string
}

export interface QuoteLine {
  seatId: string
  row: string
  number: number
  ticketTypeId: string
  ticketTypeName: string
  listPrice: number
  paidPrice: number
}

export const COUPON_REJECTIONS = ['unknown', 'expired', 'exhausted', 'already_used', 'inactive'] as const

export type CouponRejection = (typeof COUPON_REJECTIONS)[number]

/** What the server says a hold costs with the chosen ticket types and coupon. */
export interface Quote {
  lines: QuoteLine[]
  subtotal: number
  discount: number
  total: number
  /** The normalized code that was asked for (null when none), applied or not. */
  couponCode: string | null
  couponRejection: CouponRejection | null
}

export interface PricingSelection {
  seats: SeatTypeChoice[]
  couponCode: string | null
}

export const pricingApi = {
  ticketTypes: () => apiFetch<TicketTypeOption[]>('/api/ticket-types'),
  quote: (holdId: string, selection: PricingSelection) =>
    apiFetch<Quote>(`/api/holds/${holdId}/quote`, { method: 'POST', body: JSON.stringify(selection) }),
}

/** The translated reason a coupon was not accepted; any code the web does not know reads as a generic error. */
export function couponRejectionMessage(reason: unknown): string {
  return COUPON_REJECTIONS.includes(reason as CouponRejection)
    ? t.pricing.rejection[reason as CouponRejection]
    : t.errors.generic
}
