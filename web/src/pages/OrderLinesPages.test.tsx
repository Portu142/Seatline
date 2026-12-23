// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { ApiError } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatTime, localDate } from '../lib/dates'
import { purchaseApi, type Order } from '../lib/purchase'
import { OrderPage } from './OrderPage'
import { SimulatedPaymentPage } from './SimulatedPaymentPage'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

let container: HTMLDivElement
let root: Root

beforeEach(() => {
  container = document.createElement('div')
  document.body.append(container)
  root = createRoot(container)
})

afterEach(() => {
  act(() => root.unmount())
  container.remove()
  vi.restoreAllMocks()
})

function order(status: Order['status']): Order {
  return {
    id: 'o1',
    status,
    amount: 15.75,
    currency: 'EUR',
    screening: { id: 's1', movieTitle: 'Movie', startsAt: '2026-12-20T18:00:00Z', endsAt: '2026-12-20T20:00:00Z' },
    seats: [
      { id: 'b', row: 'G', number: 9 },
      { id: 'a', row: 'G', number: 8 },
    ],
    refundReason: null,
    discount: 1.75,
    couponCode: 'ESTRENO10',
    lines: [
      { seatId: 'a', row: 'G', number: 8, ticketTypeName: 'General', price: 9, listPrice: 10 },
      { seatId: 'b', row: 'G', number: 9, ticketTypeName: 'Reduced', price: 6.75, listPrice: 7.5 },
    ],
  }
}

function renderAt(path: string, route: string, element: React.ReactNode, data: Order) {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })
  client.setQueryData(queryKeys.order('o1'), data)
  client.setQueryData(queryKeys.tickets, [])
  act(() =>
    root.render(
      <QueryClientProvider client={client}>
        <MemoryRouter initialEntries={[path]}>
          <Routes>
            <Route path={route} element={element} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    ),
  )
}

describe('order and payment pages', () => {
  test('the payment page lists each line and the discount with its code', () => {
    renderAt('/pay/o1', '/pay/:orderId', <SimulatedPaymentPage />, order('Pending'))
    const text = container.textContent ?? ''
    expect(text).toContain('General')
    expect(text).toContain('Reduced')
    expect(text).toMatch(/7[.,]50/)
    expect(text).not.toMatch(/6[.,]75/)
    expect(text).toContain(t.pricing.discountWithCode('ESTRENO10'))
    expect(text).toMatch(/15[.,]75/)
  })

  test('the order page lists each line and the discount with its code', () => {
    renderAt('/orders/o1', '/orders/:id', <OrderPage />, order('Paid'))
    const text = container.textContent ?? ''
    expect(text).toContain('General')
    expect(text).toContain('Reduced')
    expect(text).toMatch(/10[.,]00/)
    expect(text).toMatch(/7[.,]50/)
    expect(text).toContain(t.pricing.discountWithCode('ESTRENO10'))
  })

  test.each([
    ['names the hall next to the time', 'Hall 3', ' · Hall 3'],
    ['leaves the hall out when an older API does not say it', undefined, ''],
  ])('the payment page %s', (_, hallName, shownHall) => {
    const data = order('Pending')
    data.screening.hallName = hallName
    const when = `${formatDay(localDate(data.screening.startsAt))}, ${formatTime(data.screening.startsAt)}`
    renderAt('/pay/o1', '/pay/:orderId', <SimulatedPaymentPage />, data)
    expect([...container.querySelectorAll('p')].map((p) => p.textContent)).toContain(`${when}${shownHall}`)
  })

  test('an older API response without lines still shows the seats', () => {
    const old = { ...order('Pending'), lines: undefined, discount: undefined, couponCode: undefined }
    renderAt('/pay/o1', '/pay/:orderId', <SimulatedPaymentPage />, old)
    expect(container.textContent).toContain('G8, G9')
  })
})

describe('the payment page while the demo resets', () => {
  test.each([
    ['simulatedPay', t.payment.pay('€15.75')],
    ['simulatedCancel', t.payment.cancel],
  ] as const)('%s turned away says so', async (call, label) => {
    vi.spyOn(purchaseApi, call).mockRejectedValue(new ApiError(503, 'x', { title: 'Demo restarting' }))
    renderAt('/pay/o1', '/pay/:orderId', <SimulatedPaymentPage />, order('Pending'))
    await act(async () => {
      const button = [...container.querySelectorAll('button')].find((b) => b.textContent === label)!
      button.click()
      await new Promise((resolve) => setTimeout(resolve, 0))
    })
    expect(container.querySelector('[role="alert"]')?.textContent).toBe(t.errors.demoRestarting)
  })
})
