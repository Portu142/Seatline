import { t } from '../i18n'
import { ApiError } from './api'

/** API problem titles worth a translated message; any other 4xx stays generic. */
const KNOWN_TITLES: Record<string, string> = {
  'Screening not found.': t.errors.notFound,
  'Order not found.': t.errors.notFound,
  'Hold not found.': t.errors.notFound,
  'Ticket not found.': t.errors.notFound,
  'Email not found.': t.errors.notFound,
  'Movie not found.': t.errors.notFound,
  'Screening is not on sale.': t.errors.notOnSale,
}

/** A rejected request whose message was written for the person (validation, conflict, bad credentials). */
export function isClientError(error: unknown): error is ApiError {
  return error instanceof ApiError && error.status >= 400 && error.status < 500 && error.status !== 429
}

/** A message safe to show a person for any failure; the original is logged for developers. */
export function humanError(error: unknown): string {
  console.error(error)
  if (error instanceof ApiError) {
    if (error.status === 429) return t.errors.tooMany
    if (error.status >= 500) return t.errors.server
    return KNOWN_TITLES[error.message] ?? t.errors.generic
  }
  if (error instanceof TypeError) return t.errors.offline
  return t.errors.generic
}
