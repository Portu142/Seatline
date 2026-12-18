// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { formatDay } from '../../lib/dates'
import { formatPercent, weekdayName, type OverviewDay, type OverviewMovie, type OverviewSlot } from '../../lib/overview'
import { formatEuro } from '../../lib/sales'
import { mountAdmin } from '../../pages/admin/adminTestKit'
import { FilmOccupancyChart } from './FilmOccupancyChart'
import { RevenueByDayChart } from './RevenueByDayChart'
import { SlotHeatmap } from './SlotHeatmap'

const days: OverviewDay[] = [
  { date: '2026-12-11', webRevenue: 100, counterRevenue: 20, tickets: 15, capacity: 100 },
  { date: '2026-12-12', webRevenue: 300, counterRevenue: 40.5, tickets: 40, capacity: 100 },
  { date: '2026-12-13', webRevenue: 0, counterRevenue: 0, tickets: 0, capacity: 0 },
]

// Deliberately not sorted: the chart must keep the order the API sends.
const movies: OverviewMovie[] = [
  { movieId: 'm2', title: 'Paddington in Peru', tickets: 30, capacity: 100, revenue: 240 },
  { movieId: 'm1', title: 'Dune', tickets: 80, capacity: 100, revenue: 640 },
]

const slots: OverviewSlot[] = [
  { weekday: 6, band: 2, tickets: 91, capacity: 100, screenings: 1 },
  { weekday: 1, band: 0, tickets: 10, capacity: 200, screenings: 2 },
]

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => kit.unmount())

const svg = () => kit.container.querySelector('svg[role="img"]')!
const marks = () => [...kit.container.querySelectorAll<SVGElement>('[data-mark]')]
const tooltip = () => kit.container.querySelector('[data-tooltip]')!.textContent ?? ''
const tableRows = () => kit.container.querySelectorAll('details table tbody tr')
const press = (key: string) =>
  act(() => {
    document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }))
  })

describe('RevenueByDayChart', () => {
  test('stacks an online and a counter bar per day and names the best day', () => {
    kit.render(<RevenueByDayChart days={days} />)
    const summary = t.overview.revenue.summary(formatDay('2026-12-12'), formatEuro(340.5))
    expect(kit.container.textContent).toContain(t.overview.revenue.title)
    expect(svg().getAttribute('aria-label')).toBe(summary)
    expect(kit.container.querySelector('[data-summary]')!.textContent).toBe(summary)
    expect(kit.container.querySelectorAll('rect[data-series="web"]')).toHaveLength(3)
    expect(kit.container.querySelectorAll('rect[data-series="counter"]')).toHaveLength(3)
    expect(marks()).toHaveLength(3)
  })

  test('the legend and the data table name both channels, one row per day', () => {
    kit.render(<RevenueByDayChart days={days} />)
    const text = kit.container.textContent ?? ''
    expect(text).toContain(t.overview.web)
    expect(text).toContain(t.overview.counter)
    expect(kit.container.querySelector('details summary')!.textContent).toBe(t.overview.viewData)
    expect(tableRows()).toHaveLength(3)
    expect(tableRows()[1].textContent).toContain(formatEuro(40.5))
  })

  test('arrow keys move along the days and focus shows the figures', () => {
    kit.render(<RevenueByDayChart days={days} />)
    act(() => marks()[0].focus())
    expect(tooltip()).toContain(formatDay('2026-12-11'))
    press('ArrowRight')
    expect(document.activeElement).toBe(marks()[1])
    expect(tooltip()).toContain(`${t.overview.web} ${formatEuro(300)}`)
    expect(tooltip()).toContain(`${t.overview.counter} ${formatEuro(40.5)}`)
    press('ArrowLeft')
    expect(document.activeElement).toBe(marks()[0])
    press('ArrowLeft')
    expect(document.activeElement).toBe(marks()[0])
    press('End')
    expect(document.activeElement).toBe(marks()[2])
  })

  test('only one day is a tab stop', () => {
    kit.render(<RevenueByDayChart days={days} />)
    expect(marks().map((m) => m.getAttribute('tabindex'))).toEqual(['0', '-1', '-1'])
  })

  test('a period with no revenue says so', () => {
    kit.render(<RevenueByDayChart days={[days[2]]} />)
    expect(svg().getAttribute('aria-label')).toBe(t.overview.revenue.none)
  })

  test('the 56-day chart keeps the axis to about ten labels', () => {
    const many = Array.from({ length: 56 }, (_, i) => ({
      date: `2026-${String(10 + Math.floor(i / 28)).padStart(2, '0')}-${String((i % 28) + 1).padStart(2, '0')}`,
      webRevenue: i,
      counterRevenue: 1,
      tickets: 1,
      capacity: 10,
    }))
    kit.render(<RevenueByDayChart days={many} />)
    const labels = kit.container.querySelectorAll('[data-axis="x"] text')
    expect(labels.length).toBeGreaterThan(5)
    expect(labels.length).toBeLessThanOrEqual(10)
  })
  test('on a 320 px phone the 7- and 30-day charts fit and only the 56-day one scrolls', () => {
    vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(320)
    const period = (count: number) =>
      Array.from({ length: count }, (_, i) => ({
        date: `2026-${String(10 + Math.floor(i / 28)).padStart(2, '0')}-${String((i % 28) + 1).padStart(2, '0')}`,
        webRevenue: 10,
        counterRevenue: 1,
        tickets: 1,
        capacity: 10,
      }))
    const drawnWidth = (count: number) => {
      kit.render(<RevenueByDayChart days={period(count)} />)
      return Number(svg().getAttribute('width'))
    }
    try {
      expect(drawnWidth(7)).toBe(320)
      expect(drawnWidth(30)).toBe(320)
      expect(drawnWidth(56)).toBeGreaterThan(320)
    } finally {
      vi.restoreAllMocks()
    }
  })
})

describe('FilmOccupancyChart', () => {
  test('keeps the given order and labels each film with % and sold / seats', () => {
    kit.render(<FilmOccupancyChart movies={movies} />)
    const rows = [...kit.container.querySelectorAll('[data-film]')].map((g) => g.textContent ?? '')
    expect(rows[0]).toContain('Paddington in Peru')
    expect(rows[0]).toContain(formatPercent(0.3))
    expect(rows[0]).toContain(t.overview.soldOf(30, 100))
    expect(rows[1]).toContain('Dune')
    expect(rows[1]).toContain(formatPercent(0.8))
    expect(rows[1]).toContain(t.overview.soldOf(80, 100))
  })

  test('the summary names the fullest film', () => {
    kit.render(<FilmOccupancyChart movies={movies} />)
    expect(svg().getAttribute('aria-label')).toBe(t.overview.films.summary('Dune', formatPercent(0.8)))
    expect(kit.container.textContent).toContain(t.overview.films.title)
  })

  test('one table row per film and arrow keys move between films', () => {
    kit.render(<FilmOccupancyChart movies={movies} />)
    expect(tableRows()).toHaveLength(2)
    act(() => marks()[0].focus())
    press('ArrowDown')
    expect(document.activeElement).toBe(marks()[1])
    expect(tooltip()).toContain(formatEuro(640))
    press('ArrowLeft')
    expect(document.activeElement).toBe(marks()[0])
    expect(tooltip()).toContain('Paddington in Peru')
  })

  test('no films says so', () => {
    kit.render(<FilmOccupancyChart movies={[]} />)
    expect(svg().getAttribute('aria-label')).toBe(t.overview.films.none)
  })
})

describe('SlotHeatmap', () => {
  test('draws 28 cells, "—" for the empty ones and the % for the others', () => {
    kit.render(<SlotHeatmap slots={slots} />)
    const cells = [...kit.container.querySelectorAll('[data-cell]')].map((c) => c.textContent)
    expect(cells).toHaveLength(28)
    expect(cells.filter((c) => c === '—')).toHaveLength(26)
    expect(cells).toContain(formatPercent(0.91))
    expect(cells).toContain(formatPercent(0.05))
  })

  test('the summary names the fullest slot', () => {
    kit.render(<SlotHeatmap slots={slots} />)
    expect(svg().getAttribute('aria-label')).toBe(
      t.overview.slots.summary(weekdayName(6, 'long'), 2, formatPercent(0.91)),
    )
    expect(kit.container.textContent).toContain(t.overview.slots.bands[3])
  })

  test('one table row per cell and arrow keys move across the grid', () => {
    kit.render(<SlotHeatmap slots={slots} />)
    expect(tableRows()).toHaveLength(28)
    act(() => marks()[0].focus())
    expect(tooltip()).toContain(t.overview.soldOf(10, 200))
    press('ArrowRight')
    expect(document.activeElement).toBe(marks()[1])
    expect(tooltip()).toContain(t.overview.slots.noScreenings)
    press('ArrowDown')
    expect(document.activeElement).toBe(marks()[5])
    press('ArrowLeft')
    expect(document.activeElement).toBe(marks()[4])
  })

  test('no screenings says so', () => {
    kit.render(<SlotHeatmap slots={[]} />)
    expect(svg().getAttribute('aria-label')).toBe(t.overview.slots.none)
  })
})
