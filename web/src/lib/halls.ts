import type { QueryClient } from '@tanstack/react-query'
import { t } from '../i18n'
import { activityKeys } from './activity'
import { ApiError, apiFetch } from './api'
import { queryKeys } from './catalog'
import { clientErrorMessage, humanError, isClientError } from './errors'
import type { PlanSeat } from './hallPlan'

/** A hall as the box office manages it. */
export interface AdminHall {
  id: string
  /** As stored; `hallName` gives the one to show. */
  name: string
  /** Front to back, one character per cell: `S` a seat, `A` an accessible seat, `_` nothing. */
  plan: string[]
  capacity: number
  active: boolean
  upcomingScreenings: number
  /** It has or had a screening: it can be neither redrawn nor deleted. */
  planLocked: boolean
}

export interface HallInput {
  name: string
  plan: string[]
}

const json = (method: string, body?: unknown): RequestInit => ({
  method,
  body: body === undefined ? undefined : JSON.stringify(body),
})

const ROUTE = '/api/admin/auditoriums'

export const hallsApi = {
  list: () => apiFetch<AdminHall[]>(ROUTE),
  get: (id: string) => apiFetch<AdminHall>(`${ROUTE}/${id}`),
  create: (input: HallInput) => apiFetch<AdminHall>(ROUTE, json('POST', input)),
  update: (id: string, input: HallInput) => apiFetch<AdminHall>(`${ROUTE}/${id}`, json('PUT', input)),
  activate: (id: string) => apiFetch<AdminHall>(`${ROUTE}/${id}/activate`, json('POST')),
  deactivate: (id: string) => apiFetch<AdminHall>(`${ROUTE}/${id}/deactivate`, json('POST')),
  remove: (id: string) => apiFetch<void>(`${ROUTE}/${id}`, json('DELETE')),
}

export const hallQueryKeys = {
  all: ['admin', 'halls'] as const,
  list: ['admin', 'halls', 'list'] as const,
  detail: (id: string) => ['admin', 'halls', 'detail', id] as const,
}

/** After a change to a hall: both lists of halls, the screenings (their hall and capacity) and the activity log. */
export function invalidateHalls(queryClient: QueryClient) {
  return Promise.all(
    [hallQueryKeys.all, queryKeys.auditoriums, queryKeys.allAdminScreenings, activityKeys.all].map((queryKey) =>
      queryClient.invalidateQueries({ queryKey }),
    ),
  )
}

/** A translated message for a failed change to a hall: the reason of a refusal, or a general one. */
export function hallRefusal(error: unknown): string {
  if (error instanceof ApiError && error.status === 404) return t.halls.gone
  const reason = error instanceof ApiError && error.status === 409 ? error.body?.reason : null
  if (typeof reason === 'string' && Object.hasOwn(t.halls.refusals, reason)) {
    return t.halls.refusals[reason as keyof typeof t.halls.refusals]
  }
  return isClientError(error) ? clientErrorMessage(error) : humanError(error)
}

export interface PlannedSeat extends PlanSeat {
  kind: 'Standard' | 'Accessible'
}

/**
 * The seats of a plan, named as the server names them: lines with seats take consecutive letters from the front, and
 * each row is numbered from 1, skipping gaps. The id is the name ("A1"). Line and column are those of the plan as
 * given: the server also removes the empty lines and columns around it, which changes no name.
 */
export function seatsOf(plan: readonly string[]): PlannedSeat[] {
  const seats: PlannedSeat[] = []
  let rows = 0
  plan.forEach((cells, line) => {
    if (!/[SA]/.test(cells)) return
    const row = String.fromCharCode(65 + rows++)
    let number = 0
    ;[...cells].forEach((cell, column) => {
      if (cell !== 'S' && cell !== 'A') return
      number++
      seats.push({ id: `${row}${number}`, row, number, line, column, kind: cell === 'A' ? 'Accessible' : 'Standard' })
    })
  })
  return seats
}

/** The first "Hall N" that no hall has, as the API stores it. */
export function freeHallName(halls: readonly Pick<AdminHall, 'name'>[]): string {
  const taken = new Set(halls.map((hall) => hall.name))
  let n = 1
  while (taken.has(`Hall ${n}`)) n++
  return `Hall ${n}`
}
