import { apiFetch } from './api'

export interface Occupancy {
  screeningId: string
  movieTitle: string
  startsAt: string
  endsAt: string
  status: 'Scheduled' | 'Cancelled'
  hallName: string
  capacity: number
  sold: number
  inside: number
  held: number
}

export type OccupancySeatState = 'free' | 'sold' | 'inside'

export interface OccupancySeat {
  id: string
  row: string
  number: number
  line: number
  column: number
  kind: string
  state: OccupancySeatState
}

export interface OccupancyMapData {
  screeningId: string
  lines: number
  columns: number
  seats: OccupancySeat[]
}

export const occupancyApi = {
  day: (date: string) => apiFetch<Occupancy[]>(`/api/admin/occupancy?date=${encodeURIComponent(date)}`),
  map: (screeningId: string) =>
    apiFetch<OccupancyMapData>(`/api/admin/screenings/${encodeURIComponent(screeningId)}/occupancy-map`),
}

export const occupancyKeys = {
  all: ['admin', 'occupancy'] as const,
  day: (date: string) => ['admin', 'occupancy', 'day', date] as const,
  map: (screeningId: string) => ['admin', 'occupancy', 'map', screeningId] as const,
}

/**
 * The bar's three parts as percentages of the hall's capacity. Held seats are not sold yet, so they count as free.
 * Out-of-range counts are clamped so the parts always add up to 100.
 */
export function barSegments(o: Pick<Occupancy, 'capacity' | 'sold' | 'inside'>): {
  inside: number
  soldNotInside: number
  free: number
} {
  if (o.capacity <= 0) return { inside: 0, soldNotInside: 0, free: 100 }
  const sold = Math.min(Math.max(o.sold, 0), o.capacity)
  const inside = Math.min(Math.max(o.inside, 0), sold)
  const insidePct = (inside / o.capacity) * 100
  const soldNotInside = ((sold - inside) / o.capacity) * 100
  return { inside: insidePct, soldNotInside, free: 100 - insidePct - soldNotInside }
}
