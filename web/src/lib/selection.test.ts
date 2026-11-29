import { describe, expect, test } from 'vitest'
import { applyTakenSeats, holdStillMine, MAX_SEATS, toggleSeat } from './selection'
import type { MyHold } from './purchase'

const hold = (ids: string[]): MyHold => ({
  holdId: 'h1',
  seats: ids.map((id) => ({ id, row: 'A', number: 1 })),
  expiresAt: '2030-01-01T00:00:00Z',
  pendingOrderId: null,
  pendingPaymentUrl: null,
})

describe('toggleSeat', () => {
  test('adds and removes, and refuses a 9th seat', () => {
    expect(toggleSeat(['a'], 'b')).toEqual({ selected: ['a', 'b'], limitReached: false })
    expect(toggleSeat(['a', 'b'], 'a')).toEqual({ selected: ['b'], limitReached: false })
    const full = Array.from({ length: MAX_SEATS }, (_, i) => `s${i}`)
    const result = toggleSeat(full, 'extra')
    expect(result.limitReached).toBe(true)
    expect(result.selected).toHaveLength(8)
    expect(result.selected).not.toContain('extra')
  })

  test('removing a seat from a full selection is allowed', () => {
    const full = Array.from({ length: MAX_SEATS }, (_, i) => `s${i}`)
    expect(toggleSeat(full, 's0').selected).toHaveLength(7)
  })
})

describe('applyTakenSeats', () => {
  test('drops exactly the taken seats', () => {
    expect(applyTakenSeats(['a', 'b', 'c'], ['b', 'z'])).toEqual({ selected: ['a', 'c'], dropped: ['b'] })
  })
})

describe('holdStillMine', () => {
  test('is true with no hold or no relevant changes', () => {
    expect(holdStillMine(null, [{ id: 'a', state: 'available' }])).toBe(true)
    expect(holdStillMine(hold(['a']), [{ id: 'x', state: 'available' }])).toBe(true)
    expect(holdStillMine(hold(['a']), [{ id: 'a', state: 'held' }])).toBe(true)
  })

  test('is false when one of my seats becomes available', () => {
    expect(
      holdStillMine(hold(['a', 'b']), [
        { id: 'b', state: 'available' },
        { id: 'q', state: 'held' },
      ]),
    ).toBe(false)
  })
})
