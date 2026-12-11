import { afterEach, describe, expect, test, vi } from 'vitest'
import { ApiError, API_URL } from './api'
import { adminCancelRefusal, adminOrdersApi } from './adminOrders'

afterEach(() => vi.unstubAllGlobals())

function stubFetch(body: unknown) {
  const fetchMock = vi
    .fn()
    .mockResolvedValue(
      new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }),
    )
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

describe('adminOrdersApi', () => {
  test('search is a GET with the email encoded', async () => {
    const fetchMock = stubFetch({ customer: null, orders: [] })
    await expect(adminOrdersApi.search('a+b@seatline.dev')).resolves.toEqual({ customer: null, orders: [] })
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit | undefined]
    expect(url).toBe(`${API_URL}/api/admin/orders?email=a%2Bb%40seatline.dev`)
    expect(init?.method ?? 'GET').toBe('GET')
  })

  test('cancel is a POST to the order', async () => {
    const fetchMock = stubFetch({ id: 'o1' })
    await adminOrdersApi.cancel('o1')
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit]
    expect(url).toBe(`${API_URL}/api/admin/orders/o1/cancel`)
    expect(init.method).toBe('POST')
    expect(init.body).toBeUndefined()
  })

  test('cancel with seats posts their ids', async () => {
    const fetchMock = stubFetch({ id: 'o1' })
    await adminOrdersApi.cancel('o1', ['t1'])
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit]
    expect(url).toBe(`${API_URL}/api/admin/orders/o1/cancel`)
    expect(init.method).toBe('POST')
    expect(init.body).toBe('{"ticketIds":["t1"]}')
  })
})

describe('adminCancelRefusal', () => {
  test.each(['not_paid', 'confirming', 'ticket_used', 'screening_cancelled', 'screening_started', 'already_cancelled'])(
    'accepts %s',
    (reason) => {
      expect(adminCancelRefusal(new ApiError(409, 'Order cannot be cancelled.', { reason }))).toBe(reason)
    },
  )

  test('nothing else', () => {
    expect(adminCancelRefusal(new ApiError(409, 'x', { reason: 'too_late' }))).toBeNull()
    expect(adminCancelRefusal(new ApiError(409, 'x', { reason: 7 }))).toBeNull()
    expect(adminCancelRefusal(new ApiError(409, 'x'))).toBeNull()
    expect(adminCancelRefusal(new Error('boom'))).toBeNull()
    expect(adminCancelRefusal(null)).toBeNull()
  })
})
