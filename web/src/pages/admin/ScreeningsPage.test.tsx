// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys, type AdminScreening, type Auditorium, type Movie } from '../../lib/catalog'
import { cinemaDays, formatCinemaTime, formatDay } from '../../lib/dates'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { ScreeningsPage } from './ScreeningsPage'

const hour = 3_600_000
const upcoming: AdminScreening = {
  id: 's1',
  movieId: 'm1',
  auditoriumId: 'a1',
  hallName: 'Hall 3',
  capacity: 46,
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
  kit.client.setQueryData(queryKeys.adminScreenings(cinemaDays(7)[0]), rows)
  kit.render(<ScreeningsPage />)
}
const cancelName = (s: AdminScreening) =>
  t.screenings.cancelLabel(s.movieTitle, formatCinemaTime(s.startsAt), s.hallName)

describe('ScreeningsPage list', () => {
  test('says the hall of each screening, on a phone and in the table', () => {
    renderPage([upcoming])
    expect(kit.container.querySelector('ul li')?.textContent).toContain('Hall 3')
    expect([...kit.container.querySelectorAll('tbody td')].map((td) => td.textContent)).toContain('Hall 3')
  })

  test('the sold bar is measured against the capacity of its hall', () => {
    renderPage([{ ...upcoming, soldSeats: 23 }])
    expect(kit.container.querySelector<HTMLElement>('tbody [style*="width"]')?.style.width).toBe('50%')
  })
})

describe('ScreeningsPage with the same film at the same time in two halls', () => {
  const time = formatCinemaTime(upcoming.startsAt)
  const twin: AdminScreening = { ...upcoming, id: 's9', auditoriumId: 'a2', hallName: 'Hall 2' }

  test('the buttons of each one have their own name', () => {
    renderPage([upcoming, twin])
    const names = [...kit.container.querySelectorAll('tbody button')].map((b) => b.getAttribute('aria-label'))
    expect(names).toEqual([
      `Edit Dune at ${time} in Hall 3`,
      `Cancel Dune at ${time} in Hall 3`,
      `Edit Dune at ${time} in Hall 2`,
      `Cancel Dune at ${time} in Hall 2`,
    ])
  })

  test('the question names the hall of the screening being cancelled', async () => {
    renderPage([upcoming, { ...twin, paidOrders: 1, soldSeats: 2 }])
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await click(button(kit.container, `Cancel Dune at ${time} in Hall 3`))
    await click(button(kit.container, `Cancel Dune at ${time} in Hall 2`))
    expect(confirm.mock.calls.map(([question]) => question)).toEqual([
      `Cancel the screening of "Dune" at ${time} in Hall 3?`,
      `Cancel "Dune" at ${time} in Hall 2? 1 purchase (2 seats) will be refunded in full.`,
    ])
  })
})

describe('ScreeningsPage cancel', () => {
  test('a screening without sales asks the plain question', async () => {
    renderPage([upcoming])
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await click(button(kit.container, cancelName(upcoming)))
    expect(confirm).toHaveBeenCalledWith(
      t.screenings.confirmCancel('Dune', formatCinemaTime(upcoming.startsAt), 'Hall 3'),
    )
  })

  test('a screening with sales warns that buyers are refunded and emailed', async () => {
    const sold = { ...upcoming, paidOrders: 2, soldSeats: 5 }
    renderPage([sold])
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    await click(button(kit.container, cancelName(sold)))
    const message = confirm.mock.calls[0][0]!
    expect(message).toBe(t.screenings.confirmCancelWithSales('Dune', formatCinemaTime(sold.startsAt), 'Hall 3', 2, 5))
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

const editName = (s: AdminScreening) => t.screenings.editLabel(s.movieTitle, formatCinemaTime(s.startsAt), s.hallName)
const cancelledRow: AdminScreening = { ...upcoming, id: 's3', movieTitle: 'Heat', status: 'Cancelled' }

describe('ScreeningsPage edit', () => {
  const withForm = (rows: AdminScreening[]) => {
    kit.client.setQueryData(queryKeys.movies, [
      { id: 'm1', title: 'Dune', durationMinutes: 120, titleEs: null },
    ] as Movie[])
    kit.client.setQueryData(queryKeys.auditoriums, [
      { id: 'a1', name: 'Hall 1', lines: 10, columns: 21, capacity: 200, active: true, seats: [] },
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

describe('ScreeningsPage in cinema time', () => {
  afterEach(() => vi.unstubAllEnvs())

  test('on a device in New York a row shows its Madrid time and sits under its Madrid day', async () => {
    vi.stubEnv('TZ', 'America/New_York')
    // 16:00 UTC is 17:00 in Madrid in winter and 11:00 or 12:00 in New York.
    const day = cinemaDays(7)[1]
    const row: AdminScreening = {
      ...upcoming,
      startsAt: day + 'T16:00:00.000Z',
      endsAt: day + 'T18:00:00.000Z',
    }
    vi.spyOn(catalogApi, 'adminScreenings').mockImplementation(async (d) => (d === day ? [row] : []))
    renderPage([])
    await click(button(kit.container, formatDay(day)))
    const timeCell = kit.container.querySelector('tbody td')!
    expect(timeCell.textContent).toContain('17:00')
    expect(timeCell.textContent).toContain(t.screenings.until('19:00'))
    expect(() => button(kit.container, t.screenings.cancelLabel('Dune', '17:00', 'Hall 3'))).not.toThrow()
  })

  test('the first day tab is the cinema day, whatever the device day is', () => {
    vi.stubEnv('TZ', 'Pacific/Kiritimati')
    expect(cinemaDays(2, new Date('2026-12-21T23:30:00Z'))).toEqual(['2026-12-22', '2026-12-23'])
  })
})

describe('ScreeningsPage form follows the list', () => {
  const withForm = () => {
    kit.client.setQueryData(queryKeys.movies, [
      { id: 'm1', title: 'Dune', durationMinutes: 120, titleEs: null },
    ] as Movie[])
    kit.client.setQueryData(queryKeys.auditoriums, [
      { id: 'a1', name: 'Hall 1', lines: 10, columns: 21, capacity: 200, active: true, seats: [] },
    ] as Auditorium[])
    renderPage([upcoming])
  }
  const edit = () =>
    button(kit.container, t.screenings.editLabel('Dune', formatCinemaTime(upcoming.startsAt), 'Hall 3'))

  test('after a refused save the refreshed row updates the film lock', async () => {
    withForm()
    const sold = { ...upcoming, soldSeats: 2, paidOrders: 1 }
    vi.spyOn(catalogApi, 'adminScreenings').mockResolvedValue([sold])
    vi.spyOn(catalogApi, 'updateScreening').mockRejectedValue(new ApiError(409, 'x', { reason: 'has_sales' }))
    await click(edit())
    const dialog = kit.container.querySelector('dialog')!
    expect(field(dialog, t.screeningForm.movie).hasAttribute('disabled')).toBe(false)
    await click(button(dialog, t.screeningForm.save))
    expect(field(dialog, t.screeningForm.movie).hasAttribute('disabled')).toBe(true)
  })

  test('opening Add screening clears the saved status', async () => {
    withForm()
    vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(upcoming)
    vi.spyOn(catalogApi, 'adminScreenings').mockResolvedValue([upcoming])
    await click(edit())
    await click(button(kit.container.querySelector('dialog')!, t.screeningForm.save))
    expect(kit.container.textContent).toContain(t.screenings.saved)
    await click(button(kit.container, t.screenings.add))
    expect(kit.container.textContent).not.toContain(t.screenings.saved)
  })
})
