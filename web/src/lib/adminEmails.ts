import { ApiError, apiFetch } from './api'
import type { OrderEmail } from './tickets'

export type AdminEmailKind = 'confirmation' | 'cancellation' | 'rescheduled'
export type AdminEmailState = 'failed' | 'retrying'
/** What a failed or retrying email means for the customer. */
export type AdminEmailOutcome = 'refunded' | 'kept' | 'notTold' | 'notToldTime' | 'retrying'

/** One outbox email that failed or is being retried. */
export interface AdminEmail {
  id: string
  createdAt: string
  to: string
  kind: AdminEmailKind
  state: AdminEmailState
  attempts: number
  maxAttempts: number
  nextAttemptAt: string | null
  lastError: string | null
  orderId: string
  orderCode: string
  outcome: AdminEmailOutcome
}

export interface AdminEmailPage {
  emails: AdminEmail[]
  /** Opaque cursor for the next page (`before`), null on the last one. */
  next: string | null
  /** Every failed cancellation or time change notice, not only this page's. */
  failedNotices: number
}

/** Why the API refused a retry (the `reason` of its 409). */
export type RetryRefusal = 'email_not_failed' | 'not_a_cancellation' | 'email_disabled' | 'email_superseded'

export const adminEmailsApi = {
  list: (before?: string) =>
    apiFetch<AdminEmailPage>(`/api/admin/emails${before ? `?before=${encodeURIComponent(before)}` : ''}`),
  count: () => apiFetch<{ failedNotices: number }>('/api/admin/emails/count'),
  /** The stored email of any kind and state, in the shape the customer's viewer reads. */
  view: (id: string) => apiFetch<OrderEmail>(`/api/admin/emails/${id}`),
  retry: (id: string) => apiFetch<void>(`/api/admin/emails/${id}/retry`, { method: 'POST' }),
}

const all = ['admin', 'emails'] as const

/** The list and the count share a prefix: invalidating `all` refreshes both. */
export const adminEmailQueryKeys = {
  all,
  list: [...all, 'list'] as const,
  count: [...all, 'count'] as const,
  view: (id: string) => [...all, 'view', id] as const,
}

/** The refusal named by a 409 of the retry endpoint; null for any other failure. */
export function retryRefusal(error: unknown): RetryRefusal | null {
  if (!(error instanceof ApiError) || error.status !== 409) return null
  const reason = error.body?.reason
  return typeof reason === 'string' ? (reason as RetryRefusal) : null
}

/** The error cut at a word near `max` characters, with an ellipsis; `shortened` says whether it was cut. */
export function shortenError(error: string, max = 80): { text: string; shortened: boolean } {
  if (error.length <= max) return { text: error, shortened: false }
  const cut = error.slice(0, max)
  const space = cut.lastIndexOf(' ')
  return { text: `${(space > max / 2 ? cut.slice(0, space) : cut).trimEnd()}…`, shortened: true }
}
