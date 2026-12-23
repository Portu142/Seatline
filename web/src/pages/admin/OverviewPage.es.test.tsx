// @vitest-environment jsdom
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { Overview, PeriodTotals, SeatSales } from '../../lib/overview'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { overviewApi } = await import('../../lib/overview')
const { button, mountAdmin } = await import('./adminTestKit')
const { OverviewPage } = await import('./OverviewPage')

const totals = (over: Partial<PeriodTotals> = {}): PeriodTotals => ({
  revenue: 1200,
  tickets: 150,
  capacity: 300,
  screenings: 6,
  counterRevenue: 180,
  counterTickets: 20,
  ...over,
})

const overview: Overview = {
  from: '2026-11-17',
  to: '2026-12-16',
  totals: totals(),
  previous: totals({ revenue: 1000, tickets: 200, capacity: 500, counterRevenue: 100 }),
  days: [{ date: '2026-12-16', webRevenue: 1020, counterRevenue: 180, tickets: 150, capacity: 300 }],
  movies: [{ movieId: 'm1', title: 'Dune', tickets: 150, capacity: 300, revenue: 1200 }],
  slots: [{ weekday: 2, band: 2, tickets: 150, capacity: 300, screenings: 6 }],
}

const seatSales: SeatSales = {
  from: '2026-11-17',
  to: '2026-12-16',
  halls: [
    { id: 'h1', name: 'Hall 1', screenings: 4 },
    { id: 'h2', name: 'Hall 2', screenings: 2 },
  ],
  hall: {
    id: 'h1',
    lines: 1,
    columns: 1,
    screenings: 4,
    seats: [{ id: 'a1', row: 'A', number: 1, line: 0, column: 0, kind: 'Standard', sold: 3 }],
  },
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(overviewApi, 'range').mockResolvedValue(overview)
  vi.spyOn(overviewApi, 'seats').mockResolvedValue(seatSales)
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('the overview speaks Spanish: title, periods, figures, deltas and export', async () => {
  kit.render(
    <MemoryRouter>
      <OverviewPage />
    </MemoryRouter>,
  )
  await vi.waitFor(() => expect(kit.container.textContent).toContain('Dune'))
  const text = kit.container.textContent ?? ''
  expect(kit.container.querySelector('h2')!.textContent).toBe('Resumen')
  expect(button(kit.container, 'Exportar CSV')).toBeTruthy()
  expect(button(kit.container, '30 días').getAttribute('aria-pressed')).toBe('true')
  expect(text).toContain('(hasta ayer)')
  expect(text).toContain('Ingresos')
  // Spanish puts a (non-breaking) space before % and writes percentage points as "p. p.".
  expect(text).toContain('▲Sube 20\u00a0%')
  expect(text).toContain('▼Baja 25\u00a0%')
  expect(text).toContain('Sube 10\u00a0p.\u00a0p.')
  expect(text).toContain('frente a los 30 días anteriores')
  await vi.waitFor(() => expect(kit.container.textContent).toContain('¿Qué butacas se venden más?'))
  expect(kit.container.textContent).toContain('4 sesiones')
})
