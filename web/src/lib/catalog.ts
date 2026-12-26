import { language, locale } from '../i18n'
import { apiFetch } from './api'

export const AGE_RATINGS = ['TP', '7', '12', '16', '18'] as const
export type AgeRating = (typeof AGE_RATINGS)[number]

export interface Movie {
  id: string
  title: string
  synopsis: string
  durationMinutes: number
  ageRating: AgeRating
  posterUrl: string | null
  /** Spanish title; null when the box office has not translated it. */
  titleEs: string | null
  /** Spanish synopsis; null when the box office has not translated it. */
  synopsisEs: string | null
}

export interface MovieInput {
  title: string
  synopsis: string
  durationMinutes: number
  ageRating: AgeRating
  posterUrl: string | null
  titleEs: string | null
  synopsisEs: string | null
}

/** The film's title in the page language; Spanish falls back to the original title. */
export function movieTitle(movie: Pick<Movie, 'title' | 'titleEs'>): string {
  return (language === 'es' && movie.titleEs) || movie.title
}

/** Films in alphabetical order of the title the page shows (the API sorts by the original title). */
export function byShownTitle<T extends Pick<Movie, 'title' | 'titleEs'>>(movies: T[]): T[] {
  return [...movies].sort((a, b) => movieTitle(a).localeCompare(movieTitle(b), locale))
}

/** The film's synopsis in the page language; Spanish falls back to the original synopsis. */
export function movieSynopsis(movie: Pick<Movie, 'synopsis' | 'synopsisEs'>): string {
  return (language === 'es' && movie.synopsisEs) || movie.synopsis
}

export type ScreeningStatus = 'Scheduled' | 'Cancelled'

export interface Screening {
  id: string
  movieId: string
  auditoriumId: string
  hallName: string
  startsAt: string
  endsAt: string
  price: number
  status: ScreeningStatus
}

export interface AdminScreening extends Screening {
  movieTitle: string
  /** Seats in its hall. */
  capacity: number
  heldSeats: number
  soldSeats: number
  /** Paid orders on this screening; cancelling it refunds each one. */
  paidOrders: number
  /** Buyers among them that cannot be emailed (counter purchases with no address). */
  buyersWithoutEmail: number
}

/** What cancelling a screening leaves to give back at the counter (counter sales are not refunded by the gateway). */
export interface CounterRefunds {
  purchases: number
  cash: number
  card: number
}

export interface CancelledScreening extends Screening {
  counterRefunds: CounterRefunds
}

/** A screening as an edit answers it: `notified` is how many time change notices the edit wrote. */
export interface UpdatedScreening extends Screening {
  notified?: number
}

/** What an edit sends: the auditorium never changes, so it is not part of it. */
export interface UpdateScreeningInput {
  movieId: string
  /** ISO UTC instant. */
  startsAt: string
  price: number
}

export interface CreateScreeningInput {
  movieId: string
  auditoriumId: string
  /** ISO UTC instant. */
  startsAt: string
  price: number
}

export interface Seat {
  id: string
  row: string
  number: number
  line: number
  column: number
  kind: string
}

export interface Auditorium {
  id: string
  name: string
  lines: number
  columns: number
  capacity: number
  active: boolean
  seats: Seat[]
}

export const queryKeys = {
  movies: ['movies'] as const,
  /** The screenings of every day in the box office. */
  allAdminScreenings: ['admin-screenings'] as const,
  adminScreenings: (date: string) => ['admin-screenings', date] as const,
  auditoriums: ['auditoriums'] as const,
  screenings: ['screenings'] as const,
  screening: (id: string) => ['screening', id] as const,
  seatMap: (id: string) => ['seat-map', id] as const,
  myHold: (id: string) => ['my-hold', id] as const,
  order: (id: string) => ['order', id] as const,
  tickets: ['tickets'] as const,
  ticketQr: (id: string) => ['ticket-qr', id] as const,
  orderEmail: (id: string) => ['order-email', id] as const,
}

const json = (method: string, body?: unknown): RequestInit => ({
  method,
  body: body === undefined ? undefined : JSON.stringify(body),
})

export const catalogApi = {
  movies: () => apiFetch<Movie[]>('/api/movies').then(byShownTitle),
  createMovie: (input: MovieInput) => apiFetch<Movie>('/api/admin/movies', json('POST', input)),
  updateMovie: (id: string, input: MovieInput) => apiFetch<Movie>(`/api/admin/movies/${id}`, json('PUT', input)),
  deleteMovie: (id: string) => apiFetch<void>(`/api/admin/movies/${id}`, json('DELETE')),
  auditoriums: () => apiFetch<Auditorium[]>('/api/auditoriums'),
  adminScreenings: (date: string) =>
    apiFetch<AdminScreening[]>(`/api/admin/screenings?date=${encodeURIComponent(date)}`),
  createScreening: (input: CreateScreeningInput) => apiFetch<Screening>('/api/admin/screenings', json('POST', input)),
  updateScreening: (id: string, input: UpdateScreeningInput) =>
    apiFetch<UpdatedScreening>(`/api/admin/screenings/${id}`, json('PUT', input)),
  cancelScreening: (id: string) => apiFetch<CancelledScreening>(`/api/admin/screenings/${id}/cancel`, json('POST')),
}
