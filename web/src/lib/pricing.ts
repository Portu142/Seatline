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

/** Whether the last quote accepted exactly the code the person applied (a quote answers the code it was asked). */
export function couponAccepted(quote: Quote | undefined, coupon: string | null): boolean {
  return coupon !== null && quote?.couponCode === coupon && quote.couponRejection === null
}

/** What checkout is sent: the chosen types, and the coupon only when the last quote accepted it. */
export function checkoutSelection(
  seats: SeatTypeChoice[],
  quote: Quote | undefined,
  coupon: string | null,
): { seats?: SeatTypeChoice[]; couponCode: string | null } {
  return {
    seats: seats.length > 0 ? seats : undefined,
    couponCode: couponAccepted(quote, coupon) ? coupon : null,
  }
}

/** The figure to show as the total: the server's quote when there is one, else seats x price. */
export function totalToShow(quote: Quote | undefined, seatCount: number, seatPrice: number): number {
  return quote ? quote.total : seatCount * seatPrice
}

/**
 * Whether Pay may name the total: always without a quote (nothing to choose, so the plain total is what checkout
 * charges), otherwise only once the quote has its current answer: not while a change is being priced (the last
 * answer is still on screen) and not after it failed.
 */
export function priceReady(
  quoteActive: boolean,
  quote: { data: Quote | undefined; isFetching: boolean; isError: boolean },
): boolean {
  return !quoteActive || (quote.data !== undefined && !quote.isFetching && !quote.isError)
}

/** The translated reason a coupon was not accepted; any code the web does not know reads as a generic error. */
export function couponRejectionMessage(reason: unknown): string {
  return COUPON_REJECTIONS.includes(reason as CouponRejection)
    ? t.pricing.rejection[reason as CouponRejection]
    : t.errors.generic
}
