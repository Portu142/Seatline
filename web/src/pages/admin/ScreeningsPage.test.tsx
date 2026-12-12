// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys, type AdminScreening } from '../../lib/catalog'
import { formatTime, nextDays } from '../../lib/dates'
import { button, click, mountAdmin } from './adminTestKit'
import { ScreeningsPage } from './ScreeningsPage'

const hour = 3_600_000
const upcoming: AdminScreening = {
  id: 's1',
  movieId: 'm1',
  auditoriumId: 'a1',
  startsAt: new Date(Date.now() + 2 * hour).toISOString(),
  endsAt: new Date(Date.now() + 4 * hour).toISOString(),
  price: 8,
  status: 'Scheduled',
  movieTitle: 'Dune',
  heldSeats: 0,
  soldSeats: 0,
  paidOrders: 0,
}
const started: AdminScreening = {
  ...upcoming,
  id: 's2',
  movieTitle: 'Alien',
  startsAt: new Date(Date.now() - hour).toISOString(),
  endsAt: new Date(Date.now() + hour).toISOString(),
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
  vi.spyOn(console, 'error').mockImplementation(() => {})
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

function renderPage(rows: AdminScreening[]) {
  kit.client.setQueryData(queryKeys.adminScreenings(nextDays(7)[0]), rows)
  kit.render(<ScreeningsPage />)
}
const cancelName = (s: AdminScreening) => t.screenings.cancelLabel(s.movieTitle, formatTime(s.startsAt))

describe('ScreeningsPage cancel', () => {
  test('a screening without sales asks the plain question', async () => {
    renderPage([upcoming])
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await click(button(kit.container, cancelName(upcoming)))
    expect(confirm).toHaveBeenCalledWith(t.screenings.confirmCancel('Dune', formatTime(upcoming.startsAt)))
  })

  test('a screening with sales warns that buyers are refunded and emailed', async () => {
    const sold = { ...upcoming, paidOrders: 2, soldSeats: 5 }
    renderPage([sold])
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await click(button(kit.container, cancelName(sold)))
    const message = confirm.mock.calls[0][0]!
    expect(message).toBe(t.screenings.confirmCancelWithSales('Dune', formatTime(sold.startsAt), 2, 5))
  })

  test('a screening that has started cannot be cancelled', () => {
    renderPage([started])
    const cancel = button(kit.container, cancelName(started))
    expect(cancel.disabled).toBe(true)
    expect(kit.container.textContent).toContain(t.screenings.alreadyStarted)
  })

  test('a 409 screening_started explains that it has started', async () => {
    renderPage([upcoming])
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(catalogApi, 'cancelScreening').mockRejectedValue(
      new ApiError(409, 'Screening has started.', { title: 'Screening has started.', reason: 'screening_started' }),
    )
    await click(button(kit.container, cancelName(upcoming)))
    const alert = kit.container.querySelector('[role="alert"]')
    expect(alert?.textContent).toBe(t.errors.screeningStarted)
  })

  test('cancelling a screening with counter sales lists what to give back at the counter', async () => {
    renderPage([upcoming])
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(catalogApi, 'cancelScreening').mockResolvedValue({
      ...upcoming,
      status: 'Cancelled',
      counterRefunds: { purchases: 2, cash: 17, card: 8.5 },
    })
    await click(button(kit.container, cancelName(upcoming)))
    expect(kit.container.querySelector('[role="status"]')?.textContent).toBe(
      'Give back at the counter: €17.00 in cash, €8.50 by card (2 purchases).',
    )
  })

  test('nothing extra is shown when no counter purchase was affected', async () => {
    renderPage([upcoming])
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(catalogApi, 'cancelScreening').mockResolvedValue({
      ...upcoming,
      status: 'Cancelled',
      counterRefunds: { purchases: 0, cash: 0, card: 0 },
    })
    await click(button(kit.container, cancelName(upcoming)))
    expect(kit.container.querySelector('[role="status"]')).toBeNull()
  })
})
