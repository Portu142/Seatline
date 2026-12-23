import { expect, test } from 'vitest'

test('loads where there is no window', async () => {
  expect(typeof window).toBe('undefined')
  const { onPopStateFirst } = await import('./popState')
  expect(() => onPopStateFirst(() => {})()).not.toThrow()
})
