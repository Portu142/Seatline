// @vitest-environment jsdom
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { AdminScreening } from '../../lib/catalog'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})
vi.mock('../../lib/useSeatUpdates', () => ({ useSeatUpdates: () => {} }))

const { t } = await import('../../i18n')
const { catalogApi } = await import('../../lib/catalog')
const { nextDays } = await import('../../lib/dates')
const { purchaseApi } = await import('../../lib/purchase')
const { mountAdmin } = await import('./adminTestKit')
const { SellPage } = await import('./SellPage')

const dune: AdminScreening = {
  id: 'sc1',
  movieId: 'm1',
  auditoriumId: 'a1',
  hallName: 'Hall 2',
  capacity: 104,
  startsAt: new Date(Date.now() + 3_600_000).toISOString(),
  endsAt: new Date(Date.now() + 7_200_000).toISOString(),
  price: 8,
  status: 'Scheduled',
  movieTitle: 'Dune',
  heldSeats: 0,
  soldSeats: 0,
  paidOrders: 0,
  buyersWithoutEmail: 0,
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(catalogApi, 'adminScreenings').mockImplementation(async (date) => (date === nextDays(7)[0] ? [dune] : []))
  vi.spyOn(purchaseApi, 'seatMap').mockResolvedValue({
    screeningId: 'sc1',
    auditoriumId: 'a1',
    lines: 1,
    columns: 1,
    seats: [
      { id: 's1', row: 'A', number: 1, line: 0, column: 0, kind: 'Standard', state: 'available', heldByMe: false },
    ],
  })
  vi.spyOn(purchaseApi, 'myHold').mockResolvedValue(null)
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('the Sell tab renders in Spanish', async () => {
  const { act } = await import('react')
  kit.render(
    <MemoryRouter>
      <SellPage />
    </MemoryRouter>,
  )
  for (let i = 0; i < 20 && !kit.container.textContent?.includes('Dune'); i++) {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0))
    })
  }
  expect(t.admin.sell).toBe('Vender')
  expect(t.sell.paidCash).toBe('Cobrado en efectivo')
  expect(t.sell.paidCard).toBe('Cobrado con tarjeta')
  expect(t.sell.done('ABCD1234')).toBe('Venta completada. Código de compra ABCD1234.')
  expect(t.sell.print).toBe('Imprimir entradas')
  expect(t.sell.newSale).toBe('Nueva venta')
  expect(kit.container.textContent).toContain(t.sell.title)
  expect(kit.container.textContent).toContain('Dune')
  expect(kit.container.textContent).toContain('Sala 2')
})
