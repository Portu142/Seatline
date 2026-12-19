// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { adminOrderQueryKeys, adminOrdersApi, type AdminOrder, type AdminOrderSearch } from '../../lib/adminOrders'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { OrdersPage } from './OrdersPage'

const order: AdminOrder = {
  id: 'o1',
  code: 'A1B2C3D4',
  channel: 'online',
  paymentMethod: null,
  email: 'ana@seatline.dev',
  movieTitle: 'Dune',
  startsAt: '2026-12-20T18:00:00Z',
  auditorium: 'Hall 1',
  seats: [
    { row: 'J', number: 14 },
    { row: 'J', number: 15 },
  ],
  tickets: [
    { id: 't1', row: 'J', number: 14, status: 'Valid', paidPrice: 8.5 },
    { id: 't2', row: 'J', number: 15, status: 'Valid', paidPrice: 8.5 },
  ],
  total: 17,
  refundedAmount: 0,
  status: 'Paid',
  refundReason: null,
  cancellable: true,
  notCancellableReason: null,
  language: 'en',
}
const started: AdminOrder = {
  ...order,
  id: 'o2',
  movieTitle: 'Alien',
  seats: [{ row: 'A', number: 1 }],
  tickets: [{ id: 't9', row: 'A', number: 1, status: 'Valid', paidPrice: 8.5 }],
  total: 8.5,
  cancellable: false,
  notCancellableReason: 'screening_started',
}
const result = (...orders: AdminOrder[]): AdminOrderSearch => ({
  customer: { name: 'Ana', email: 'ana@seatline.dev' },
  orders,
})

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  // jsdom has no modal dialogs: open/close just toggle the attribute.
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute('open', '')
  }
  HTMLDialogElement.prototype.close = function () {
    this.removeAttribute('open')
  }
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function searchFor(email: string) {
  setValue(field(kit.container, t.adminOrders.searchLabel), email)
  await click(button(kit.container, t.adminOrders.search))
}

const seatsDialog = () => document.querySelector('dialog')!
const boxes = () => [...seatsDialog().querySelectorAll<HTMLInputElement>('input[type="checkbox"]')]
const boxFor = (seat: string) => boxes().find((box) => box.closest('label')?.textContent?.startsWith(seat))!
const confirmButton = () => button(seatsDialog(), t.adminOrders.confirmAction)

const alertText = () => kit.container.querySelector('[role="alert"]')?.textContent

describe('OrdersPage', () => {
  test('?code= fills the code search and runs it', async () => {
    const byCode = vi.spyOn(adminOrdersApi, 'searchByCode').mockResolvedValue(result(order))
    const byEmail = vi.spyOn(adminOrdersApi, 'search')
    await act(async () => {
      kit.render(
        <MemoryRouter initialEntries={['/admin/orders?code=A1B2C3D4']}>
          <OrdersPage />
        </MemoryRouter>,
      )
    })
    await vi.waitFor(() => expect(kit.container.textContent).toContain('Dune'))
    expect(byCode).toHaveBeenCalledWith('A1B2C3D4')
    expect(byEmail).not.toHaveBeenCalled()
    expect(field(kit.container, t.adminOrders.codeLabel).value).toBe('A1B2C3D4')
  })

  test('a blank email does not search', async () => {
    const search = vi.spyOn(adminOrdersApi, 'search')
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('   ')
    expect(search).not.toHaveBeenCalled()
  })

  test('searching lists the purchases: film, seats, total and status', async () => {
    const search = vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order, started))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('  ana@seatline.dev ')
    expect(search).toHaveBeenCalledWith('ana@seatline.dev')
    const text = kit.container.textContent ?? ''
    expect(text).toContain('Dune')
    expect(text).toContain('J14, J15')
    expect(text).toMatch(/€17\.00/)
    expect(text).toContain(t.adminOrders.status.Paid)
    expect(text).toContain('Ana (ana@seatline.dev)')
  })

  test('a purchase that cannot be cancelled shows why and has no button', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(started))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    expect(kit.container.textContent).toContain(t.adminOrders.refusals.screening_started)
    expect(
      [...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.adminOrders.cancelAction),
    ).toBe(false)
  })

  test('a purchase already refunding or refunded does not repeat it as a refusal', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(
      result({ ...order, status: 'Refunded', cancellable: false, notCancellableReason: 'not_paid' }),
    )
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    expect(kit.container.textContent).toContain(t.adminOrders.status.Refunded)
    expect(kit.container.textContent).not.toContain(t.adminOrders.refusals.not_paid)
  })

  test('an email with no purchases says so', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue({ customer: null, orders: [] })
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('nobody@seatline.dev')
    expect(kit.container.textContent).toContain('No purchases for this email.')
  })

  test('Cancel asks first, with the customer, the refund and the seats', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order))
    const cancel = vi.spyOn(adminOrdersApi, 'cancel')
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    expect(document.querySelector('dialog')?.textContent).toContain(
      "Cancel ana@seatline.dev's purchase? They will be refunded €17.00 (J14, J15).",
    )
    expect(cancel).not.toHaveBeenCalled()
  })

  test('confirming cancels, and the row becomes Refunding in place without its button', async () => {
    const search = vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order))
    const cancel = vi.spyOn(adminOrdersApi, 'cancel').mockResolvedValue({
      ...order,
      refundedAmount: 17,
      status: 'Refunding',
      refundReason: 'box_office_cancelled',
      cancellable: false,
      notCancellableReason: 'not_paid',
    })
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(button(kit.container, t.adminOrders.confirmAction))
    expect(cancel).toHaveBeenCalledExactlyOnceWith('o1', ['t1', 't2'])
    expect(kit.container.textContent).toContain(t.adminOrders.status.Refunding)
    expect(
      [...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.adminOrders.cancelAction),
    ).toBe(false)
    expect(document.querySelector('dialog')).toBeNull()
    expect(search).toHaveBeenCalledTimes(1)
    // The row does not repeat the status label as a refusal.
    expect(kit.container.textContent).not.toContain(t.adminOrders.refusals.not_paid)
    const status = kit.container.querySelector('[role="status"]')
    expect(status?.textContent).toBe(t.adminOrders.cancelled('€17.00'))
    expect(document.activeElement).toBe(status)
  })

  test('a refusal shows its reason and loads the real state again', async () => {
    const search = vi
      .spyOn(adminOrdersApi, 'search')
      .mockResolvedValueOnce(result(order))
      .mockResolvedValue(result({ ...order, cancellable: false, notCancellableReason: 'ticket_used' }))
    vi.spyOn(adminOrdersApi, 'cancel').mockRejectedValue(
      new ApiError(409, 'Order cannot be cancelled.', { reason: 'ticket_used' }),
    )
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(button(kit.container, t.adminOrders.confirmAction))
    expect(alertText()).toBe(t.adminOrders.refusals.ticket_used)
    expect(document.querySelector('dialog')?.hasAttribute('open') ?? false).toBe(false)
    expect(search).toHaveBeenCalledTimes(2)
    expect(
      [...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.adminOrders.cancelAction),
    ).toBe(false)
  })

  test('rows show used and cancelled seats', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(
      result({
        ...order,
        tickets: [
          { id: 't1', row: 'J', number: 14, status: 'Used', paidPrice: 8.5 },
          { id: 't2', row: 'J', number: 15, status: 'Cancelled', paidPrice: 8.5 },
          { id: 't3', row: 'J', number: 16, status: 'Valid', paidPrice: 8.5 },
        ],
      }),
    )
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    const text = kit.container.textContent ?? ''
    expect(text).toContain(t.adminOrders.seatState('J14', t.tickets.status.Used))
    const struck = kit.container.querySelector('.line-through')
    expect(struck?.textContent).toBe(t.adminOrders.seatState('J15', t.tickets.status.Cancelled))
    expect(text).toContain('J16')
  })

  test('the dialog lists the valid seats ticked', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    expect(seatsDialog().querySelector('legend')?.textContent).toBe(t.adminOrders.legend)
    expect(boxes().map((box) => box.checked)).toEqual([true, true])
    expect(seatsDialog().textContent).toContain(t.adminOrders.confirm('ana@seatline.dev', '€17.00', 'J14, J15'))

    await click(boxFor('J15'))
    expect(seatsDialog().textContent).toContain(t.adminOrders.confirm('ana@seatline.dev', '€8.50', 'J14'))
    await click(boxFor('J14'))
    expect(confirmButton().disabled).toBe(true)
  })

  test('a used or cancelled seat is not offered', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(
      result({
        ...order,
        tickets: [
          { id: 't1', row: 'J', number: 14, status: 'Used', paidPrice: 8.5 },
          { id: 't2', row: 'J', number: 15, status: 'Valid', paidPrice: 8.5 },
        ],
      }),
    )
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J15'))
    expect(boxes()).toHaveLength(1)
    expect(boxFor('J15').checked).toBe(true)
  })

  test('confirming sends the ticked seats and reports the seats cancelled', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order))
    const cancel = vi.spyOn(adminOrdersApi, 'cancel').mockResolvedValue({
      ...order,
      tickets: [{ ...order.tickets[0], status: 'Cancelled' }, order.tickets[1]],
      refundedAmount: 8.5,
    })
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(boxFor('J15'))
    await click(confirmButton())
    expect(cancel).toHaveBeenCalledExactlyOnceWith('o1', ['t1'])
    expect(kit.container.querySelector('[role="status"]')?.textContent).toBe(t.adminOrders.seatsCancelled('€8.50'))
    // The order stays Paid and cancellable, with the seat struck through.
    expect(kit.container.querySelector('.line-through')?.textContent).toBe(
      t.adminOrders.seatState('J14', t.tickets.status.Cancelled),
    )
    expect(kit.container.textContent).toContain(t.adminOrders.status.Paid)
  })

  test('cancelling every remaining seat reports the purchase cancelled with what this cancel refunded', async () => {
    const partly = {
      ...order,
      refundedAmount: 8.5,
      tickets: [{ ...order.tickets[0], status: 'Cancelled' as const }, order.tickets[1]],
    }
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(partly))
    const cancel = vi.spyOn(adminOrdersApi, 'cancel').mockResolvedValue({
      ...partly,
      status: 'Refunding',
      cancellable: false,
      notCancellableReason: 'not_paid',
      refundedAmount: 17,
      tickets: partly.tickets.map((ticket) => ({ ...ticket, status: 'Cancelled' as const })),
    })
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J15'))
    expect(seatsDialog().textContent).toContain(t.adminOrders.confirm('ana@seatline.dev', '€8.50', 'J15'))
    await click(confirmButton())
    expect(cancel).toHaveBeenCalledExactlyOnceWith('o1', ['t2'])
    expect(kit.container.querySelector('[role="status"]')?.textContent).toBe(t.adminOrders.cancelled('€8.50'))
  })

  test('opening another purchase starts with all its seats ticked', async () => {
    const other = {
      ...order,
      id: 'o3',
      movieTitle: 'Heat',
      tickets: [{ id: 't7', row: 'B', number: 2, status: 'Valid' as const, paidPrice: 8.5 }],
    }
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order, other))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(boxFor('J15'))
    await click(button(seatsDialog(), t.adminOrders.keep))
    await click(button(kit.container, 'Cancel Heat, B2'))
    expect(boxes().map((box) => box.checked)).toEqual([true])
    await click(button(seatsDialog(), t.adminOrders.keep))
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    expect(boxes().map((box) => box.checked)).toEqual([true, true])
  })

  test('a refetch that cancels the only ticked seat never sends an empty list', async () => {
    const one = { ...order, tickets: [{ ...order.tickets[0] }, { ...order.tickets[1] }] }
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(one))
    const cancel = vi.spyOn(adminOrdersApi, 'cancel')
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(boxFor('J15'))
    // The order refreshes while the dialog is open: J14, the only ticked seat, is now cancelled.
    await act(async () => {
      kit.client.setQueryData<AdminOrderSearch>(
        adminOrderQueryKeys.search('ana@seatline.dev'),
        result({
          ...order,
          tickets: [{ ...order.tickets[0], status: 'Cancelled' }, order.tickets[1]],
          refundedAmount: 8.5,
        }),
      )
      // TanStack Query notifies its observers on a timer.
      await new Promise((resolve) => setTimeout(resolve, 0))
    })
    expect(confirmButton().disabled).toBe(true)
    expect(boxes()).toHaveLength(1)
    await click(confirmButton())
    expect(cancel).not.toHaveBeenCalled()
  })

  test('the Cancel button names only the Valid seats of a partly cancelled order', async () => {
    const partly: AdminOrder = {
      ...order,
      tickets: [{ ...order.tickets[0], status: 'Cancelled' }, order.tickets[1]],
      refundedAmount: 8.5,
    }
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(partly))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    expect(button(kit.container, 'Cancel Dune, J15')).toBeDefined()
    expect(kit.container.querySelector('button[aria-label="Cancel Dune, J14, J15"]')).toBeNull()
  })

  test('with no seat ticked the confirm line has no empty parentheses', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(boxFor('J14'))
    await click(boxFor('J15'))
    const text = seatsDialog().textContent ?? ''
    expect(text).toContain("Cancel ana@seatline.dev's purchase? They will be refunded €0.00.")
    expect(text).not.toContain('()')
  })

  test('the already_cancelled refusal says so and loads the real state again', async () => {
    const search = vi
      .spyOn(adminOrdersApi, 'search')
      .mockResolvedValueOnce(result(order))
      .mockResolvedValue(
        result({ ...order, tickets: [{ ...order.tickets[0], status: 'Cancelled' }, order.tickets[1]] }),
      )
    vi.spyOn(adminOrdersApi, 'cancel').mockRejectedValue(
      new ApiError(409, 'Order cannot be cancelled.', { reason: 'already_cancelled' }),
    )
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(confirmButton())
    expect(alertText()).toBe(t.adminOrders.refusals.already_cancelled)
    expect(search).toHaveBeenCalledTimes(2)
  })
  test('the Code mode searches by purchase code', async () => {
    const byCode = vi.spyOn(adminOrdersApi, 'searchByCode').mockResolvedValue({ customer: null, orders: [order] })
    const byEmail = vi.spyOn(adminOrdersApi, 'search')
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    setValue(field(kit.container, t.adminOrders.searchBy), 'code')
    setValue(field(kit.container, t.adminOrders.codeLabel), ' a1b2c3d4 ')
    await click(button(kit.container, t.adminOrders.search))
    expect(byCode).toHaveBeenCalledExactlyOnceWith('a1b2c3d4')
    expect(byEmail).not.toHaveBeenCalled()
    expect(kit.container.textContent).toContain('Dune')
  })

  test('rows show the code, the channel and the email when present', async () => {
    const counterCard: AdminOrder = {
      ...started,
      id: 'o3',
      code: 'DEADBEEF',
      channel: 'counter',
      paymentMethod: 'card',
      email: null,
    }
    const counterCash: AdminOrder = {
      ...started,
      id: 'o4',
      code: 'CAFE0001',
      channel: 'counter',
      paymentMethod: 'cash',
      email: 'bob@x.dev',
    }
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order, counterCard, counterCash))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    const rows = [...kit.container.querySelectorAll('li')].map((li) => li.textContent ?? '')
    expect(rows[0]).toContain(t.adminOrders.code('A1B2C3D4'))
    expect(rows[0]).toContain(t.adminOrders.channel.online)
    expect(rows[0]).toContain('ana@seatline.dev')
    expect(rows[1]).toContain(t.adminOrders.code('DEADBEEF'))
    expect(rows[1]).toContain('Counter · card')
    expect(rows[1]).not.toContain('@')
    expect(rows[2]).toContain('Counter · cash')
    expect(rows[2]).toContain('bob@x.dev')
  })

  test('the dialog of a counter order says the money is given back at the counter', async () => {
    const counter: AdminOrder = { ...order, code: 'DEADBEEF', channel: 'counter', paymentMethod: 'cash', email: null }
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(counter))
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    expect(seatsDialog().textContent).toContain('Give back €17.00 at the counter.')
    expect(seatsDialog().textContent).not.toContain('refunded')
  })

  test('cancelling seats of a counter order reports what to give back, by method', async () => {
    const counter: AdminOrder = { ...order, code: 'DEADBEEF', channel: 'counter', paymentMethod: 'card', email: null }
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(counter))
    vi.spyOn(adminOrdersApi, 'cancel').mockResolvedValue({
      ...counter,
      tickets: [{ ...counter.tickets[0], status: 'Cancelled' }, counter.tickets[1]],
      refundedAmount: 8.5,
    })
    kit.render(
      <MemoryRouter>
        <OrdersPage />
      </MemoryRouter>,
    )
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(boxFor('J15'))
    await click(confirmButton())
    expect(kit.container.querySelector('[role="status"]')?.textContent).toBe(
      'Seats cancelled. Give back €8.50 by card.',
    )
  })
})
