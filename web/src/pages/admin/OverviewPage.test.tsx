// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest'
import { App } from '../../App'
import { AuthContext, type AuthContextValue } from '../../auth/context'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { demoApi } from '../../lib/demo'
import {
  downloadSalesCsv,
  overviewApi,
  periodRange,
  type Overview,
  type PeriodTotals,
  type SeatSales,
} from '../../lib/overview'
import { button, click, field, mountAdmin, setValue, until } from './adminTestKit'
import { AdminLayout } from './AdminLayout'
import { OverviewPage } from './OverviewPage'

vi.mock('../../lib/overview', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../lib/overview')>()),
  downloadSalesCsv: vi.fn(),
}))

const totals = (over: Partial<PeriodTotals> = {}): PeriodTotals => ({
  revenue: 1200,
  tickets: 150,
  capacity: 300,
  screenings: 6,
  counterRevenue: 180,
  counterTickets: 20,
  ...over,
})

const zero = totals({ revenue: 0, tickets: 0, capacity: 0, screenings: 0, counterRevenue: 0, counterTickets: 0 })

/** Revenue +20 %, tickets −25 %, occupancy 50 % against 40 % (+10 points), counter share 15 % against 10 %. */
const overview: Overview = {
  from: '2026-11-17',
  to: '2026-12-16',
  totals: totals(),
  previous: totals({ revenue: 1000, tickets: 200, capacity: 500, counterRevenue: 100 }),
  days: [
    { date: '2026-12-15', webRevenue: 500, counterRevenue: 100, tickets: 70, capacity: 150 },
    { date: '2026-12-16', webRevenue: 520, counterRevenue: 80, tickets: 80, capacity: 150 },
  ],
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

/** For a test that makes a request fail: the page logs the error it explains. */
const expectError = () => vi.spyOn(console, 'error').mockImplementation(() => {})
const text = () => kit.container.textContent ?? ''
const figure = (label: string) => {
  const term = [...kit.container.querySelectorAll('dt')].find((dt) => dt.textContent === label)
  if (!term) throw new Error(`No figure "${label}"`)
  return term.parentElement!.textContent ?? ''
}
const settle = () => act(async () => new Promise((resolve) => setTimeout(resolve, 0)))
const renderPage = () =>
  kit.render(
    <MemoryRouter>
      <OverviewPage />
    </MemoryRouter>,
  )

let kit: ReturnType<typeof mountAdmin>
let range: MockInstance<typeof overviewApi.range>
let seats: MockInstance<typeof overviewApi.seats>
beforeEach(() => {
  kit = mountAdmin()
  range = vi.spyOn(overviewApi, 'range').mockResolvedValue(overview)
  seats = vi.spyOn(overviewApi, 'seats').mockResolvedValue(seatSales)
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
  vi.mocked(downloadSalesCsv).mockReset()
})

test('the default period is the last 30 days to yesterday, and 7 days refetches that range', async () => {
  renderPage()
  await until(() => expect(text()).toContain('Dune'))
  const thirty = periodRange(30)
  expect(range).toHaveBeenCalledWith(thirty.from, thirty.to)
  expect(button(kit.container, t.overview.periods[30]).getAttribute('aria-pressed')).toBe('true')
  expect(button(kit.container, t.overview.periods[7]).getAttribute('aria-pressed')).toBe('false')
  expect(text()).toContain(t.overview.toYesterday)

  await click(button(kit.container, t.overview.periods[7]))
  const seven = periodRange(7)
  await until(() => expect(range).toHaveBeenCalledWith(seven.from, seven.to))
  expect(button(kit.container, t.overview.periods[7]).getAttribute('aria-pressed')).toBe('true')
  expect(button(kit.container, t.overview.periods[30]).getAttribute('aria-pressed')).toBe('false')
})

test('the four figures carry their change against the previous period, the sign in text', async () => {
  renderPage()
  await until(() => expect(text()).toContain('Dune'))
  expect(figure(t.overview.figures.revenue)).toContain('▲')
  expect(figure(t.overview.figures.revenue)).toContain('20%')
  expect(figure(t.overview.figures.tickets)).toContain('150')
  expect(figure(t.overview.figures.tickets)).toContain('▼')
  expect(figure(t.overview.figures.tickets)).toContain('25%')
  expect(figure(t.overview.figures.occupancy)).toContain('50%')
  expect(figure(t.overview.figures.occupancy)).toContain(`▲${t.overview.up} ${t.overview.points(10)}`)
  expect(figure(t.overview.figures.counterShare)).toContain('15%')
  expect(figure(t.overview.figures.counterShare)).toContain(t.overview.points(5))
  expect(figure(t.overview.figures.revenue)).toContain(t.overview.vsPrevious(30))
})

test('a previous period with nothing to compare says so instead of a number', async () => {
  range.mockResolvedValue({ ...overview, previous: zero })
  renderPage()
  await until(() => expect(text()).toContain('Dune'))
  for (const label of Object.values(t.overview.figures)) {
    expect(figure(label)).toContain(t.overview.noPrevious)
    expect(figure(label)).not.toMatch(/[▲▼]/)
  }
})

test('loading shows the skeleton, then the figures and the four charts', async () => {
  let resolve!: (value: Overview) => void
  range.mockReturnValue(new Promise((r) => (resolve = r)))
  renderPage()
  expect(kit.container.querySelector('[role="status"]')!.textContent).toContain(t.overview.loading)
  expect(kit.container.querySelector('[data-skeleton]')).not.toBeNull()

  await act(async () => resolve(overview))
  await until(() => expect(kit.container.querySelector('[data-skeleton]')).toBeNull())
  await until(() => expect(kit.container.querySelectorAll('figure')).toHaveLength(4))
  expect(kit.container.querySelectorAll('dl > div')).toHaveLength(4)
})

test('a failed load offers a retry that loads again', async () => {
  expectError()
  range.mockRejectedValueOnce(new ApiError(500, 'Boom'))
  renderPage()
  await until(() => expect(kit.container.querySelector('[role="alert"]')).not.toBeNull())
  expect(text()).toContain(t.overview.loadError)

  await click(button(kit.container, t.errors.retry))
  await until(() => expect(text()).toContain('Dune'))
  expect(kit.container.querySelector('[role="alert"]')).toBeNull()
})

test('a period with no screenings links to Screenings and draws no charts or figures', async () => {
  range.mockResolvedValue({ ...overview, totals: zero, days: [], movies: [], slots: [] })
  renderPage()
  await until(() => expect(text()).toContain(t.overview.empty))
  const link = kit.container.querySelector<HTMLAnchorElement>('a[href="/admin/screenings"]')
  expect(link?.textContent).toBe(t.overview.emptyLink)
  expect(kit.container.querySelector('svg')).toBeNull()
  expect(kit.container.querySelector('dl')).toBeNull()
  expect(text()).not.toContain(t.overview.seats.title)
  expect(seats).not.toHaveBeenCalled()
  expect(() => button(kit.container, t.overview.export)).toThrow()
})

test('the seats map is the last chart, full width, with a placeholder of its own', async () => {
  let resolve!: (value: SeatSales) => void
  seats.mockReturnValue(new Promise((r) => (resolve = r)))
  renderPage()
  await until(() => expect(text()).toContain('Dune'))
  expect(kit.container.querySelectorAll('figure')).toHaveLength(3)
  expect(kit.container.querySelector('[role="status"]')!.textContent).toContain(t.overview.seats.loading)

  await act(async () => resolve(seatSales))
  await until(() => expect(kit.container.querySelectorAll('figure')).toHaveLength(4))
  const charts = [...kit.container.querySelectorAll('figure')]
  expect(charts.map((chart) => chart.querySelector('h3')!.textContent)).toEqual([
    t.overview.revenue.title,
    t.overview.films.title,
    t.overview.slots.title,
    t.overview.seats.title,
  ])
  expect(charts[2].closest('.lg\\:grid-cols-2')).not.toBeNull()
  expect(charts[3].closest('.lg\\:grid-cols-2')).toBeNull()
})

test('the seats map follows the period and keeps the chosen hall', async () => {
  renderPage()
  await until(() => expect(text()).toContain(t.overview.seats.title))
  const thirty = periodRange(30)
  expect(seats).toHaveBeenLastCalledWith(thirty.from, thirty.to, undefined)
  setValue(field(kit.container, t.halls.label), 'h2')
  await until(() => expect(seats).toHaveBeenLastCalledWith(thirty.from, thirty.to, 'h2'))

  await click(button(kit.container, t.overview.periods[7]))
  const seven = periodRange(7)
  await until(() => expect(seats).toHaveBeenLastCalledWith(seven.from, seven.to, 'h2'))
})

test('the chosen hall outlives a period without screenings and a failed overview', async () => {
  expectError()
  renderPage()
  await until(() => expect(text()).toContain(t.overview.seats.title))
  setValue(field(kit.container, t.halls.label), 'h2')
  await until(() => expect(seats).toHaveBeenCalledTimes(2))

  range.mockResolvedValueOnce({ ...overview, totals: zero, days: [], movies: [], slots: [] })
  await click(button(kit.container, t.overview.periods[7]))
  await until(() => expect(text()).toContain(t.overview.empty))
  const eight = periodRange(56)
  await click(button(kit.container, t.overview.periods[56]))
  await until(() => expect(seats).toHaveBeenLastCalledWith(eight.from, eight.to, 'h2'))

  kit.client.removeQueries()
  range.mockRejectedValueOnce(new ApiError(500, 'Boom'))
  await click(button(kit.container, t.overview.periods[7]))
  await until(() => expect(text()).toContain(t.overview.loadError))
  const seven = periodRange(7)
  await click(button(kit.container, t.errors.retry))
  await until(() => expect(seats).toHaveBeenLastCalledWith(seven.from, seven.to, 'h2'))
})

test('when only the seats fail, the other charts stay and the retry repeats just that request', async () => {
  expectError()
  seats.mockRejectedValueOnce(new ApiError(500, 'Boom'))
  renderPage()
  await until(() => expect(kit.container.querySelector('[role="alert"]')).not.toBeNull())
  expect(text()).toContain(t.overview.seats.loadError)
  expect(kit.container.querySelectorAll('figure svg[role="img"]')).toHaveLength(3)

  await click(button(kit.container, t.errors.retry))
  await until(() => expect(kit.container.querySelectorAll('figure')).toHaveLength(4))
  expect(seats).toHaveBeenCalledTimes(2)
  expect(range).toHaveBeenCalledTimes(1)
})

test('export downloads the shown period and is disabled while it runs', async () => {
  let finish!: () => void
  vi.mocked(downloadSalesCsv).mockReturnValue(new Promise<void>((r) => (finish = r)))
  renderPage()
  await until(() => expect(text()).toContain('Dune'))

  await click(button(kit.container, t.overview.export))
  const thirty = periodRange(30)
  expect(downloadSalesCsv).toHaveBeenCalledWith(thirty.from, thirty.to)
  const busy = button(kit.container, t.overview.exporting)
  expect(busy.disabled).toBe(true)

  await act(async () => finish())
  await settle()
  expect(button(kit.container, t.overview.export).disabled).toBe(false)
  expect(kit.container.querySelector('[role="alert"]')).toBeNull()
})

test('a failed export shows an error line and the button works again', async () => {
  expectError()
  vi.mocked(downloadSalesCsv).mockRejectedValue(new ApiError(500, 'Boom'))
  renderPage()
  await until(() => expect(text()).toContain('Dune'))

  await click(button(kit.container, t.overview.export))
  await until(() => expect(kit.container.querySelector('[role="alert"]')).not.toBeNull())
  expect(kit.container.querySelector('[role="alert"]')!.textContent).toContain(t.overview.exportFailed)
  expect(button(kit.container, t.overview.export).disabled).toBe(false)
})

test('the box office lists Overview as its first tab', () => {
  kit.render(
    <MemoryRouter initialEntries={['/admin/overview']}>
      <AdminLayout />
    </MemoryRouter>,
  )
  const tabs = [...kit.container.querySelectorAll('nav a')]
  expect(tabs[0].textContent).toBe(t.admin.overview)
  expect(tabs[0].getAttribute('href')).toBe('/admin/overview')
  expect(tabs[0].getAttribute('aria-current')).toBe('page')
})

test('/admin lands on the Overview', async () => {
  const admin: AuthContextValue = {
    status: 'authenticated',
    user: { id: 'u1', email: 'admin@seatline.dev', displayName: 'Admin', roles: ['admin'] },
    login: vi.fn(),
    logout: vi.fn(),
    retry: async () => {},
    hasRole: (...roles) => roles.includes('admin'),
  }
  vi.spyOn(demoApi, 'status').mockResolvedValue({ publicDemo: false, resetEveryHours: null, nextResetAt: null })
  kit.render(
    <AuthContext.Provider value={admin}>
      <MemoryRouter initialEntries={['/admin']}>
        <App />
      </MemoryRouter>
    </AuthContext.Provider>,
  )
  const current = () => kit.container.querySelector(`nav[aria-label="${t.admin.sections}"] a[aria-current="page"]`)
  await until(() => expect(current()?.getAttribute('href')).toBe('/admin/overview'))
  await until(() => expect(kit.container.querySelector('h2')?.textContent).toBe(t.overview.title))
})
