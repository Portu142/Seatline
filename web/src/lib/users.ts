import type { QueryClient } from '@tanstack/react-query'
import { z } from 'zod'
import { locale, t } from '../i18n'
import { activityKeys, CINEMA_ZONE } from './activity'
import { ApiError, apiFetch, type Role } from './api'
import { clientErrorMessage, humanError, isClientError } from './errors'

/** An account as the box office sees it. */
export interface AdminUser {
  id: string
  displayName: string
  email: string
  role: Role
  active: boolean
  createdAt: string
  /** Null for an account that never signed in. */
  lastSeenAt: string | null
  /** Why it has no actions: your own account, or a demo one. */
  locked: 'self' | 'demo' | null
}

export interface AdminUserPage {
  users: AdminUser[]
  total: number
  page: number
  pageSize: number
}

/** Roles in the order the list shows them. */
export const ACCOUNT_ROLES = ['admin', 'validator', 'customer'] as const satisfies readonly Role[]
/** The roles staff can be created with, the narrower one first: it is the form's default. */
export const STAFF_ROLES = ['validator', 'admin'] as const satisfies readonly Role[]

export interface UserListParams {
  search: string
  /** Empty for every role. */
  role: Role | ''
  page: number
}

const staffErrors = t.staffForm.errors

/** Mirrors the API's rules for a new staff account, Identity's password rules included. */
export const staffSchema = z.object({
  displayName: z.string().trim().min(2, staffErrors.name).max(80, staffErrors.name),
  email: z.string().trim().max(256, staffErrors.email).pipe(z.email(staffErrors.email)),
  password: z
    .string()
    .regex(/^(?=.*[a-z])(?=.*[A-Z])(?=.*[0-9])[\s\S]{8,128}$/, staffErrors.password),
  role: z.enum(STAFF_ROLES, staffErrors.role),
})

export type StaffInput = z.infer<typeof staffSchema>

export const userQueryKeys = {
  all: ['admin', 'users'] as const,
  list: (params: UserListParams) => ['admin', 'users', params.search, params.role, params.page] as const,
}

/** Shared by the dialog forms, so the page can keep their dialog open while a save is in flight. */
export const userSaveKey = ['admin', 'users', 'save'] as const

const json = (method: string, body?: unknown): RequestInit => ({
  method,
  body: body === undefined ? undefined : JSON.stringify(body),
})

export const usersApi = {
  list: ({ search, role, page }: UserListParams) => {
    const query = new URLSearchParams()
    if (search) query.set('search', search)
    if (role) query.set('role', role)
    query.set('page', String(page))
    return apiFetch<AdminUserPage>(`/api/admin/users?${query}`)
  },
  create: (input: StaffInput) => apiFetch<AdminUser>('/api/admin/users', json('POST', input)),
  changeRole: (id: string, role: Role) => apiFetch<AdminUser>(`/api/admin/users/${id}/role`, json('PUT', { role })),
  deactivate: (id: string) => apiFetch<AdminUser>(`/api/admin/users/${id}/deactivate`, json('POST')),
  activate: (id: string) => apiFetch<AdminUser>(`/api/admin/users/${id}/activate`, json('POST')),
}

const REFUSALS = ['own_account', 'demo_account', 'email_taken'] as const
export type UserRefusal = (typeof REFUSALS)[number]

/** The reason of a 409 from the account endpoints, or null for any other failure. */
export function userRefusal(error: unknown): UserRefusal | null {
  if (!(error instanceof ApiError) || error.status !== 409) return null
  return REFUSALS.find((reason) => reason === error.body?.reason) ?? null
}

/** A translated message for a failed account change. */
export function userErrorMessage(error: unknown): string {
  const refusal = userRefusal(error)
  if (refusal) return t.users.refusals[refusal]
  return isClientError(error) ? clientErrorMessage(error) : humanError(error)
}

/** Every account change also writes to the activity log, so both are read again. */
export function invalidateAccounts(queryClient: QueryClient) {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: userQueryKeys.all }),
    queryClient.invalidateQueries({ queryKey: activityKeys.all }),
  ])
}

const day: Intl.DateTimeFormatOptions = { day: 'numeric', month: 'short', year: 'numeric', timeZone: CINEMA_ZONE }

/** "27 Nov 2026", on the cinema's calendar. */
export function formatAccountDate(iso: string): string {
  return new Date(iso).toLocaleDateString(locale, day)
}

/** "27 Nov 2026, 10:12" in cinema time, or that the account never signed in. */
export function formatLastSeen(iso: string | null): string {
  if (!iso) return t.users.never
  return new Date(iso).toLocaleString(locale, { ...day, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
}
