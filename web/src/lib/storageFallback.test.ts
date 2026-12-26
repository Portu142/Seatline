import { expect, test } from 'vitest'
import { mendStorage } from './storageFallback'

const denied = () => {
  throw new DOMException('denied', 'SecurityError')
}

test('a blocked storage is replaced with one that lasts as long as the page', () => {
  const page = Object.defineProperty({ sessionStorage: 'its own' }, 'localStorage', {
    get: denied,
    configurable: true,
  }) as unknown as Window
  mendStorage(page)
  page.localStorage.setItem('a', '1')
  expect([page.localStorage.getItem('a'), page.localStorage.getItem('b'), page.localStorage.length]).toEqual([
    '1',
    null,
    1,
  ])
  page.localStorage.removeItem('a')
  expect(page.localStorage.getItem('a')).toBeNull()
  // The one that works stays.
  expect(page.sessionStorage).toBe('its own')
})
