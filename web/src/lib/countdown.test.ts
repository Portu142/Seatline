import { describe, expect, test } from 'vitest'
import { formatCountdown, remainingSeconds } from './countdown'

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
})
