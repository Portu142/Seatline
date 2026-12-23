// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { HallSeatSales, SeatSales } from '../../lib/overview'

vi.mock('../../i18n', async (importOriginal) => {
  const { es } = await import('../../i18n/es')
  return { ...(await importOriginal<typeof import('../../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})

const { overviewApi } = await import('../../lib/overview')
const { field, mountAdmin, until } = await import('../../pages/admin/adminTestKit')
const { SeatSalesChart } = await import('./SeatSalesChart')

const hallOf = (screenings: number, sold: number[]): HallSeatSales => ({
  id: 'h1',
  lines: sold.length,
  columns: 1,
  screenings,
  seats: sold.map((n, line) => ({
    id: `s${line}`,
    row: String.fromCharCode(65 + line),
    number: 5,
    line,
    column: 0,
    kind: line === 0 ? 'Accessible' : 'Standard',
    sold: n,
  })),
})
const answer = (hall: HallSeatSales): SeatSales => ({
  from: '2026-12-01',
  to: '2026-12-07',
  halls: [
    { id: 'h1', name: 'Hall 1', screenings: hall.screenings },
    { id: 'h2', name: 'IMAX', screenings: 3 },
  ],
  hall,
})

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

const show = async (hall: HallSeatSales) => {
  vi.spyOn(overviewApi, 'seats').mockResolvedValue(answer(hall))
  kit.render(<SeatSalesChart from="2026-12-01" to="2026-12-07" hallId={undefined} onChooseHall={() => {}} />)
  await until(() => expect(kit.container.querySelector('[data-mark]')).not.toBeNull())
}
const summary = () => kit.container.querySelector('[data-summary]')!.textContent
const detailOf = (index: number) => {
  act(() => kit.container.querySelectorAll<SVGElement>('[data-mark]')[index].focus())
  return [...kit.container.querySelectorAll('[data-tooltip] p')].map((p) => p.textContent)
}

test('the map speaks Spanish: title, summary, hall, legend, detail and table', async () => {
  await show(hallOf(100, [80, 81, 14]))
  const text = kit.container.textContent ?? ''
  expect(text).toContain('¿Qué butacas se venden más?')
  expect(summary()).toBe(
    'La fila B es la que más se vende, en el 81\u00a0% de las sesiones, y la C la que menos, en el 14\u00a0%',
  )
  const select = field(kit.container, 'Sala') as HTMLSelectElement
  expect([...select.options].map((o) => o.textContent)).toEqual(['Sala 1', 'IMAX'])
  for (const entry of ['100 sesiones', 'Nunca vendida', 'Menos veces', 'Más veces', 'Espacio para silla de ruedas']) {
    expect(text).toContain(entry)
  }
  expect(detailOf(1)).toEqual(['Fila B, butaca 5', 'Vendida en 81 de 100 sesiones', '81\u00a0%'])
  expect([...kit.container.querySelectorAll('th[scope="col"]')].map((th) => th.textContent)).toEqual([
    'Fila',
    'Butaca',
    'Porcentaje',
    'Vendida / sesiones',
  ])
})

test('with one screening it uses the singular, and even or unsold halls name no row', async () => {
  await show(hallOf(1, [1, 1]))
  expect(summary()).toBe('Todas las filas se venden más o menos igual: el 100\u00a0% de sus butacas')
  expect(kit.container.textContent).toContain('1 sesión')
  expect(kit.container.textContent).not.toContain('1 sesiones')
  expect(detailOf(1)[1]).toBe('Vendida en 1 de 1 sesión')

  kit.unmount()
  kit = mountAdmin()
  await show(hallOf(4, [0, 0]))
  expect(summary()).toBe('No se vendió ninguna butaca de esta sala en este periodo.')
})

test('the other summaries in Spanish: one screening, even rows, and very few sold', async () => {
  const cases: [HallSeatSales, string][] = [
    [
      hallOf(1, [0, 1]),
      'La fila B es la que más se vende, con el 100\u00a0% de sus butacas vendidas, y la A la que menos, con el 0\u00a0%',
    ],
    [hallOf(10, [4, 4]), 'Todas las filas se venden más o menos igual: en el 40\u00a0% de las sesiones'],
    [hallOf(1000, [1, 0]), 'Se vendieron muy pocas butacas de esta sala en este periodo.'],
  ]
  for (const [hall, expected] of cases) {
    kit.unmount()
    kit = mountAdmin()
    await show(hall)
    expect(summary()).toBe(expected)
  }
})
