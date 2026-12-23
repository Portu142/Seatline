import { expect, test } from 'vitest'
import { shade } from './shade'

test.each([
  [0, 0.06],
  [0.25, 0.2],
  [0.49, 0.3344],
  [0.5, 0.68],
  [0.51, 0.6854],
  [0.75, 0.815],
  [1, 0.95],
])('%d is drawn at %d of the ink, and the scale skips the middle at one half', (ratio, opacity) => {
  expect(shade(ratio)).toBeCloseTo(opacity, 6)
})
