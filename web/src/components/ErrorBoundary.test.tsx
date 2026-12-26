// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { mountAdmin } from '../pages/admin/adminTestKit'
import { ErrorBoundary } from './ErrorBoundary'

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

function Broken(): never {
  throw new Error('This page breaks.')
}

test('a page that breaks says so, and moving to another one works', () => {
  kit.render(
    <ErrorBoundary resetKey="/a">
      <Broken />
    </ErrorBoundary>,
  )
  expect(kit.container.querySelector('[role="alert"] h1')?.textContent).toBe(t.crash.title)
  expect(kit.container.querySelector('a')?.getAttribute('href')).toBe('/')

  kit.render(
    <ErrorBoundary resetKey="/b">
      <p>Fine</p>
    </ErrorBoundary>,
  )
  expect(kit.container.textContent).toBe('Fine')
})
