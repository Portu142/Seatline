// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { locale, t } from '../i18n'
import { es } from '../i18n/es'
import { ApiError } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import { formatDay, formatShortDate, formatTime, localDate } from '../lib/dates'
import { purchaseApi, type Order } from '../lib/purchase'
import type { Ticket } from '../lib/tickets'
import { OrderPage } from './OrderPage'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

let container: HTMLDivElement
let root: Root

beforeEach(() => {
  // jsdom has no modal dialogs: open/close just toggle the attribute.
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute('open', '')
  }
  HTMLDialogElement.prototype.close = function () {
    this.removeAttribute('open')
  }
  container = document.createElement('div')
  document.body.append(container)
  root = createRoot(container)
})

afterEach(() => {
  act(() => root.unmount())
  container.remove()
  vi.restoreAllMocks()
})

const paid: Order = {
  id: 'o1',
  status: 'Paid',
  amount: 15.75,
  currency: 'EUR',
  screening: { id: 's1', movieTitle: 'Movie', startsAt: '2026-12-20T18:00:00Z', endsAt: '2026-12-20T20:00:00Z' },
  seats: [
    { id: 'b', row: 'G', number: 9 },
    { id: 'a', row: 'G', number: 8 },
  ],
  refundReason: null,
  cancellableUntil: '2026-12-20T16:00:00Z',
}

function renderOrder(data: Order, tickets: Ticket[] = []) {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })
  client.setQueryData(queryKeys.order('o1'), data)
  client.setQueryData(queryKeys.tickets, tickets)
  client.setQueryData(queryKeys.orderEmail('o1'), { status: 'Sent' })
  act(() =>
    root.render(
      <QueryClientProvider client={client}>
        <MemoryRouter initialEntries={['/orders/o1']}>
          <Routes>
            <Route path="/orders/:id" element={<OrderPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    ),
  )
  return client
}

const deadline = t.order.cancelUntil(formatDay(localDate(paid.cancellableUntil!)), formatTime(paid.cancellableUntil!))

const button = (label: string) =>
  [...document.querySelectorAll('button')].find((b) => b.textContent === label) as HTMLButtonElement | undefined

async function click(el: HTMLElement | undefined) {
  await act(async () => {
    el?.click()
  })
}

describe('the hall of the purchase', () => {
  test('is next to the date and the time', () => {
    renderOrder({ ...paid, screening: { ...paid.screening, hallName: 'Hall 3' } })
    const terms = [...container.querySelectorAll('dt')]
    expect(terms.find((dt) => dt.textContent === t.halls.label)?.nextElementSibling?.textContent).toBe('Hall 3')
  })

  test('is left out when an older API does not say it', () => {
    renderOrder(paid)
    expect([...container.querySelectorAll('dt')].map((dt) => dt.textContent)).not.toContain(t.halls.label)
  })
})

describe('the tickets of the purchase', () => {
  test('have no link back to the purchase they are already on', () => {
    renderOrder(paid, [
      {
        id: 't1',
        orderId: 'o1',
        orderPaidAt: '2026-12-01T10:00:00Z',
        status: 'Valid',
        row: 'G',
        number: 8,
        screening: { ...paid.screening, hallName: 'Hall 1' },
      },
    ])
    expect(container.textContent).toContain(t.tickets.seat('G', 8))
    expect(container.querySelector('a[href="/orders/o1"]')).toBeNull()
    expect(container.textContent).not.toContain(t.tickets.viewPurchase)
  })

  test('the order page explains a box office cancel', () => {
    renderOrder({ ...paid, status: 'Refunded', refundReason: 'box_office_cancelled', cancellableUntil: null })
    expect(container.textContent).toContain(t.order.refundReasons.box_office_cancelled)
  })
})

describe('cancelling a purchase', () => {
  test('no cancel button or deadline when the order cannot be cancelled', () => {
    renderOrder({ ...paid, cancellableUntil: null })
    expect(button(t.order.cancel)).toBeUndefined()
    expect(container.textContent).not.toContain(deadline)
  })

  test('a cancellable order shows the deadline and the button', () => {
    renderOrder(paid)
    expect(container.textContent).toContain(deadline)
    expect(button(t.order.cancel)).toBeDefined()
  })

  test('the dialog shows the amount and seats; confirming cancels once and shows the refund', async () => {
    const cancel = vi
      .spyOn(purchaseApi, 'cancelOrder')
      .mockResolvedValue({ ...paid, status: 'Refunded', refundReason: 'customer_cancelled', cancellableUntil: null })
    renderOrder(paid)
    await click(button(t.order.cancel))
    const dialog = document.querySelector('dialog')!
    expect(dialog.textContent).toMatch(/15[.,]75/)
    expect(dialog.textContent).toContain('G8, G9')
    expect(dialog.textContent).toContain(t.order.cancelDialog.warning)

    await click(button(t.order.cancelDialog.confirm))
    expect(cancel).toHaveBeenCalledTimes(1)
    expect(container.textContent).toContain(t.order.refundReasons.customer_cancelled)
    expect(container.textContent).toContain(t.order.refunded)
  })

  test.each(['not_paid', 'confirming', 'too_late', 'ticket_used', 'already_cancelled', 'screening_cancelled'] as const)(
    'a %s refusal is explained inside the dialog',
    async (reason) => {
      vi.spyOn(console, 'error').mockImplementation(() => {})
      vi.spyOn(purchaseApi, 'cancelOrder').mockRejectedValue(
        new ApiError(409, 'Order cannot be cancelled.', { title: 'Order cannot be cancelled.', reason }),
      )
      renderOrder(paid)
      await click(button(t.order.cancel))
      await click(button(t.order.cancelDialog.confirm))
      const dialog = document.querySelector('dialog')!
      expect(dialog.textContent).toContain(t.order.cancelRefusals[reason])
    },
  )

  test('too_late reads as the two-hour rule', async () => {
    expect(t.order.cancelRefusals.too_late).toContain('2 hours')
  })

  test('a rate limit says to wait', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.spyOn(purchaseApi, 'cancelOrder').mockRejectedValue(new ApiError(429, 'Too Many Requests'))
    renderOrder(paid)
    await click(button(t.order.cancel))
    await click(button(t.order.cancelDialog.confirm))
    expect(document.querySelector('dialog')!.textContent).toContain(t.errors.tooMany)
  })

  test('the refusal stays visible when the refetched order is no longer cancellable', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.spyOn(purchaseApi, 'cancelOrder').mockRejectedValue(
      new ApiError(409, 'Order cannot be cancelled.', { reason: 'too_late' }),
    )
    const reload = vi.spyOn(purchaseApi, 'order').mockResolvedValue({ ...paid, cancellableUntil: null })
    renderOrder(paid)
    await click(button(t.order.cancel))
    await click(button(t.order.cancelDialog.confirm))
    // The rejection, the order refetch and the re-render settle on react-query's own timers: wait for each.
    await act(async () => {
      await vi.waitFor(() => expect(reload).toHaveBeenCalled())
      await vi.waitFor(() => expect(button(t.order.cancel)).toBeUndefined())
    })
    expect(document.querySelector('dialog')!.textContent).toContain(t.order.cancelRefusals.too_late)
  })

  test('a successful cancel reloads the tickets', async () => {
    vi.spyOn(purchaseApi, 'cancelOrder').mockResolvedValue({
      ...paid,
      status: 'Refunded',
      refundReason: 'customer_cancelled',
    })
    const client = renderOrder(paid)
    const invalidate = vi.spyOn(client, 'invalidateQueries')
    await click(button(t.order.cancel))
    await click(button(t.order.cancelDialog.confirm))
    expect(invalidate).toHaveBeenCalledWith({ queryKey: queryKeys.tickets })
  })

  describe('after a cancel that answers Refunding', () => {
    const refunding: Order = {
      ...paid,
      status: 'Refunding',
      refundReason: 'customer_cancelled',
      cancellableUntil: null,
    }

    const advance = (ms: number) =>
      act(async () => {
        await vi.advanceTimersByTimeAsync(ms)
      })

    beforeEach(() =>
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] }),
    )
    afterEach(() => vi.useRealTimers())

    async function cancelAfterAMinute() {
      renderOrder(paid)
      // The page has been open longer than the polling window when the customer cancels.
      await advance(61_000)
      await click(button(t.order.cancel))
      await click(button(t.order.cancelDialog.confirm))
    }

    test('polling restarts and the refunded state shows once it lands', async () => {
      vi.spyOn(purchaseApi, 'cancelOrder').mockResolvedValue(refunding)
      const poll = vi.spyOn(purchaseApi, 'order').mockResolvedValue({ ...refunding, status: 'Refunded' })
      await cancelAfterAMinute()

      expect(container.textContent).toContain(t.order.refunding)
      expect(container.textContent).not.toContain(t.order.stillConfirming)
      expect(container.textContent).not.toContain(t.order.stillRefunding)

      await advance(2_500)
      expect(poll).toHaveBeenCalled()
      expect(container.textContent).toContain(t.order.refunded)
      expect(container.textContent).toContain(t.order.refundReasons.customer_cancelled)
    })

    test('when the window passes still refunding, it says so and never "still confirming"', async () => {
      vi.spyOn(purchaseApi, 'cancelOrder').mockResolvedValue(refunding)
      const poll = vi.spyOn(purchaseApi, 'order').mockResolvedValue(refunding)
      await cancelAfterAMinute()
      await advance(30_000)
      expect(poll.mock.calls.length).toBeGreaterThan(5) // still polling well past the old, mount-based limit
      expect(container.textContent).toContain(t.order.refunding)

      await advance(35_000)
      expect(container.textContent).toContain(t.order.stillRefunding)
      expect(container.textContent).not.toContain(t.order.stillConfirming)
    })
  })

  test('the buttons are disabled while the request is pending', async () => {
    vi.spyOn(purchaseApi, 'cancelOrder').mockReturnValue(new Promise(() => {}))
    renderOrder(paid)
    await click(button(t.order.cancel))
    await click(button(t.order.cancelDialog.confirm))
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10))
    })
    expect(button(t.order.cancelDialog.working)?.disabled).toBe(true)
    expect(button(t.order.cancelDialog.keep)?.disabled).toBe(true)
  })

  test('the Spanish copy is the natural one', () => {
    expect(es.order.cancel).toBe('Cancelar compra')
    expect(es.order.cancelRefusals.too_late).toContain('2 horas antes de la sesión')
    expect(es.order.cancelRefusals.confirming).toContain('Inténtalo de nuevo')
    expect(es.order.refundReasons.customer_cancelled).toBe('Has cancelado esta compra. Te hemos devuelto el dinero.')
  })
})

const partlyRefunded: Order = {
  ...paid,
  amount: 23.63,
  tickets: [
    { id: 'tg8', seatId: 'a', row: 'G', number: 8, status: 'Valid', price: 7.88 },
    { id: 'tg9', seatId: 'b', row: 'G', number: 9, status: 'Valid', price: 7.87 },
    { id: 'tg10', seatId: 'c', row: 'G', number: 10, status: 'Cancelled', price: 7.88 },
  ],
  refunds: [
    {
      id: 'r1',
      createdAt: '2026-12-02T10:30:00Z',
      amount: 7.88,
      status: 'Refunded',
      reason: 'customer_cancelled',
      seats: [{ row: 'G', number: 10 }],
    },
  ],
}

const eur = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })
const money = (amount: number) => eur.format(amount)

const checkboxes = () => [...document.querySelectorAll<HTMLInputElement>('dialog input[type="checkbox"]')]
const labelOf = (box: HTMLInputElement) => box.closest('label')?.textContent
const box = (seat: string) => checkboxes().find((b) => labelOf(b)?.startsWith(seat))!
const dialogText = () => document.querySelector('dialog')!.textContent ?? ''

describe('choosing the seats to cancel', () => {
  test('the dialog lists the valid seats ticked and the refund follows the selection', async () => {
    renderOrder(partlyRefunded)
    await click(button(t.order.cancel))
    const dialog = document.querySelector('dialog')!
    expect(dialog.querySelector('fieldset legend')?.textContent).toBe(t.order.cancelDialog.legend)
    expect(checkboxes()).toHaveLength(2)
    expect(labelOf(box('G8'))).toBe(t.order.cancelDialog.seatOption('G8', money(7.88)))
    expect(labelOf(box('G9'))).toBe(t.order.cancelDialog.seatOption('G9', money(7.87)))
    expect(checkboxes().every((b) => b.checked)).toBe(true)
    expect(dialogText()).toContain(t.order.cancelDialog.refund(money(15.75)))

    await click(box('G9'))
    expect(dialogText()).toContain(t.order.cancelDialog.refund(money(7.88)))

    await click(box('G8'))
    expect(button(t.order.cancelDialog.confirm)?.disabled).toBe(true)
  })

  test('with no seat ticked the confirm button does nothing and no empty list is ever sent', async () => {
    const cancel = vi.spyOn(purchaseApi, 'cancelOrder').mockResolvedValue(partlyRefunded)
    renderOrder(partlyRefunded)
    await click(button(t.order.cancel))
    await click(box('G8'))
    await click(box('G9'))
    await click(button(t.order.cancelDialog.confirm))
    expect(cancel).not.toHaveBeenCalled()
  })

  test('a seat cancelled elsewhere while the dialog is open never leaves an empty selection', async () => {
    const cancel = vi.spyOn(purchaseApi, 'cancelOrder').mockResolvedValue(partlyRefunded)
    const client = renderOrder(partlyRefunded)
    await click(button(t.order.cancel))
    await click(box('G9'))
    // The refetch arrives: G8, the only ticked seat, is already cancelled.
    await act(async () => {
      client.setQueryData(queryKeys.order('o1'), {
        ...partlyRefunded,
        tickets: partlyRefunded.tickets!.map((ticket) =>
          ticket.id === 'tg8' ? { ...ticket, status: 'Cancelled' } : ticket,
        ),
      })
    })
    await act(async () => {
      await vi.waitFor(() => expect(button(t.order.cancelDialog.confirm)?.disabled).toBe(true))
    })
    await click(button(t.order.cancelDialog.confirm))
    expect(cancel).not.toHaveBeenCalled()
  })

  test('confirming sends the ticked seats', async () => {
    const cancel = vi.spyOn(purchaseApi, 'cancelOrder').mockResolvedValue(partlyRefunded)
    renderOrder(partlyRefunded)
    await click(button(t.order.cancel))
    await click(box('G9'))
    await click(button(t.order.cancelDialog.confirm))
    expect(cancel).toHaveBeenCalledWith('o1', ['tg8'])
  })

  test('already_cancelled reads naturally and reloads the order', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.spyOn(purchaseApi, 'cancelOrder').mockRejectedValue(
      new ApiError(409, 'Order cannot be cancelled.', { reason: 'already_cancelled' }),
    )
    const reload = vi.spyOn(purchaseApi, 'order').mockResolvedValue(partlyRefunded)
    renderOrder(partlyRefunded)
    await click(button(t.order.cancel))
    await click(button(t.order.cancelDialog.confirm))
    expect(document.querySelector('dialog [role="alert"]')?.textContent).toBe(t.order.cancelRefusals.already_cancelled)
    await act(async () => {
      await vi.waitFor(() => expect(reload).toHaveBeenCalled())
    })
  })

  test('reopening after a partial cancel lists only the remaining seats', async () => {
    const afterCancel: Order = {
      ...partlyRefunded,
      tickets: partlyRefunded.tickets!.map((ticket) =>
        ticket.id === 'tg8' ? { ...ticket, status: 'Cancelled' } : ticket,
      ),
      refunds: [
        ...partlyRefunded.refunds!,
        {
          id: 'r2',
          createdAt: '2026-12-02T11:00:00Z',
          amount: 7.88,
          status: 'Refunded',
          reason: 'customer_cancelled',
          seats: [{ row: 'G', number: 8 }],
        },
      ],
    }
    vi.spyOn(purchaseApi, 'cancelOrder').mockResolvedValue(afterCancel)
    renderOrder(partlyRefunded)
    await click(button(t.order.cancel))
    await click(box('G9'))
    await click(button(t.order.cancelDialog.confirm))
    expect(document.querySelector('dialog')).toBeNull()

    await click(button(t.order.cancel))
    expect(checkboxes()).toHaveLength(1)
    expect(labelOf(checkboxes()[0])).toBe(t.order.cancelDialog.seatOption('G9', money(7.87)))
    expect(checkboxes()[0].checked).toBe(true)
    expect(dialogText()).toContain(t.order.cancelDialog.refund(money(7.87)))
  })
})

describe('the refunds list', () => {
  const date = (iso: string) => `${formatShortDate(iso)}, ${formatTime(iso)}`

  test('a partly refunded order lists its refunds', () => {
    renderOrder(partlyRefunded)
    expect(container.querySelector('#order-refunds-heading')?.textContent).toBe(t.order.refunds.heading)
    const row = container.querySelector('#order-refunds-heading + ul li')!
    expect(row.textContent).toContain(t.order.refunds.row(date('2026-12-02T10:30:00Z'), 'G10', money(7.88)))
    expect(row.textContent).toContain(t.order.refunds.done)
    expect(row.textContent).toContain(t.order.refunds.reasons.customer_cancelled)
  })

  test('a pending refund says it is on its way; a refund with no seats leaves them out', () => {
    renderOrder({
      ...partlyRefunded,
      refunds: [
        {
          id: 'r3',
          createdAt: '2026-12-02T10:30:00Z',
          amount: 5,
          status: 'Pending',
          reason: 'duplicate_payment',
          seats: [],
        },
      ],
    })
    const row = container.querySelector('#order-refunds-heading + ul li')!
    expect(row.textContent).toContain(t.order.refunds.row(date('2026-12-02T10:30:00Z'), null, money(5)))
    expect(row.textContent).toContain(t.order.refunds.pending)
    expect(row.textContent).toContain(t.order.refunds.reasons.duplicate_payment)
  })

  test('a refund whose reason has no copy shows no dangling separator', () => {
    renderOrder({
      ...partlyRefunded,
      refunds: [{ ...partlyRefunded.refunds![0], reason: 'unknown' }],
    })
    const detail = container.querySelector('#order-refunds-heading + ul li p:nth-of-type(2)')!
    expect(detail.textContent).toBe(t.order.refunds.done)
    expect(container.textContent).not.toContain('undefined')
  })

  test('a Refunded order shows the list too', () => {
    renderOrder({ ...partlyRefunded, status: 'Refunded', refundReason: 'customer_cancelled', cancellableUntil: null })
    expect(container.textContent).toContain(t.order.refunds.heading)
    expect(container.textContent).toContain(t.order.refunds.row(date('2026-12-02T10:30:00Z'), 'G10', money(7.88)))
  })

  test('no refunds, no heading', () => {
    renderOrder(paid)
    expect(container.textContent).not.toContain(t.order.refunds.heading)
  })

  describe('while a refund is pending', () => {
    beforeEach(() =>
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] }),
    )
    afterEach(() => vi.useRealTimers())

    test('a pending refund keeps the order refreshing', async () => {
      const pending: Order = {
        ...partlyRefunded,
        refunds: [{ ...partlyRefunded.refunds![0], status: 'Pending' }],
      }
      const poll = vi.spyOn(purchaseApi, 'order').mockResolvedValue({ ...pending, refunds: partlyRefunded.refunds })
      renderOrder(pending)
      expect(poll).not.toHaveBeenCalled()
      await act(async () => {
        await vi.advanceTimersByTimeAsync(2_100)
      })
      expect(poll).toHaveBeenCalled()
      expect(container.textContent).toContain(t.order.refunds.done)
    })
  })
})
