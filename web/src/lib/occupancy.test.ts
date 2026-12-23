import { describe, expect, test } from 'vitest'
import { barSegments, type Occupancy } from './occupancy'

const occ = (o: Partial<Occupancy>): Occupancy => ({
  screeningId: 's1',
  movieTitle: 'Movie',
  startsAt: '2026-12-04T19:00:00Z',
  endsAt: '2026-12-04T21:00:00Z',
  status: 'Scheduled',
  hallName: 'Hall 1',
  capacity: 200,
  sold: 0,
  inside: 0,
  held: 0,
  ...o,
})

describe('barSegments', () => {
  test('barSegments splits capacity into inside, sold-not-inside and free', () => {
    const segments = barSegments(occ({ sold: 100, inside: 40 }))
    expect(segments.inside).toBeCloseTo(20)
    expect(segments.soldNotInside).toBeCloseTo(30)
    expect(segments.free).toBeCloseTo(50)
  })

  test('barSegments counts held seats as free', () => {
    const segments = barSegments(occ({ sold: 50, held: 30 }))
    expect(segments.free).toBeCloseTo(75)
    expect(segments.inside + segments.soldNotInside + segments.free).toBeCloseTo(100)
  })

  test('barSegments never exceeds the capacity', () => {
    const segments = barSegments(occ({ sold: 250, inside: 300 }))
    expect(segments.free).toBeCloseTo(0)
    expect(segments.inside + segments.soldNotInside + segments.free).toBeCloseTo(100)
  })
})
