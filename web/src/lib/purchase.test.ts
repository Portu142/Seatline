import { afterEach, expect, test, vi } from 'vitest'
import { purchaseApi } from './purchase'

afterEach(() => {
  vi.unstubAllGlobals()
})

function stubFetch() {
  const fetchMock = vi.fn(async () => new Response(JSON.stringify({ orderId: 'o1', paymentUrl: '/pay' }), { status: 200 }))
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
