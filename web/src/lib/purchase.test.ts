import { afterEach, expect, test, vi } from 'vitest'
import { ApiError } from './api'
import { cancelRefusal, purchaseApi } from './purchase'

afterEach(() => {
  vi.unstubAllGlobals()
})

function stubFetch() {
  const fetchMock = vi.fn(
    async () => new Response(JSON.stringify({ orderId: 'o1', paymentUrl: '/pay' }), { status: 200 }),
  )
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

function sentBody(fetchMock: ReturnType<typeof stubFetch>): Record<string, unknown> {
  const call = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
  return JSON.parse(String(call[1].body)) as Record<string, unknown>
}

test('checkout posts the language, the chosen types and the accepted coupon', async () => {
  const fetchMock = stubFetch()
  await purchaseApi.checkout('h1', 'en', {
    seats: [{ seatId: 's1', ticketTypeId: 'reduced' }],
    couponCode: 'ESTRENO10',
  })
  const call = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
  expect(call[0]).toContain('/api/holds/h1/checkout')
  expect(call[1].method).toBe('POST')
  expect(sentBody(fetchMock)).toEqual({
    language: 'en',
    seats: [{ seatId: 's1', ticketTypeId: 'reduced' }],
    couponCode: 'ESTRENO10',
  })
})

test('checkout leaves the coupon out when it was not accepted', async () => {
  const fetchMock = stubFetch()
  await purchaseApi.checkout('h1', 'es', { seats: [{ seatId: 's1', ticketTypeId: 'general' }], couponCode: null })
  expect(sentBody(fetchMock)).toEqual({ language: 'es', seats: [{ seatId: 's1', ticketTypeId: 'general' }] })
})

test('checkout with no selection posts only the language', async () => {
  const fetchMock = stubFetch()
  await purchaseApi.checkout('h1', 'en')
  expect(sentBody(fetchMock)).toEqual({ language: 'en' })
})

test('cancelOrder posts to the order cancel endpoint', async () => {
  const fetchMock = stubFetch()
  await purchaseApi.cancelOrder('o1')
  const call = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
  expect(call[0]).toContain('/api/orders/o1/cancel')
  expect(call[1].method).toBe('POST')
})

test('cancelOrder posts the chosen tickets', async () => {
  const fetchMock = stubFetch()
  await purchaseApi.cancelOrder('o1', ['t1'])
  expect(sentBody(fetchMock)).toEqual({ ticketIds: ['t1'] })
})

test('cancelOrder without tickets posts no body', async () => {
  const fetchMock = stubFetch()
  await purchaseApi.cancelOrder('o1')
  const call = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
  expect(call[1].body).toBeUndefined()
})

test('cancelRefusal reads the reason of a cancel conflict and nothing else', () => {
  const problem = (reason: unknown) => new ApiError(409, 'Order cannot be cancelled.', { reason })
  for (const reason of [
    'not_paid',
    'confirming',
    'too_late',
    'ticket_used',
    'already_cancelled',
    'screening_cancelled',
  ]) {
    expect(cancelRefusal(problem(reason))).toBe(reason)
  }
  expect(cancelRefusal(problem('something_new'))).toBeNull()
  expect(cancelRefusal(new ApiError(409, 'Order cannot be cancelled.'))).toBeNull()
  expect(cancelRefusal(new ApiError(429, 'Too many'))).toBeNull()
  expect(cancelRefusal(new Error('x'))).toBeNull()
})
