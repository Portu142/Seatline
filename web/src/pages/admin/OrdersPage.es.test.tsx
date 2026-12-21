// @vitest-environment jsdom
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { AdminOrder } from '../../lib/adminOrders'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { t } = await import('../../i18n')
const { adminOrdersApi } = await import('../../lib/adminOrders')
const { button, click, field, mountAdmin, setValue } = await import('./adminTestKit')
const { OrdersPage } = await import('./OrdersPage')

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
  language: 'es',
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute('open', '')
  }
  HTMLDialogElement.prototype.close = function () {
    this.removeAttribute('open')
  }
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('in Spanish the rows show 17,00 € and the dialog asks in Spanish', async () => {
  vi.spyOn(adminOrdersApi, 'search').mockResolvedValue({
    customer: { name: 'Ana', email: 'ana@seatline.dev' },
    orders: [order],
  })
  kit.render(
    <MemoryRouter>
      <OrdersPage />
    </MemoryRouter>,
  )
  setValue(field(kit.container, 'Correo del cliente'), 'ana@seatline.dev')
  await click(button(kit.container, 'Buscar'))
  const text = kit.container.textContent ?? ''
  expect(text).toContain('J14, J15')
  expect(text.replace(/\s/g, ' ')).toContain('17,00 €')
  expect(text).toContain('Pagada')
  expect(text).toContain('Sala 1')
  expect(text).not.toContain('Hall 1')

  expect(t.admin.orders).toBe('Compras')
  await click(button(kit.container, 'Anular Dune, J14, J15'))
  expect(document.querySelector('dialog')?.textContent.replace(/\s/g, ' ')).toContain(
    '¿Anular la compra de ana@seatline.dev? Se le devolverán 17,00 € (J14, J15).',
  )
})

test('in Spanish a used seat is named, the dialog lists the seats and a partial cancel says so', async () => {
  const used = { id: 't3', row: 'J', number: 16, status: 'Used' as const, paidPrice: 8.5 }
  vi.spyOn(adminOrdersApi, 'search').mockResolvedValue({
    customer: { name: 'Ana', email: 'ana@seatline.dev' },
    orders: [{ ...order, tickets: [...order.tickets, used], total: 25.5 }],
  })
  const cancel = vi.spyOn(adminOrdersApi, 'cancel').mockResolvedValue({
    ...order,
    tickets: [{ ...order.tickets[0], status: 'Cancelled' }, order.tickets[1], used],
    total: 25.5,
    refundedAmount: 8.5,
  })
  kit.render(
    <MemoryRouter>
      <OrdersPage />
    </MemoryRouter>,
  )
  setValue(field(kit.container, 'Correo del cliente'), 'ana@seatline.dev')
  await click(button(kit.container, 'Buscar'))
  expect(kit.container.textContent).toContain(t.adminOrders.seatState('J16', t.tickets.status.Used))
  expect(t.adminOrders.seatState('J16', t.tickets.status.Used)).toBe('J16 (Usada)')

  await click(button(kit.container, 'Anular Dune, J14, J15'))
  const dialog = document.querySelector('dialog')!
  expect(dialog.querySelector('legend')?.textContent).toBe('Butacas que se anulan')
  const boxes = [...dialog.querySelectorAll<HTMLInputElement>('input[type="checkbox"]')]
  expect(boxes).toHaveLength(2)
  await click(boxes[1])
  await click(button(kit.container, t.adminOrders.confirmAction))
  expect(cancel).toHaveBeenCalledExactlyOnceWith('o1', ['t1'])
  expect(kit.container.querySelector('[role="status"]')?.textContent.replace(/\s/g, ' ')).toBe(
    'Butacas anuladas. Se han devuelto 8,50 €.',
  )
})

test('in Spanish a counter order says where the money goes back and how', async () => {
  const counter: AdminOrder = { ...order, code: 'DEADBEEF', channel: 'counter', paymentMethod: 'cash', email: null }
  vi.spyOn(adminOrdersApi, 'search').mockResolvedValue({ customer: null, orders: [counter] })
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
  setValue(field(kit.container, t.adminOrders.searchLabel), 'ana@seatline.dev')
  await click(button(kit.container, t.adminOrders.search))
  expect(kit.container.textContent).toContain('Taquilla · efectivo')
  await click(button(kit.container, 'Anular Dune, J14, J15'))
  const dialog = document.querySelector('dialog')!
  expect(dialog.textContent).toContain('Devuelve 17,00\u00a0€ en taquilla.')
  const box = [...dialog.querySelectorAll<HTMLInputElement>('input[type="checkbox"]')].find((b) =>
    b.closest('label')?.textContent?.startsWith('J15'),
  )!
  await click(box)
  await click(button(dialog, t.adminOrders.confirmAction))
  expect(kit.container.querySelector('[role="status"]')?.textContent).toBe(
    'Butacas anuladas. Devuelve 8,50\u00a0€ en efectivo.',
  )
})
