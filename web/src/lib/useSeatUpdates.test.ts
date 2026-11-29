import { describe, expect, test } from 'vitest'
import { firstStartDelayMs } from './useSeatUpdates'

describe('firstStartDelayMs', () => {
  test('backs off 2 s, 5 s, 10 s, then retries every 30 s', () => {
    expect([0, 1, 2, 3, 4, 50].map(firstStartDelayMs)).toEqual([2_000, 5_000, 10_000, 30_000, 30_000, 30_000])
  })
})
