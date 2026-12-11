// @vitest-environment jsdom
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
  kit.render(<OrdersPage />)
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
