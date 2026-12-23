import { describe, expect, test } from 'vitest'
import { averageOccupancy, formatEuro, type DaySales, type ScreeningSales } from './sales'

const screening = (s: Partial<ScreeningSales>): ScreeningSales => ({
  screeningId: 's1',
  movieTitle: 'Movie',
  startsAt: '2026-12-04T19:00:00Z',
  hallName: 'Hall 1',
  capacity: 200,
  ticketsSold: 0,
  revenue: 0,
  counterTicketsSold: 0,
  counterRevenue: 0,
  ...s,
})

const day = (screenings: ScreeningSales[]): DaySales => ({
  date: '2026-12-04',
  ticketsSold: screenings.reduce((n, s) => n + s.ticketsSold, 0),
  revenue: screenings.reduce((n, s) => n + s.revenue, 0),
  counterTicketsSold: screenings.reduce((n, s) => n + s.counterTicketsSold, 0),
  counterRevenue: screenings.reduce((n, s) => n + s.counterRevenue, 0),
  capacity: screenings.reduce((n, s) => n + s.capacity, 0),
  screenings,
})

describe('averageOccupancy', () => {
  test('averageOccupancy weights each screening by its capacity', () => {
    expect(averageOccupancy(day([screening({ ticketsSold: 50 }), screening({ ticketsSold: 150 })]))).toBeCloseTo(0.5)
    expect(
      averageOccupancy(
        day([screening({ capacity: 100, ticketsSold: 100 }), screening({ capacity: 300, ticketsSold: 0 })]),
      ),
    ).toBeCloseTo(0.25)
  })

  test('averageOccupancy is 0 for a day without screenings', () => {
    expect(averageOccupancy(day([]))).toBe(0)
  })
})

describe('formatEuro', () => {
  // Intl separates the amount and the sign with a non-breaking space.
  const plain = (s: string) => s.replace(/ /g, ' ')

  test('formatEuro writes Spanish amounts with a decimal comma and the sign last', () => {
    expect(plain(formatEuro(12345.5, 'es-ES'))).toBe('12.345,50 €')
  })

  test('formatEuro writes English amounts with a decimal point and the sign first', () => {
    expect(plain(formatEuro(12345.5, 'en-GB'))).toBe('€12,345.50')
  })

  test('formatEuro formats zero', () => {
    expect(plain(formatEuro(0, 'en-GB'))).toBe('€0.00')
  })
})
