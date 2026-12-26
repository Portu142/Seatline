// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { AuthContext, type AuthContextValue } from '../auth/context'
import { t } from '../i18n'
import { demoApi, type DemoStatus } from '../lib/demo'
import { mountAdmin } from '../pages/admin/adminTestKit'
import { DemoStrip } from './DemoStrip'
import { Layout } from './Layout'

// Local time, so the sentence reads the same in any time zone.
const nextResetAt = new Date(2099, 11, 23, 14, 5).toISOString()
const demo = (over: Partial<DemoStatus> = {}): DemoStatus => ({
  publicDemo: true,
  resetEveryHours: 24,
  nextResetAt,
  ...over,
})

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function settle() {
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
}

async function strip(status: DemoStatus) {
  vi.spyOn(demoApi, 'status').mockResolvedValue(status)
  kit.render(<DemoStrip />)
  await settle()
  return kit.container.textContent
}

describe('DemoStrip', () => {
  test('says the demo resets every day and when', async () => {
    expect(await strip(demo())).toBe(
      'Public demo: try anything you like. Everything resets every day. Next reset: 23 Dec, 14:05.',
    )
  })

  test('says other intervals in hours', async () => {
    expect(await strip(demo({ resetEveryHours: 12 }))).toBe(
      'Public demo: try anything you like. Everything resets every 12 hours. Next reset: 23 Dec, 14:05.',
    )
  })

  test('says "every hour" for one hour', async () => {
    expect(await strip(demo({ resetEveryHours: 1 }))).toContain('Everything resets every hour.')
  })

  test.each([
    ['unknown', null],
    ['in the past', new Date(2020, 0, 1).toISOString()],
  ])('keeps only the first two sentences when the next reset is %s', async (_, next) => {
    expect(await strip(demo({ nextResetAt: next }))).toBe(
      'Public demo: try anything you like. Everything resets every day.',
    )
  })

  test('renders nothing when the mode is off', async () => {
    await strip({ publicDemo: false, resetEveryHours: null, nextResetAt: null })
    expect(kit.container.innerHTML).toBe('')
  })

  test('renders nothing while loading', () => {
    vi.spyOn(demoApi, 'status').mockReturnValue(new Promise(() => {}))
    kit.render(<DemoStrip />)
    expect(kit.container.innerHTML).toBe('')
  })

  test('renders nothing when the request fails', async () => {
    vi.spyOn(demoApi, 'status').mockRejectedValue(new TypeError('Failed to fetch'))
    kit.render(<DemoStrip />)
    await settle()
    expect(kit.container.innerHTML).toBe('')
  })
})

test('the layout puts the strip, a labelled region, above the header and keeps the skip link first', async () => {
  vi.spyOn(demoApi, 'status').mockResolvedValue(demo())
  const visitor: AuthContextValue = {
    status: 'anonymous',
    user: null,
    login: vi.fn(),
    logout: vi.fn(),
    retry: async () => {},
    hasRole: () => false,
  }
  kit.render(
    <AuthContext.Provider value={visitor}>
      <MemoryRouter>
        <Layout />
      </MemoryRouter>
    </AuthContext.Provider>,
  )
  await settle()

  const region = kit.container.querySelector(`section[aria-label="${t.demo.label}"]`)!
  expect(t.demo.label).toBe('Public demo')
  expect(region).not.toBeNull()
  expect(region.compareDocumentPosition(kit.container.querySelector('header')!)).toBe(Node.DOCUMENT_POSITION_FOLLOWING)
  const first = kit.container.querySelector('a[href], button, input, select, textarea, [tabindex]')
  expect(first?.textContent).toBe(t.layout.skipToContent)
})
