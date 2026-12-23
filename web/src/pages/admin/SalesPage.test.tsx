// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { formatEuro, salesApi, type DaySales } from '../../lib/sales'
import { mountAdmin } from './adminTestKit'
import { SalesPage } from './SalesPage'

const day: DaySales = {
  date: '2026-12-12',
  ticketsSold: 10,
  revenue: 85,
  counterTicketsSold: 4,
  counterRevenue: 34,
  capacity: 400,
  screenings: [
    {
      screeningId: 's1',
      movieTitle: 'Dune',
      startsAt: '2026-12-12T18:00:00Z',
      hallName: 'Hall 3',
      capacity: 200,
      ticketsSold: 6,
      revenue: 51,
      counterTicketsSold: 1,
      counterRevenue: 8.5,
    },
  ],
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(salesApi, 'day').mockResolvedValue(day)
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('the day and each screening split online and counter tickets and show counter revenue', async () => {
  kit.render(<SalesPage />)
  await vi.waitFor(() => expect(kit.container.textContent).toContain('Dune'))
  const text = kit.container.textContent ?? ''
  expect(text).toContain('Online 6 · Counter 4')
  expect(text).toContain(t.sales.counterRevenue(formatEuro(34)))
  const row = kit.container.querySelector('ul li')!.textContent ?? ''
  expect(row).toContain('Hall 3')
  expect(row).toContain('Online 5 · Counter 1')
  expect(row).toContain(t.sales.counterRevenue(formatEuro(8.5)))
})
