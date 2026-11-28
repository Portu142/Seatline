import { z } from 'zod'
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
}

export interface MovieInput {
  title: string
  synopsis: string
  durationMinutes: number
  ageRating: AgeRating
  posterUrl: string | null
}

export type ScreeningStatus = 'Scheduled' | 'Cancelled'

export interface Screening {
  id: string
  movieId: string
  auditoriumId: string
  startsAt: string
  endsAt: string
  price: number
  status: ScreeningStatus
}

export interface AdminScreening extends Screening {
  movieTitle: string
  heldSeats: number
  soldSeats: number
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
  kind: string
}

export interface Auditorium {
  id: string
  name: string
  rows: number
  seatsPerRow: number
  seats: Seat[]
}

const isHttpsUrl = (value: string) => {
  try {
    return new URL(value).protocol === 'https:'
  } catch {
    return false
  }
}

/** Mirrors the API's movie rules. `posterUrl` is an empty string when left blank in a form. */
export const movieSchema = z.object({
  title: z.string().trim().min(1, 'Enter a title').max(200, 'Title must be 200 characters or fewer'),
  synopsis: z.string().trim().min(1, 'Enter a synopsis').max(2000, 'Synopsis must be 2000 characters or fewer'),
  durationMinutes: z
    .number('Enter the duration in minutes')
    .int('Duration must be a whole number')
    .min(1, 'Duration must be at least 1 minute')
    .max(400, 'Duration must be 400 minutes or fewer'),
  ageRating: z.enum(AGE_RATINGS, 'Choose an age rating'),
  posterUrl: z
    .string()
    .trim()
    .refine((value) => value === '' || isHttpsUrl(value), 'Poster must be an absolute https:// URL'),
})

export type MovieFormValues = z.infer<typeof movieSchema>

export const queryKeys = {
  movies: ['movies'] as const,
  adminScreenings: (date: string) => ['admin-screenings', date] as const,
  auditoriums: ['auditoriums'] as const,
}

const json = (method: string, body?: unknown): RequestInit => ({
  method,
  body: body === undefined ? undefined : JSON.stringify(body),
})

export const catalogApi = {
  movies: () => apiFetch<Movie[]>('/api/movies'),
  createMovie: (input: MovieInput) => apiFetch<Movie>('/api/admin/movies', json('POST', input)),
  updateMovie: (id: string, input: MovieInput) => apiFetch<Movie>(`/api/admin/movies/${id}`, json('PUT', input)),
  deleteMovie: (id: string) => apiFetch<void>(`/api/admin/movies/${id}`, json('DELETE')),
  auditoriums: () => apiFetch<Auditorium[]>('/api/auditoriums'),
  adminScreenings: (date: string) =>
    apiFetch<AdminScreening[]>(`/api/admin/screenings?date=${encodeURIComponent(date)}`),
  createScreening: (input: CreateScreeningInput) => apiFetch<Screening>('/api/admin/screenings', json('POST', input)),
  cancelScreening: (id: string) => apiFetch<Screening>(`/api/admin/screenings/${id}/cancel`, json('POST')),
}
