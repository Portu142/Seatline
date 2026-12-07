import { describe, expect, test } from 'vitest'
import { formatCountdown, remainingSeconds, serverOffsetMs } from './countdown'

describe('formatCountdown', () => {
  test('pads seconds', () => {
    expect(formatCountdown(605)).toBe('10:05')
    expect(formatCountdown(5)).toBe('0:05')
    expect(formatCountdown(0)).toBe('0:00')
  })
})

describe('remainingSeconds', () => {
  const expires = '2030-01-01T00:10:00Z'
  const start = Date.parse('2030-01-01T00:00:00Z')

  test('counts down to expiry', () => {
    expect(remainingSeconds(expires, start)).toBe(600)
  })

  test('never goes below zero', () => {
    expect(remainingSeconds(expires, start + 3_600_000)).toBe(0)
  })

  test('is clamped to the maximum when the clock is behind the server', () => {
    expect(remainingSeconds(expires, start - 2_000)).toBe(600)
  })

  test('applies the server offset to the local clock', () => {
    // The local clock is 3 s behind the server: the real time left is 3 s less than it looks.
    expect(remainingSeconds(expires, start + 100_000, 3_000)).toBe(497)
  })
})

describe('serverOffsetMs', () => {
  test('is how far the server clock is ahead of the local one', () => {
    const received = Date.parse('2030-01-01T00:00:00Z')
    expect(serverOffsetMs('2030-01-01T00:00:03Z', received)).toBe(3_000)
    expect(serverOffsetMs('2029-12-31T23:59:58Z', received)).toBe(-2_000)
  })
})
