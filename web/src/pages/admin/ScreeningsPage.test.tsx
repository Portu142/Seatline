// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys, type AdminScreening, type Auditorium, type Movie } from '../../lib/catalog'
import { formatTime, nextDays } from '../../lib/dates'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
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
  buyersWithoutEmail: 0,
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

const editName = (s: AdminScreening) => t.screenings.editLabel(s.movieTitle, formatTime(s.startsAt))
const cancelledRow: AdminScreening = { ...upcoming, id: 's3', movieTitle: 'Heat', status: 'Cancelled' }

describe('ScreeningsPage edit', () => {
  const withForm = (rows: AdminScreening[]) => {
    kit.client.setQueryData(queryKeys.movies, [
      { id: 'm1', title: 'Dune', durationMinutes: 120, titleEs: null },
    ] as Movie[])
    kit.client.setQueryData(queryKeys.auditoriums, [
      { id: 'a1', name: 'Hall 1', rows: 10, seatsPerRow: 20, seats: [] },
    ] as Auditorium[])
    renderPage(rows)
  }

  test('a scheduled screening that has not started has an Edit button next to Cancel', () => {
    withForm([upcoming])
    const edit = button(kit.container, editName(upcoming))
    expect(edit.textContent).toBe(t.screenings.edit)
    expect(edit.parentElement).toBe(button(kit.container, cancelName(upcoming)).parentElement)
  })

  test('started and cancelled rows cannot be edited', () => {
    withForm([started, cancelledRow])
    expect(() => button(kit.container, editName(started))).toThrow()
    expect(() => button(kit.container, editName(cancelledRow))).toThrow()
  })

  test('Edit opens the form for that screening', async () => {
    withForm([upcoming])
    await click(button(kit.container, editName(upcoming)))
    const dialog = kit.container.querySelector('dialog')!
    expect(dialog.textContent).toContain(t.screeningForm.editTitle)
    expect(field(dialog, t.screeningForm.price).value).toBe('8')
  })

  test('after a save the list is read again and a status says what happened', async () => {
    withForm([upcoming])
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue({ ...upcoming, price: 9 })
    const list = vi.spyOn(catalogApi, 'adminScreenings').mockResolvedValue([{ ...upcoming, price: 9 }])
    await click(button(kit.container, editName(upcoming)))
    const dialog = kit.container.querySelector('dialog')!
    setValue(field(dialog, t.screeningForm.price), '9')
    await click(button(dialog, t.screeningForm.save))
    expect(update).toHaveBeenCalledOnce()
    expect(list).toHaveBeenCalled()
    expect(kit.container.querySelector('dialog')).toBeNull()
    expect(kit.container.textContent).toContain(t.screenings.saved)
  })
})
