// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { adminOrdersApi, type AdminOrder, type AdminOrderSearch } from '../../lib/adminOrders'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { OrdersPage } from './OrdersPage'

const order: AdminOrder = {
  id: 'o1',
  movieTitle: 'Dune',
  startsAt: '2026-12-20T18:00:00Z',
  auditorium: 'Hall 1',
  seats: [
    { row: 'J', number: 14 },
    { row: 'J', number: 15 },
  ],
  total: 17,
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

const alertText = () => kit.container.querySelector('[role="alert"]')?.textContent

describe('OrdersPage', () => {
  test('a blank email does not search', async () => {
    const search = vi.spyOn(adminOrdersApi, 'search')
    kit.render(<OrdersPage />)
    await searchFor('   ')
    expect(search).not.toHaveBeenCalled()
  })

  test('searching lists the purchases: film, seats, total and status', async () => {
    const search = vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order, started))
    kit.render(<OrdersPage />)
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
    kit.render(<OrdersPage />)
    await searchFor('ana@seatline.dev')
    expect(kit.container.textContent).toContain(t.adminOrders.refusals.screening_started)
    expect([...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.adminOrders.cancelAction)).toBe(false)
  })

  test('a purchase already refunding or refunded does not repeat it as a refusal', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(
      result({ ...order, status: 'Refunded', cancellable: false, notCancellableReason: 'not_paid' }),
    )
    kit.render(<OrdersPage />)
    await searchFor('ana@seatline.dev')
    expect(kit.container.textContent).toContain(t.adminOrders.status.Refunded)
    expect(kit.container.textContent).not.toContain(t.adminOrders.refusals.not_paid)
  })

  test('an email with no purchases says so', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue({ customer: null, orders: [] })
    kit.render(<OrdersPage />)
    await searchFor('nobody@seatline.dev')
    expect(kit.container.textContent).toContain('No purchases for this email.')
  })

  test('Cancel asks first, with the customer, the refund and the seats', async () => {
    vi.spyOn(adminOrdersApi, 'search').mockResolvedValue(result(order))
    const cancel = vi.spyOn(adminOrdersApi, 'cancel')
    kit.render(<OrdersPage />)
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
      status: 'Refunding',
      refundReason: 'box_office_cancelled',
      cancellable: false,
      notCancellableReason: 'not_paid',
    })
    kit.render(<OrdersPage />)
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(button(kit.container, t.adminOrders.confirmAction))
    expect(cancel).toHaveBeenCalledExactlyOnceWith('o1')
    expect(kit.container.textContent).toContain(t.adminOrders.status.Refunding)
    expect([...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.adminOrders.cancelAction)).toBe(false)
    expect(document.querySelector('dialog')).toBeNull()
    expect(search).toHaveBeenCalledTimes(1)
    // The row does not repeat the status label as a refusal.
    expect(kit.container.textContent).not.toContain(t.adminOrders.refusals.not_paid)
    const status = kit.container.querySelector('[role="status"]')
    expect(status?.textContent).toBe('Purchase cancelled. €17.00 refunded.')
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
    kit.render(<OrdersPage />)
    await searchFor('ana@seatline.dev')
    await click(button(kit.container, 'Cancel Dune, J14, J15'))
    await click(button(kit.container, t.adminOrders.confirmAction))
    expect(alertText()).toBe(t.adminOrders.refusals.ticket_used)
    expect(document.querySelector('dialog')?.hasAttribute('open') ?? false).toBe(false)
    expect(search).toHaveBeenCalledTimes(2)
    expect([...kit.container.querySelectorAll('button')].some((b) => b.textContent === t.adminOrders.cancelAction)).toBe(false)
  })
})
