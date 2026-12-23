// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { catalogApi, queryKeys, type AdminScreening, type Auditorium, type Movie } from '../../lib/catalog'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { ScreeningForm } from './ScreeningForm'

const hour = 3_600_000
const movies = [
  { id: 'm1', title: 'Dune', durationMinutes: 120, titleEs: null },
  { id: 'm2', title: 'Alien', durationMinutes: 100, titleEs: null },
] as Movie[]
const hall = { id: 'a1', name: 'Hall 1', lines: 10, columns: 21, capacity: 200, active: true, seats: [] } as Auditorium

/** 16:00 UTC on 15 June 2099 is 18:00 in Madrid (CEST) and 12:00 in New York. */
const FAR = '2099-06-15T16:00:00.000Z'
const screening = (over: Partial<AdminScreening> = {}): AdminScreening => ({
  id: 's1',
  movieId: 'm1',
  auditoriumId: 'a1',
  hallName: 'Hall 1',
  capacity: 200,
  startsAt: FAR,
  endsAt: '2099-06-15T18:15:00.000Z',
  price: 8.5,
  status: 'Scheduled',
  movieTitle: 'Dune',
  heldSeats: 0,
  soldSeats: 0,
  paidOrders: 0,
  buyersWithoutEmail: 0,
  ...over,
})

/** The cinema's yyyy-MM-dd and HH:mm for an instant, worked out independently of the code under test. */
function madrid(iso: string) {
  const p = Object.fromEntries(
    new Intl.DateTimeFormat('en-CA', {
      timeZone: 'Europe/Madrid',
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hourCycle: 'h23',
    })
      .formatToParts(new Date(iso))
      .map((x) => [x.type, x.value]),
  )
  return { date: `${p.year}-${p.month}-${p.day}`, time: `${p.hour}:${p.minute}` }
}

let kit: ReturnType<typeof mountAdmin>
const onDone = vi.fn()
beforeEach(() => {
  vi.stubEnv('TZ', 'America/New_York')
  kit = mountAdmin()
  kit.client.setQueryData(queryKeys.movies, movies)
  kit.client.setQueryData(queryKeys.auditoriums, [hall])
  vi.spyOn(console, 'error').mockImplementation(() => {})
  onDone.mockReset()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
  vi.unstubAllEnvs()
})

const open = (s: AdminScreening) => kit.render(<ScreeningForm defaultDate="2099-06-15" screening={s} onDone={onDone} />)
const movieSelect = () => field(kit.container, t.screeningForm.movie) as HTMLSelectElement
const dateInput = () => field(kit.container, t.screeningForm.date)
const timeInput = () => field(kit.container, t.screeningForm.startTime)
const priceInput = () => field(kit.container, t.screeningForm.price)
const save = () => button(kit.container, t.screeningForm.save)
const text = () => kit.container.textContent ?? ''

describe('ScreeningForm in edit mode', () => {
  test('is filled with the film, the cinema date and time (not the device ones) and the price', () => {
    open(screening())
    expect(movieSelect().value).toBe('m1')
    expect(dateInput().value).toBe('2099-06-15')
    expect(timeInput().value).toBe('18:00')
    expect(priceInput().value).toBe('8.5')
    expect(text()).toContain(t.screeningForm.endsAt('Hall 1', '20:15', 15))
  })

  test('saving unchanged sends the same instant', async () => {
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening())
    await click(save())
    expect(update).toHaveBeenCalledWith('s1', { movieId: 'm1', startsAt: FAR, price: 8.5 })
    expect(onDone).toHaveBeenCalledWith(t.screenings.saved)
  })

  test('a changed time is sent as the cinema time the admin typed', async () => {
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening())
    setValue(timeInput(), '20:30')
    await click(save())
    expect(update.mock.calls[0][1].startsAt).toBe('2099-06-15T18:30:00.000Z')
  })

  test('the film of a screening with sales is locked, says why, and is still sent', async () => {
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening({ soldSeats: 2, paidOrders: 1 }))
    expect(movieSelect().disabled).toBe(true)
    expect(text()).toContain(t.screeningForm.movieLocked)
    setValue(priceInput(), '9')
    await click(save())
    expect(update.mock.calls[0][1].movieId).toBe('m1')
  })

  test('held seats lock the film too', () => {
    open(screening({ heldSeats: 1 }))
    expect(movieSelect().disabled).toBe(true)
  })

  test('without sales the film can change and nothing is confirmed', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening())
    expect(movieSelect().disabled).toBe(false)
    setValue(movieSelect(), 'm2')
    setValue(timeInput(), '19:00')
    await click(save())
    expect(confirm).not.toHaveBeenCalled()
    expect(update.mock.calls[0][1].movieId).toBe('m2')
  })

  test('a time change with buyers says who will be told and waits for a yes', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening({ soldSeats: 5, paidOrders: 3, buyersWithoutEmail: 0 }))
    setValue(timeInput(), '20:30')
    await click(save())
    expect(confirm).toHaveBeenCalledWith('5 seats are sold to 3 buyers. 3 will get an email with the new time.')
    expect(update).not.toHaveBeenCalled()
    confirm.mockReturnValue(true)
    await click(save())
    expect(update).toHaveBeenCalledOnce()
  })

  test('counter buyers without an email are named in the confirmation', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
    open(screening({ soldSeats: 6, paidOrders: 4, buyersWithoutEmail: 2 }))
    setValue(timeInput(), '20:30')
    await click(save())
    expect(confirm).toHaveBeenCalledWith(
      '6 seats are sold to 4 buyers. 2 will get an email with the new time. ' +
        '2 counter purchases have no email: tell them at the box office.',
    )
  })

  test('a price-only change with buyers is not confirmed and says it applies to new sales only', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening({ soldSeats: 2, paidOrders: 1 }))
    expect(text()).not.toContain(t.screeningForm.priceNote)
    setValue(priceInput(), '9')
    expect(text()).toContain(t.screeningForm.priceNote)
    await click(save())
    expect(confirm).not.toHaveBeenCalled()
    expect(update).toHaveBeenCalledOnce()
    expect(onDone).toHaveBeenCalledWith(t.screenings.saved)
  })

  test('the status after moving a screening counts the buyers who will be told', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening({ soldSeats: 6, paidOrders: 4, buyersWithoutEmail: 1 }))
    setValue(timeInput(), '20:30')
    await click(save())
    expect(onDone).toHaveBeenCalledWith('Saved. 3 buyers will be told.')
  })

  test('the status counts the notices the server wrote, not the list snapshot', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue({ ...screening(), notified: 2 })
    open(screening({ soldSeats: 6, paidOrders: 4, buyersWithoutEmail: 1 }))
    setValue(timeInput(), '20:30')
    await click(save())
    expect(onDone).toHaveBeenCalledWith('Saved. 2 buyers will be told.')
  })

  test('moving back to a time the customers already know says nothing about notices', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue({ ...screening(), notified: 0 })
    open(screening({ soldSeats: 6, paidOrders: 4, buyersWithoutEmail: 1 }))
    setValue(timeInput(), '20:30')
    await click(save())
    expect(onDone).toHaveBeenCalledWith(t.screenings.saved)
  })

  test('with buyers, a new time within 2 hours of now is refused before saving', async () => {
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening({ soldSeats: 2, paidOrders: 1 }))
    const soon = madrid(new Date(Date.now() + hour).toISOString())
    setValue(dateInput(), soon.date)
    setValue(timeInput(), soon.time)
    expect(text()).toContain(t.screeningForm.tooClose)
    expect(save().disabled).toBe(true)
    await click(save())
    expect(update).not.toHaveBeenCalled()
  })

  test('with buyers, moving a screening that starts within 2 hours is refused', () => {
    const start = new Date(Date.now() + hour).toISOString()
    open(screening({ soldSeats: 2, paidOrders: 1, startsAt: start }))
    expect(text()).not.toContain(t.screeningForm.tooClose)
    setValue(timeInput(), '23:00')
    expect(text()).toContain(t.screeningForm.tooClose)
    expect(save().disabled).toBe(true)
  })

  test('with buyers, a price change is fine even when the screening starts within 2 hours', async () => {
    const start = new Date(Date.now() + hour).toISOString()
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening({ soldSeats: 2, paidOrders: 1, startsAt: start }))
    setValue(priceInput(), '9')
    expect(save().disabled).toBe(false)
    await click(save())
    expect(update).toHaveBeenCalledOnce()
  })

  test('without buyers the 2 hour rule does not apply', () => {
    const start = new Date(Date.now() + 3 * hour).toISOString()
    open(screening({ startsAt: start }))
    const soon = madrid(new Date(Date.now() + hour).toISOString())
    setValue(dateInput(), soon.date)
    setValue(timeInput(), soon.time)
    expect(text()).not.toContain(t.screeningForm.tooClose)
    expect(save().disabled).toBe(false)
  })

  test('a time in the past is still refused', async () => {
    const update = vi.spyOn(catalogApi, 'updateScreening').mockResolvedValue(screening())
    open(screening())
    const past = madrid(new Date(Date.now() - 3 * hour).toISOString())
    setValue(dateInput(), past.date)
    setValue(timeInput(), past.time)
    await click(save())
    expect(text()).toContain(t.screeningForm.errors.past)
    expect(update).not.toHaveBeenCalled()
  })

  test.each([
    ['screening_started', t.screeningForm.refusals.screening_started],
    ['screening_cancelled', t.screeningForm.refusals.screening_cancelled],
    ['has_sales', t.screeningForm.refusals.has_sales],
    ['too_close', t.screeningForm.tooClose],
    ['sale_in_progress', t.screeningForm.refusals.sale_in_progress],
    ['overlap', t.screeningForm.overlap('Hall 1')],
  ])('a 409 %s explains itself', async (reason, message) => {
    vi.spyOn(catalogApi, 'updateScreening').mockRejectedValue(
      new ApiError(409, 'x', { title: 'x', detail: 'Hall 1 is busy from 18:00 to 20:15 with Dune', reason }),
    )
    open(screening())
    await click(save())
    expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe(message)
    expect(onDone).not.toHaveBeenCalled()
  })

  test.each([[{ reason: 'whatever' }], [{}]])(
    'a 409 with an unknown or missing reason is not called an overlap (%o)',
    async (body) => {
      vi.spyOn(catalogApi, 'updateScreening').mockRejectedValue(new ApiError(409, 'x', body))
      open(screening())
      await click(save())
      const shown = kit.container.querySelector('[role="alert"]')?.textContent
      expect(shown).toBe(t.screeningForm.refusals.unknown)
      expect(shown).not.toBe(t.screeningForm.overlap('Hall 1'))
    },
  )

  test('the sale_in_progress message tells the admin to try again', () => {
    expect(t.screeningForm.refusals.sale_in_progress).toBe(
      'A sale is being completed for this screening. Try again in a moment.',
    )
  })

  test('a 409 refreshes the list behind the form', async () => {
    const invalidate = vi.spyOn(kit.client, 'invalidateQueries')
    vi.spyOn(catalogApi, 'updateScreening').mockRejectedValue(new ApiError(409, 'x', { reason: 'has_sales' }))
    open(screening())
    await click(save())
    expect(invalidate).toHaveBeenCalled()
  })

  test('a 404 or an unknown 400 gets the generic message', async () => {
    vi.spyOn(catalogApi, 'updateScreening').mockRejectedValue(
      new ApiError(404, 'Screening not found.', { title: 'Screening not found.' }),
    )
    open(screening())
    await click(save())
    expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe(t.errors.notFound)
  })
})

describe('ScreeningForm and the halls', () => {
  const second = { ...hall, id: 'a2', name: 'Hall 2' }
  const closed = { ...hall, id: 'a0', name: 'Hall 0', active: false }
  const add = (halls: Auditorium[]) => {
    kit.client.setQueryData(queryKeys.auditoriums, halls)
    kit.render(<ScreeningForm defaultDate="2099-06-15" onDone={onDone} />)
  }
  const hallSelect = () => field(kit.container, 'Hall') as HTMLSelectElement
  const hallText = () => kit.container.querySelector('dd')?.textContent
  const fill = () => {
    setValue(movieSelect(), 'm1')
    setValue(timeInput(), '18:00')
  }
  const submit = () => click(button(kit.container, t.screenings.add))

  test('offers the active halls, the first one chosen', () => {
    add([closed, hall, second])
    expect([...hallSelect().options].map((option) => option.textContent)).toEqual(['Hall 1', 'Hall 2'])
    expect(hallSelect().value).toBe('a1')
    fill()
    expect(text()).toContain(t.screeningForm.endsAt('Hall 1', '20:15', 15))
  })

  test('sends the first hall when nobody touches the select', async () => {
    const create = vi.spyOn(catalogApi, 'createScreening').mockResolvedValue(screening())
    add([closed, hall, second])
    fill()
    await submit()
    expect(create.mock.calls[0][0].auditoriumId).toBe('a1')
  })

  test('sends the chosen hall, and the end time and overlap texts name it', async () => {
    const create = vi.spyOn(catalogApi, 'createScreening').mockRejectedValue(new ApiError(409, 'x', {}))
    add([hall, second])
    setValue(hallSelect(), 'a2')
    expect(text()).toContain(t.screeningForm.endPending('Hall 2'))
    fill()
    expect(text()).toContain(t.screeningForm.endsAt('Hall 2', '20:15', 15))
    await submit()
    expect(create.mock.calls[0][0].auditoriumId).toBe('a2')
    const alert = () => kit.container.querySelector('[role="alert"]')?.textContent
    expect(alert()).toBe('It overlaps another screening in Hall 2, counting the cleaning time between them.')
    // The message is about the hall that was refused, not the one chosen afterwards.
    setValue(hallSelect(), 'a1')
    expect(alert()).toContain('Hall 2')
  })

  const third = { ...hall, id: 'a3', name: 'Hall 3' }
  const refused = 'Hall 2 no longer takes new screenings. Check the hall and try again.'
  const alerts = () => [...kit.container.querySelectorAll('[role="alert"]')].map((node) => node.textContent)
  /** The list of halls is read again, as after a refusal or when the connection comes back. */
  const refetch = (halls: Auditorium[]) =>
    act(async () => {
      kit.client.setQueryData(queryKeys.auditoriums, halls)
      await new Promise((resolve) => setTimeout(resolve, 0))
    })

  test('a chosen hall that is no longer offered leaves no choice, and nothing is sent until one is made', async () => {
    const create = vi.spyOn(catalogApi, 'createScreening').mockResolvedValue(screening())
    add([hall, second, third])
    setValue(hallSelect(), 'a2')
    fill()
    await refetch([hall, { ...second, active: false }, third])
    expect(hallSelect().value).toBe('')
    expect(hallSelect().getAttribute('aria-invalid')).toBe('true')
    expect(alerts()).toEqual([refused])
    await submit()
    expect(create).not.toHaveBeenCalled()
    expect(document.activeElement).toBe(hallSelect())
    setValue(hallSelect(), 'a3')
    expect(alerts()).toEqual([])
    await submit()
    expect(create.mock.calls[0][0].auditoriumId).toBe('a3')
  })

  test('with a single hall left it still has to be chosen', async () => {
    const create = vi.spyOn(catalogApi, 'createScreening').mockResolvedValue(screening())
    add([hall, second])
    setValue(hallSelect(), 'a2')
    fill()
    await refetch([hall])
    expect(hallSelect().value).toBe('')
    await submit()
    expect(create).not.toHaveBeenCalled()
  })

  test('while nobody has chosen, the first active hall is the one', async () => {
    add([hall, second, third])
    await refetch([second, third])
    expect(hallSelect().value).toBe('a2')
    expect(alerts()).toEqual([])
  })

  test('a list of halls that cannot be read again keeps the form and the message', async () => {
    vi.spyOn(catalogApi, 'createScreening').mockRejectedValue(
      new ApiError(400, 'x', { title: 'x', errors: { AuditoriumId: ['Auditorium is not active.'] } }),
    )
    vi.spyOn(catalogApi, 'auditoriums').mockRejectedValue(new TypeError('offline'))
    add([hall, second])
    setValue(hallSelect(), 'a2')
    fill()
    await submit()
    expect(alerts()).toEqual([refused])
    expect(hallSelect().value).toBe('')
    expect(timeInput().value).toBe('18:00')
  })

  test('without any list of halls the error can be retried', async () => {
    kit.client.removeQueries({ queryKey: queryKeys.auditoriums })
    const read = vi.spyOn(catalogApi, 'auditoriums').mockRejectedValue(new TypeError('offline'))
    kit.render(<ScreeningForm defaultDate="2099-06-15" onDone={onDone} />)
    await vi.waitFor(() => expect(alerts()).toHaveLength(1))
    read.mockResolvedValue([hall])
    await click(button(kit.container, t.errors.retry))
    await vi.waitFor(() => expect(hallText()).toBe('Hall 1'))
  })

  test('editing does not need the list of halls', () => {
    kit.client.removeQueries({ queryKey: queryKeys.auditoriums })
    const read = vi.spyOn(catalogApi, 'auditoriums').mockRejectedValue(new TypeError('offline'))
    open(screening())
    expect(hallText()).toBe('Hall 1')
    expect(read).not.toHaveBeenCalled()
  })

  test('a hall refused by the server is named, and another one has to be chosen', async () => {
    const create = vi
      .spyOn(catalogApi, 'createScreening')
      .mockRejectedValue(
        new ApiError(400, 'x', { title: 'x', errors: { AuditoriumId: ['Auditorium is not active.'] } }),
      )
    vi.spyOn(catalogApi, 'auditoriums').mockResolvedValue([hall, { ...second, active: false }])
    add([hall, second])
    setValue(hallSelect(), 'a2')
    fill()
    await submit()
    expect(alerts()).toEqual([refused])
    expect(hallSelect().value).toBe('')
    expect(timeInput().value).toBe('18:00')
    await submit()
    expect(create).toHaveBeenCalledOnce()
  })

  test('a 400 about another field keeps the general message', async () => {
    vi.spyOn(catalogApi, 'createScreening').mockRejectedValue(
      new ApiError(400, 'x', { title: 'x', errors: { StartsAt: ['StartsAt must be in the future.'] } }),
    )
    add([hall, second])
    fill()
    await submit()
    expect(kit.container.querySelector('[role="alert"]')?.textContent).toBe(t.errors.invalid)
  })

  test('one active hall is shown as text', async () => {
    const create = vi.spyOn(catalogApi, 'createScreening').mockResolvedValue(screening())
    add([closed, second])
    expect(hallText()).toBe('Hall 2')
    expect(() => hallSelect()).toThrow()
    fill()
    await submit()
    expect(create.mock.calls[0][0].auditoriumId).toBe('a2')
  })

  test('without an active hall there is nothing to schedule in', () => {
    add([closed])
    expect(text()).toBe(t.screeningForm.noAuditorium)
  })

  test('editing shows the hall of the screening as text, also when it is not active', () => {
    kit.client.setQueryData(queryKeys.auditoriums, [closed, hall, second])
    open(screening({ auditoriumId: 'a0', hallName: 'Hall 0' }))
    expect(hallText()).toBe('Hall 0')
    expect(() => hallSelect()).toThrow()
    expect(text()).toContain(t.screeningForm.endsAt('Hall 0', '20:15', 15))
  })
})
