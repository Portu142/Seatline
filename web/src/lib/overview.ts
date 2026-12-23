import { locale } from '../i18n'
import { apiFetch, apiFetchBlob } from './api'
import { BLOB_URL_LIFETIME_MS } from './counter'
import { nextDays } from './dates'

export interface PeriodTotals {
  revenue: number
  tickets: number
  capacity: number
  screenings: number
  counterRevenue: number
  counterTickets: number
}

/** One cinema day of the range; days without screenings are there too, with zeros. */
export interface OverviewDay {
  date: string
  webRevenue: number
  counterRevenue: number
  tickets: number
  capacity: number
}

/** A film screened in the range. The API sends them fullest first. */
export interface OverviewMovie {
  movieId: string
  title: string
  tickets: number
  capacity: number
  revenue: number
}

/** One weekday × time band cell; cells without screenings are left out. */
export interface OverviewSlot {
  /** 1 is Monday, 7 is Sunday. */
  weekday: number
  /** 0 before 17:00, 1 17:00–19:59, 2 20:00–22:29, 3 22:30 or later (local start time). */
  band: number
  tickets: number
  capacity: number
  screenings: number
}

export interface Overview {
  from: string
  to: string
  totals: PeriodTotals
  /** The range of the same length that ends the day before `from`. */
  previous: PeriodTotals
  days: OverviewDay[]
  movies: OverviewMovie[]
  slots: OverviewSlot[]
}

/** A hall with Scheduled screenings in the range. */
export interface SeatSalesHall {
  id: string
  /** As stored; show it with `hallName`. */
  name: string
  screenings: number
}

export interface SeatSalesSeat {
  id: string
  row: string
  number: number
  line: number
  column: number
  kind: 'Standard' | 'Accessible'
  /** The screenings it was sold in. */
  sold: number
}

/** Every seat of a hall; its `screenings` are what each seat's figure is a share of. */
export interface HallSeatSales {
  id: string
  lines: number
  columns: number
  screenings: number
  seats: SeatSalesSeat[]
}

export interface SeatSales {
  from: string
  to: string
  /** In natural order. */
  halls: SeatSalesHall[]
  /** The hall asked for, or the first one when it had no screenings; null when no hall had any. */
  hall: HallSeatSales | null
}

export type PeriodDays = 7 | 30 | 56

const period = (from: string, to: string) => `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`

export const overviewApi = {
  range: (from: string, to: string) => apiFetch<Overview>(`/api/admin/overview?${period(from, to)}`),
  seats: (from: string, to: string, hallId?: string) =>
    apiFetch<SeatSales>(
      `/api/admin/overview/seats?${period(from, to)}${hallId ? `&auditoriumId=${encodeURIComponent(hallId)}` : ''}`,
    ),
  salesCsvUrl: (from: string, to: string) => `/api/admin/sales.csv?${period(from, to)}`,
}

export const overviewKeys = {
  all: ['admin', 'overview'] as const,
  range: (from: string, to: string) => ['admin', 'overview', from, to] as const,
  seats: (from: string, to: string, hallId?: string) =>
    ['admin', 'overview', 'seats', from, to, hallId ?? null] as const,
}

/**
 * The last `days` whole local days, ending yesterday. Today is left out: its later screenings are still selling.
 */
export function periodRange(days: PeriodDays, today: Date = new Date()): { from: string; to: string } {
  const range = nextDays(days, new Date(today.getFullYear(), today.getMonth(), today.getDate() - days))
  return { from: range[0], to: range[range.length - 1] }
}

/** The change from `previous` to `current` as a fraction (0.2 is +20 %); `null` when there is nothing to compare with. */
export function relativeDelta(current: number, previous: number): number | null {
  if (previous <= 0) return null
  return (current - previous) / previous
}

/**
 * The change of a ratio (e.g. occupancy) in percentage points; `null` when the previous period had no base.
 * A current period with no base counts as 0 %.
 */
export function pointsDelta(
  current: number,
  currentBase: number,
  previous: number,
  previousBase: number,
): number | null {
  if (previousBase <= 0) return null
  const now = currentBase > 0 ? (100 * current) / currentBase : 0
  return now - (100 * previous) / previousBase
}

/** Tickets over seats, 0 to 1 (0 when there are no seats). */
export function occupancy(tickets: number, capacity: number): number {
  if (capacity <= 0) return 0
  return Math.min(Math.max(tickets / capacity, 0), 1)
}

/** A 0–1 ratio as a whole percentage in the interface language ("62%" or "62 %"). */
export function formatPercent(ratio: number, loc: string = locale): string {
  return new Intl.NumberFormat(loc, { style: 'percent', maximumFractionDigits: 0 }).format(ratio)
}

/** Whole euros for chart axes, e.g. "1,200 €" without cents. */
export function formatEuroWhole(amount: number, loc: string = locale): string {
  return new Intl.NumberFormat(loc, { style: 'currency', currency: 'EUR', maximumFractionDigits: 0 }).format(amount)
}

/** "Monday"/"Mon" (or "lunes"/"lun") for 1 = Monday … 7 = Sunday, in the interface language. */
export function weekdayName(weekday: number, width: 'long' | 'short', loc: string = locale): string {
  // 1 January 2024 was a Monday.
  return new Date(2024, 0, weekday).toLocaleDateString(loc, { weekday: width })
}

/**
 * Saves the period's sales CSV. A plain link would lack the bearer token, so the file is fetched first and handed to
 * the browser through a temporary download link.
 */
export async function downloadSalesCsv(from: string, to: string): Promise<void> {
  const blob = await apiFetchBlob(overviewApi.salesCsvUrl(from, to))
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = `seatline-sales-${from}_${to}.csv`
  document.body.append(link)
  link.click()
  link.remove()
  // The browser has started reading the blob by then; free it without cutting the download short.
  window.setTimeout(() => URL.revokeObjectURL(url), BLOB_URL_LIFETIME_MS)
}
