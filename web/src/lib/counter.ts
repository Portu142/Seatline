import { t, type Language } from '../i18n'
import { ApiError, apiFetch, apiFetchBlob } from './api'
import { isDemoRestarting } from './errors'
import { couponRejectionMessage, type Quote, type SeatTypeChoice } from './pricing'

export type PaymentMethod = 'cash' | 'card'

export interface CounterQuoteRequest {
  holdId: string
  seats?: SeatTypeChoice[]
  couponCode?: string | null
}

export interface CounterSaleRequest {
  holdId: string
  seats?: SeatTypeChoice[]
  couponCode?: string
  paymentMethod: PaymentMethod
  /** Where to email the tickets; left out when none was given. */
  email?: string
  /** The language of that email. */
  language?: Language
}

export interface CounterSale {
  orderId: string
  /** The purchase code staff and customer both read (last 8 hex digits of the order id). */
  code: string
  total: number
  seats: { row: string; number: number }[]
}

/** How long the PDF's object URL stays valid after the tab is pointed at it. */
export const BLOB_URL_LIFETIME_MS = 60_000

const post = (body: unknown): RequestInit => ({ method: 'POST', body: JSON.stringify(body) })

export const counterApi = {
  quote: (body: CounterQuoteRequest) => apiFetch<Quote>('/api/admin/counter-sales/quote', post(body)),
  sell: (body: CounterSaleRequest) => apiFetch<CounterSale>('/api/admin/counter-sales', post(body)),
  ticketsPdfUrl: (orderId: string) => `/api/admin/orders/${orderId}/tickets.pdf`,
  /** The tickets PDF, fetched with the admin's bearer token. */
  ticketsPdf: (orderId: string) => apiFetchBlob(counterApi.ticketsPdfUrl(orderId)),
}

/**
 * Opens the order's tickets PDF in a new tab. A plain link would lack the bearer token, so the PDF is fetched first;
 * the tab is opened before the request so the browser still counts it as the click's own.
 */
export async function openTicketsPdf(orderId: string): Promise<void> {
  const tab = window.open('', '_blank')
  try {
    const url = URL.createObjectURL(await counterApi.ticketsPdf(orderId))
    if (tab) tab.location.href = url
    else window.open(url, '_blank')
    // The tab has read the blob by then; free it without cutting the load short.
    window.setTimeout(() => URL.revokeObjectURL(url), BLOB_URL_LIFETIME_MS)
  } catch (error) {
    tab?.close()
    throw error
  }
}

/** A blank email is fine (no email is sent); otherwise it needs the usual shape. */
export function isValidEmail(value: string): boolean {
  const email = value.trim()
  return email === '' || /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)
}

/** What the Sell tab does after a refused or failed sale. */
export interface CounterFailure {
  notice: string
  /** The server refused the coupon: stop sending it. */
  dropCoupon: boolean
  /** The seats were taken meanwhile: reload the map. */
  refreshMap: boolean
  /** A ticket type may be gone: reload the list. */
  refreshTypes: boolean
  /** The hold itself is gone (404): read it again. */
  holdGone: boolean
}

/** A known refusal or a restarting demo keeps its message; anything else is the generic "could not complete the sale". */
export function counterFailure(error: unknown): CounterFailure {
  const none: CounterFailure = {
    notice: t.sell.failed,
    dropCoupon: false,
    refreshMap: false,
    refreshTypes: false,
    holdGone: false,
  }
  if (!(error instanceof ApiError)) return none
  if (isDemoRestarting(error)) return { ...none, notice: t.errors.demoRestarting }
  const title = typeof error.body?.title === 'string' ? error.body.title : error.message
  const reason = error.body?.reason
  if (error.status === 404) return { ...none, notice: t.sell.holdGone, holdGone: true }
  if (error.status === 400) return { ...none, notice: t.sell.invalid, refreshTypes: true }
  if (error.status === 409) {
    if (title === 'Coupon not accepted.') return { ...none, notice: couponRejectionMessage(reason), dropCoupon: true }
    if (title === 'Seats not available.') return { ...none, notice: t.sell.seatsTaken, refreshMap: true }
    if (reason === 'screening_started') return { ...none, notice: t.sell.started, refreshMap: true }
    if (reason === 'screening_cancelled') return { ...none, notice: t.screening.cancelled, refreshMap: true }
  }
  return none
}
