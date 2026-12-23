import { locale } from '../i18n'
import { apiFetch } from './api'

export interface ScreeningSales {
  screeningId: string
  movieTitle: string
  startsAt: string
  hallName: string
  capacity: number
  ticketsSold: number
  revenue: number
  /** The part of `ticketsSold` sold at the counter. */
  counterTicketsSold: number
  /** The part of `revenue` taken at the counter. */
  counterRevenue: number
}

export interface DaySales {
  date: string
  ticketsSold: number
  revenue: number
  counterTicketsSold: number
  counterRevenue: number
  capacity: number
  screenings: ScreeningSales[]
}

export const salesApi = {
  day: (date: string) => apiFetch<DaySales>(`/api/admin/sales?date=${encodeURIComponent(date)}`),
}

export const salesKeys = {
  all: ['admin', 'sales'] as const,
  day: (date: string) => ['admin', 'sales', 'day', date] as const,
}

/** Tickets sold over seats offered across the day's screenings, 0 to 1 (0 when there are no seats). */
export function averageOccupancy(day: Pick<DaySales, 'ticketsSold' | 'capacity'>): number {
  if (day.capacity <= 0) return 0
  return Math.min(Math.max(day.ticketsSold / day.capacity, 0), 1)
}

/** Euros in the interface language, e.g. "1,234.50" with the euro sign. */
export function formatEuro(amount: number, loc: string = locale): string {
  return new Intl.NumberFormat(loc, { style: 'currency', currency: 'EUR' }).format(amount)
}
