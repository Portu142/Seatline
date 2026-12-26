import { t } from '../i18n'
import { ApiError } from './api'
import { couponRejectionMessage } from './pricing'

/** API problem titles worth a translated message; any other 4xx stays generic. */
const KNOWN_TITLES: Record<string, string> = {
  'Screening not found.': t.errors.notFound,
  'Order not found.': t.errors.notFound,
  'Hold not found.': t.errors.notFound,
  'Ticket not found.': t.errors.notFound,
  'Email not found.': t.errors.notFound,
  'Movie not found.': t.errors.notFound,
  'Account not found.': t.errors.notFound,
  'Screening is not on sale.': t.errors.notOnSale,
  'Account locked': t.errors.locked,
  'Account deactivated': t.errors.deactivated,
  'Ticket type not available.': t.errors.ticketTypeUnavailable,
  'Seat not in hold.': t.errors.seatNotInHold,
  'Ticket type not found.': t.errors.ticketTypeNotFound,
  'Coupon not found.': t.errors.couponNotFound,
  'Default ticket type is fixed.': t.errors.defaultTypeFixed,
  'Coupon code already exists.': t.errors.couponCodeExists,
  'Coupon terms are locked.': t.errors.couponTermsLocked,
}

/** A rejected request the person can act on (validation, conflict, bad credentials). */
export function isClientError(error: unknown): error is ApiError {
  return error instanceof ApiError && error.status >= 400 && error.status < 500 && error.status !== 429
}

/** One more try for a failed load, unless the answer would be the same: a missing screening stays missing. */
export const retryOnce = (failures: number, error: unknown) => failures < 1 && !isClientError(error)

/** The API turns requests away while a public demo resets itself. */
export function isDemoRestarting(error: unknown): boolean {
  return error instanceof ApiError && error.status === 503 && error.body?.title === 'Demo restarting'
}

/**
 * A translated message for a rejected request. The API's own sentences are English and written for developers, so
 * they are never shown: a known problem gets its message, any other validation failure a generic one.
 */
export function clientErrorMessage(error: ApiError): string {
  if (isDemoRestarting(error)) return t.errors.demoRestarting
  const title = typeof error.body?.title === 'string' ? error.body.title : error.message
  if (error.body?.reason === 'screening_started') return t.errors.screeningStarted
  if (title === 'Coupon not accepted.') return couponRejectionMessage(error.body?.reason)
  const known = KNOWN_TITLES[title] ?? KNOWN_TITLES[error.message]
  if (known) return known
  return error.status === 400 ? t.errors.invalid : t.errors.generic
}

/** A message safe to show a person for any failure; the original is logged for developers. */
export function humanError(error: unknown): string {
  console.error(error)
  if (error instanceof ApiError) {
    if (error.status === 429) return t.errors.tooMany
    if (isDemoRestarting(error)) return t.errors.demoRestarting
    if (error.status >= 500) return t.errors.server
    return KNOWN_TITLES[error.message] ?? t.errors.generic
  }
  if (error instanceof TypeError) return t.errors.offline
  return t.errors.generic
}

/** What the page does after a failed checkout. */
export interface CheckoutFailure {
  notice: string
  /** The server refused the coupon: stop sending it. */
  dropCoupon: boolean
  /** A ticket type is gone: reload the list. */
  refreshTypes: boolean
  /** The hold itself is gone (404): re-read it. */
  holdGone: boolean
}

/** A known, translated problem keeps its message; anything else is the generic "could not open the payment page". */
export function checkoutFailure(error: unknown): CheckoutFailure {
  const title = error instanceof ApiError && typeof error.body?.title === 'string' ? error.body.title : null
  const message = error instanceof ApiError ? clientErrorMessage(error) : t.errors.generic
  const generic = message === t.errors.generic || message === t.errors.invalid
  return {
    notice: generic ? t.screening.payFailed : message,
    dropCoupon: title === 'Coupon not accepted.',
    refreshTypes: title === 'Ticket type not available.',
    holdGone: error instanceof ApiError && error.status === 404,
  }
}
