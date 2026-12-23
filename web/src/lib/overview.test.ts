// @vitest-environment jsdom
import { afterEach, expect, test, vi } from 'vitest'
import { tokens } from './api'
import { downloadSalesCsv, overviewApi, overviewKeys, periodRange, pointsDelta, relativeDelta } from './overview'

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.useRealTimers()
})

function signIn() {
  tokens.store({
    accessToken: 'admin-token',
    accessTokenExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
    refreshToken: 'r',
    refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
    user: { id: 'u', email: 'a@x.dev', displayName: 'A', roles: ['admin'] },
  })
}

test('a period ends yesterday and spans whole local days', () => {
  expect(periodRange(7, new Date(2026, 11, 18))).toEqual({ from: '2026-12-11', to: '2026-12-17' })
  expect(periodRange(30, new Date(2026, 11, 18))).toEqual({ from: '2026-11-18', to: '2026-12-17' })
  expect(periodRange(56, new Date(2026, 0, 3, 23, 30))).toEqual({ from: '2025-11-08', to: '2026-01-02' })
})

test('a relative change has no value without a previous figure', () => {
  expect(relativeDelta(120, 100)).toBe(0.2)
  expect(relativeDelta(80, 100)).toBe(-0.2)
  expect(relativeDelta(5, 0)).toBeNull()
})

test('a change of ratios is in points, and has no value when the previous period offered no base', () => {
  expect(pointsDelta(30, 100, 20, 100)).toBe(10)
  expect(pointsDelta(0, 0, 20, 100)).toBe(-20)
  expect(pointsDelta(1, 10, 0, 0)).toBeNull()
})

test('the range asks the overview endpoint and has its own query key', async () => {
  const fetchMock = vi.fn(async () => new Response(JSON.stringify({ from: '2026-12-11' }), { status: 200 }))
  vi.stubGlobal('fetch', fetchMock)
  await overviewApi.range('2026-12-11', '2026-12-17')
  const [url] = fetchMock.mock.calls[0] as unknown as [string]
  expect(url).toMatch(/\/api\/admin\/overview\?from=2026-12-11&to=2026-12-17$/)
  expect(overviewKeys.range('2026-12-11', '2026-12-17')).toEqual(['admin', 'overview', '2026-12-11', '2026-12-17'])
})

test('the seat sales are asked for by hall, or without one, and each has its own query key', async () => {
  const fetchMock = vi.fn(async () => new Response(JSON.stringify({ halls: [], hall: null }), { status: 200 }))
  vi.stubGlobal('fetch', fetchMock)
  await overviewApi.seats('2026-12-11', '2026-12-17')
  await overviewApi.seats('2026-12-11', '2026-12-17', 'h2')
  const urls = fetchMock.mock.calls.map((call) => (call as unknown as [string])[0])
  expect(urls[0]).toMatch(/\/api\/admin\/overview\/seats\?from=2026-12-11&to=2026-12-17$/)
  expect(urls[1]).toMatch(/\/seats\?from=2026-12-11&to=2026-12-17&auditoriumId=h2$/)
  expect(overviewKeys.seats('2026-12-11', '2026-12-17')).not.toEqual(
    overviewKeys.seats('2026-12-11', '2026-12-17', 'h2'),
  )
})

test('the sales CSV is fetched with the bearer token and saved under its period name', async () => {
  vi.useFakeTimers()
  signIn()
  const fetchMock = vi.fn(async () => new Response('Date,Time\r\n', { status: 200 }))
  vi.stubGlobal('fetch', fetchMock)
  const createObjectURL = vi.fn(() => 'blob:csv')
  const revokeObjectURL = vi.fn()
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL, revokeObjectURL }))
  let saved: { href: string; download: string; attached: boolean } | undefined
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    saved = { href: this.href, download: this.download, attached: document.body.contains(this) }
  })

  await downloadSalesCsv('2026-12-11', '2026-12-17')

  const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
  expect(url).toMatch(/\/api\/admin\/sales\.csv\?from=2026-12-11&to=2026-12-17$/)
  expect(new Headers(init.headers).get('Authorization')).toBe('Bearer admin-token')
  expect(saved).toEqual({ href: 'blob:csv', download: 'seatline-sales-2026-12-11_2026-12-17.csv', attached: true })
  expect(document.querySelector('a[download]')).toBeNull()
  expect(revokeObjectURL).not.toHaveBeenCalled()
  vi.runAllTimers()
  expect(revokeObjectURL).toHaveBeenCalledWith('blob:csv')
})

test('a failed CSV download rejects and saves nothing', async () => {
  signIn()
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => new Response('', { status: 500 })),
  )
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
  await expect(downloadSalesCsv('2026-12-11', '2026-12-17')).rejects.toThrow()
  expect(click).not.toHaveBeenCalled()
})
