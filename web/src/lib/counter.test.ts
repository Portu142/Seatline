import { afterEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { ApiError, tokens } from './api'
import { counterApi, counterFailure, isValidEmail } from './counter'

afterEach(() => {
  vi.unstubAllGlobals()
})

function stubFetch(body: unknown = {}, status = 200) {
  const fetchMock = vi.fn(async () => new Response(JSON.stringify(body), { status }))
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

const call = (fetchMock: ReturnType<typeof stubFetch>) => fetchMock.mock.calls[0] as unknown as [string, RequestInit]

test('quote posts the hold, the chosen types and the coupon to the counter quote endpoint', async () => {
  const fetchMock = stubFetch({ total: 8 })
  await counterApi.quote({ holdId: 'h1', seats: [{ seatId: 's1', ticketTypeId: 'reduced' }], couponCode: 'ESTRENO10' })
  const [url, init] = call(fetchMock)
  expect(url).toContain('/api/admin/counter-sales/quote')
  expect(init.method).toBe('POST')
  expect(JSON.parse(String(init.body))).toEqual({
    holdId: 'h1',
    seats: [{ seatId: 's1', ticketTypeId: 'reduced' }],
    couponCode: 'ESTRENO10',
  })
})

test('sell posts the sale and returns the created order', async () => {
  const sale = { orderId: 'o1', code: 'ABCD1234', total: 17, seats: [{ row: 'J', number: 14 }] }
  const fetchMock = stubFetch(sale, 201)
  const result = await counterApi.sell({
    holdId: 'h1',
    paymentMethod: 'cash',
    email: 'ana@seatline.dev',
    language: 'es',
  })
  const [url, init] = call(fetchMock)
  expect(url).toMatch(/\/api\/admin\/counter-sales$/)
  expect(JSON.parse(String(init.body))).toEqual({
    holdId: 'h1',
    paymentMethod: 'cash',
    email: 'ana@seatline.dev',
    language: 'es',
  })
  expect(result).toEqual(sale)
})

test('the tickets PDF lives under the admin orders', () => {
  expect(counterApi.ticketsPdfUrl('o1')).toBe('/api/admin/orders/o1/tickets.pdf')
})

test('an empty email is fine; a malformed one is not', () => {
  expect(isValidEmail('')).toBe(true)
  expect(isValidEmail('  ')).toBe(true)
  expect(isValidEmail('ana@seatline.dev')).toBe(true)
  expect(isValidEmail('ana@')).toBe(false)
  expect(isValidEmail('ana seatline.dev')).toBe(false)
})

test('a coupon rejection reuses the online coupon messages and drops the coupon', () => {
  const failure = counterFailure(new ApiError(409, 'x', { title: 'Coupon not accepted.', reason: 'exhausted' }))
  expect(failure.notice).toBe(t.pricing.rejection.exhausted)
  expect(failure.dropCoupon).toBe(true)
})

test('seats taken refreshes the map; a vanished hold says so', () => {
  const taken = counterFailure(new ApiError(409, 'x', { title: 'Seats not available.' }))
  expect(taken.notice).toBe(t.sell.seatsTaken)
  expect(taken.refreshMap).toBe(true)
  expect(counterFailure(new ApiError(404, 'x', { title: 'Hold not found.' })).holdGone).toBe(true)
})

test('a closed screening says why, started or cancelled', () => {
  expect(
    counterFailure(new ApiError(409, 'x', { title: 'Screening is not on sale.', reason: 'screening_started' })).notice,
  ).toBe(t.sell.started)
  expect(
    counterFailure(new ApiError(409, 'x', { title: 'Screening is not on sale.', reason: 'screening_cancelled' }))
      .notice,
  ).toBe(t.screening.cancelled)
})

test('an unavailable ticket type (400 here) refreshes the types; anything else is the generic failure', () => {
  const type = counterFailure(new ApiError(400, 'x', { title: 'Invalid counter sale.', field: 'ticketType' }))
  expect(type.notice).toBe(t.sell.invalid)
  expect(counterFailure(new ApiError(500, 'boom')).notice).toBe(t.sell.failed)
  expect(counterFailure(new TypeError('Failed to fetch')).notice).toBe(t.sell.failed)
})

test('the tickets PDF is fetched with the admin bearer token', async () => {
  vi.stubGlobal('localStorage', { getItem: () => null, setItem: () => {}, removeItem: () => {} })
  tokens.store({
    accessToken: 'admin-token',
    accessTokenExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
    refreshToken: 'r',
    refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
    user: { id: 'u', email: 'a@x.dev', displayName: 'A', roles: ['admin'] },
  })
  const fetchMock = vi.fn(async () => new Response('%PDF', { status: 200 }))
  vi.stubGlobal('fetch', fetchMock)
  await counterApi.ticketsPdf('o1')
  const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
  expect(url).toContain('/api/admin/orders/o1/tickets.pdf')
  expect(new Headers(init.headers).get('Authorization')).toBe('Bearer admin-token')
})

test('a sale turned away while the demo resets says so', () => {
  expect(counterFailure(new ApiError(503, 'x', { title: 'Demo restarting' })).notice).toBe(t.errors.demoRestarting)
})
