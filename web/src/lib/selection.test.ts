import { afterEach, describe, expect, test, vi } from 'vitest'
import {
  applyTakenSeats,
  clearPayingHold,
  heldOutside,
  holdRanOutOnReturn,
  holdStillMine,
  loadPayingHold,
  markPayingHold,
  MAX_SEATS,
  toggleSeat,
} from './selection'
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

describe('heldOutside', () => {
  test('is false when every held seat is one I know about', () => {
    const known = new Set(['a', 'b'])
    expect(heldOutside(known, [{ id: 'a', state: 'held' }])).toBe(false)
    expect(heldOutside(known, [{ id: 'z', state: 'available' }])).toBe(false)
    expect(heldOutside(known, [{ id: 'z', state: 'sold' }])).toBe(false)
  })

  test('is true when another seat becomes held (maybe my hold from another tab)', () => {
    expect(heldOutside(new Set(['a']), [{ id: 'z', state: 'held' }])).toBe(true)
    expect(heldOutside(new Set(), [{ id: 'z', state: 'held' }])).toBe(true)
  })
})

describe('holdRanOutOnReturn', () => {
  test('is false without a marker (not coming back from paying)', () => {
    expect(holdRanOutOnReturn(null, null)).toBe(false)
    expect(holdRanOutOnReturn(null, hold(['a']))).toBe(false)
  })

  test('is false when the hold being paid is still live', () => {
    expect(holdRanOutOnReturn('h1', hold(['a']))).toBe(false)
  })

  test('is true when the hold is gone or replaced by another one', () => {
    expect(holdRanOutOnReturn('h1', null)).toBe(true)
    expect(holdRanOutOnReturn('h0', hold(['a']))).toBe(true)
  })
})

describe('paying-hold marker', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  test('round-trips through sessionStorage and clears', () => {
    const store = new Map<string, string>()
    vi.stubGlobal('sessionStorage', {
      getItem: (k: string) => store.get(k) ?? null,
      setItem: (k: string, v: string) => store.set(k, v),
      removeItem: (k: string) => store.delete(k),
    })

    expect(loadPayingHold('s1')).toBeNull()
    markPayingHold('s1', 'h1')
    expect(loadPayingHold('s1')).toBe('h1')
    expect(loadPayingHold('s2')).toBeNull()
    clearPayingHold('s1')
    expect(loadPayingHold('s1')).toBeNull()
  })
})
