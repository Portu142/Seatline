// @vitest-environment jsdom
import { act } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { catalogApi, type AdminScreening } from '../../lib/catalog'
import { counterApi } from '../../lib/counter'
import { formatTime, nextDays } from '../../lib/dates'
import { demoApi } from '../../lib/demo'
import type { Quote, TicketTypeOption } from '../../lib/pricing'
import { pricingApi } from '../../lib/pricing'
import { purchaseApi, type Hold, type MyHold, type SeatMap } from '../../lib/purchase'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { SellPage } from './SellPage'

// No live connection in tests: the seat map is read with plain queries.
vi.mock('../../lib/useSeatUpdates', () => ({ useSeatUpdates: () => {} }))

const hourFromNow = new Date(Date.now() + 3_600_000).toISOString()
const screening = (over: Partial<AdminScreening>): AdminScreening => ({
  id: 'sc1',
  movieId: 'm1',
  auditoriumId: 'a1',
  hallName: 'Hall 2',
  capacity: 104,
  startsAt: hourFromNow,
  endsAt: new Date(Date.now() + 2 * 3_600_000).toISOString(),
  price: 8,
  status: 'Scheduled',
  movieTitle: 'Dune',
  heldSeats: 0,
  soldSeats: 0,
  paidOrders: 0,
  buyersWithoutEmail: 0,
  ...over,
})
const started = screening({
  id: 'sc0',
  movieTitle: 'Alien',
  startsAt: new Date(Date.now() - 3_600_000).toISOString(),
})
const cancelled = screening({ id: 'sc9', movieTitle: 'Heat', status: 'Cancelled' })

const seatMap: SeatMap = {
  screeningId: 'sc1',
  auditoriumId: 'a1',
  lines: 1,
  columns: 2,
  seats: [
    { id: 's1', row: 'A', number: 1, line: 0, column: 0, kind: 'Standard', state: 'available', heldByMe: false },
    { id: 's2', row: 'A', number: 2, line: 0, column: 1, kind: 'Standard', state: 'available', heldByMe: false },
  ],
}
const hold: Hold = {
  holdId: 'h1',
  screeningId: 'sc1',
  seats: [{ id: 's1', row: 'A', number: 1 }],
  expiresAt: new Date(Date.now() + 600_000).toISOString(),
  serverNow: new Date().toISOString(),
}
const types: TicketTypeOption[] = [
  { id: 'general', name: 'General', discountPercent: 0, requiresProof: false, isDefault: true },
  { id: 'senior', name: 'Senior', discountPercent: 50, requiresProof: true, isDefault: false },
]
const quoteOf = (total: number, over: Partial<Quote> = {}): Quote => ({
  lines: [
    {
      seatId: 's1',
      row: 'A',
      number: 1,
      ticketTypeId: 'general',
      ticketTypeName: 'General',
      listPrice: 8,
      paidPrice: total,
    },
  ],
  subtotal: 8,
  discount: 8 - total,
  total,
  couponCode: null,
  couponRejection: null,
  ...over,
})

let kit: ReturnType<typeof mountAdmin>
let holdsNow: MyHold | null
beforeEach(() => {
  kit = mountAdmin()
  holdsNow = null
  vi.spyOn(console, 'error').mockImplementation(() => {})
  vi.spyOn(demoApi, 'status').mockResolvedValue({ publicDemo: false, resetEveryHours: null, nextResetAt: null })
  const today = nextDays(7)[0]
  vi.spyOn(catalogApi, 'adminScreenings').mockImplementation(async (date) =>
    date === today ? [started, screening({}), cancelled] : [],
  )
  vi.spyOn(purchaseApi, 'seatMap').mockResolvedValue(seatMap)
  vi.spyOn(purchaseApi, 'myHold').mockImplementation(async () => holdsNow)
  vi.spyOn(purchaseApi, 'hold').mockImplementation(async () => {
    holdsNow = {
      holdId: hold.holdId,
      seats: hold.seats,
      expiresAt: hold.expiresAt,
      pendingOrderId: null,
      pendingPaymentUrl: null,
    }
    return hold
  })
  vi.spyOn(pricingApi, 'ticketTypes').mockResolvedValue(types)
  vi.spyOn(counterApi, 'quote').mockResolvedValue(quoteOf(8))
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

function mount() {
  kit.render(
    <MemoryRouter>
      <SellPage />
    </MemoryRouter>,
  )
}

async function settle() {
  for (let i = 0; i < 3; i++) {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0))
    })
  }
}

const buttons = () => [...kit.container.querySelectorAll('button')]
const labelled = (text: string) => kit.container.querySelector<SVGGElement>(`[aria-label="${text}"]`)!
const seat = async (row: string, number: number) => {
  const node = labelled(t.screening.seatLabel(row, number, t.screening.seatStates.available))
  await act(async () => {
    node.dispatchEvent(new MouseEvent('click', { bubbles: true }))
  })
}
const alertText = () => kit.container.querySelector('[role="alert"]')?.textContent

async function chooseScreening() {
  mount()
  await settle()
  await click(buttons().find((b) => b.textContent?.includes('Dune'))!)
  await settle()
}

async function holdSeat() {
  await chooseScreening()
  await seat('A', 1)
  await click(button(kit.container, t.screening.continue))
  await settle()
}

describe('SellPage', () => {
  test('lists the screenings still to start, not the started or cancelled ones', async () => {
    mount()
    await settle()
    const text = kit.container.textContent ?? ''
    expect(text).toContain('Dune')
    expect(text).not.toContain('Alien')
    expect(text).not.toContain('Heat')
  })

  test('the list, the sale and the map say which hall it is', async () => {
    mount()
    await settle()
    const pick = buttons().find((b) => b.textContent?.includes('Dune'))!
    expect(pick.textContent).toContain(`${formatTime(hourFromNow)} Hall 2`)
    await click(pick)
    await settle()
    expect(kit.container.querySelector('header')?.textContent).toContain('Hall 2')
    expect(labelled('Seat map of Hall 2')).toBeTruthy()
  })

  test('choosing a screening shows its seat map', async () => {
    await chooseScreening()
    expect(labelled(t.screening.seatLabel('A', 1, t.screening.seatStates.available))).toBeTruthy()
    expect(purchaseApi.seatMap).toHaveBeenCalledWith('sc1')
  })

  test('a hold turned away while the demo resets says so', async () => {
    vi.mocked(purchaseApi.hold).mockRejectedValue(new ApiError(503, 'x', { title: 'Demo restarting' }))
    await holdSeat()
    expect(kit.container.textContent).toContain(t.errors.demoRestarting)
    expect(kit.container.textContent).not.toContain(t.screening.holdFailed)
  })

  test('selecting seats holds them and shows the server total', async () => {
    vi.mocked(counterApi.quote).mockResolvedValue(quoteOf(8))
    await holdSeat()
    expect(purchaseApi.hold).toHaveBeenCalledWith('sc1', ['s1'])
    expect(counterApi.quote).toHaveBeenCalledWith({
      holdId: 'h1',
      seats: [{ seatId: 's1', ticketTypeId: 'general' }],
      couponCode: null,
    })
    expect(kit.container.textContent).toMatch(/€8\.00/)
    expect(buttons().some((b) => b.textContent === t.sell.paidCash)).toBe(true)
    expect(buttons().some((b) => b.textContent === t.sell.paidCard)).toBe(true)
  })

  test('Paid in cash sells the hold with its types, coupon, email and language, then shows the code', async () => {
    const sell = vi
      .spyOn(counterApi, 'sell')
      .mockResolvedValue({ orderId: 'o1', code: 'ABCD1234', total: 4, seats: [{ row: 'A', number: 1 }] })
    vi.mocked(counterApi.quote).mockResolvedValue(quoteOf(4))
    await holdSeat()
    setValue(field(kit.container, t.sell.emailLabel), ' ana@seatline.dev ')
    await click(button(kit.container, t.sell.paidCash))
    expect(sell).toHaveBeenCalledExactlyOnceWith({
      holdId: 'h1',
      seats: [{ seatId: 's1', ticketTypeId: 'general' }],
      couponCode: undefined,
      paymentMethod: 'cash',
      email: 'ana@seatline.dev',
      language: 'en',
    })
    const status = kit.container.querySelector('[role="status"]')
    expect(status?.textContent).toContain(t.sell.done('ABCD1234'))
    expect(kit.container.textContent).toContain('A1')
    expect(kit.container.textContent).toMatch(/€4\.00/)
    expect(buttons().some((b) => b.textContent === t.sell.print)).toBe(true)
    expect(buttons().some((b) => b.textContent === t.sell.newSale)).toBe(true)
  })

  test('the staff choose the language of the tickets email', async () => {
    const sell = vi
      .spyOn(counterApi, 'sell')
      .mockResolvedValue({ orderId: 'o1', code: 'ABCD1234', total: 8, seats: [{ row: 'A', number: 1 }] })
    await holdSeat()
    expect(field(kit.container, t.sell.emailLanguage).value).toBe('en')
    setValue(field(kit.container, t.sell.emailLanguage), 'es')
    await click(button(kit.container, t.sell.paidCash))
    expect(sell.mock.calls[0][0]).toMatchObject({ language: 'es' })
  })

  test('Paid by card sends card, and no email when none was typed', async () => {
    const sell = vi
      .spyOn(counterApi, 'sell')
      .mockResolvedValue({ orderId: 'o1', code: 'ABCD1234', total: 8, seats: [{ row: 'A', number: 1 }] })
    await holdSeat()
    await click(button(kit.container, t.sell.paidCard))
    expect(sell.mock.calls[0][0]).toMatchObject({ holdId: 'h1', paymentMethod: 'card', email: undefined })
  })

  test('Print tickets opens the admin PDF in a new tab with the bearer token', async () => {
    vi.spyOn(counterApi, 'sell').mockResolvedValue({
      orderId: 'o1',
      code: 'ABCD1234',
      total: 8,
      seats: [{ row: 'A', number: 1 }],
    })
    const pdf = vi.spyOn(counterApi, 'ticketsPdf').mockResolvedValue(new Blob(['%PDF'], { type: 'application/pdf' }))
    const tab = { location: { href: '' }, close: vi.fn() }
    const open = vi.spyOn(window, 'open').mockReturnValue(tab as unknown as Window)
    URL.createObjectURL = vi.fn(() => 'blob:tickets')
    await holdSeat()
    await click(button(kit.container, t.sell.paidCash))
    await click(button(kit.container, t.sell.print))
    expect(pdf).toHaveBeenCalledWith('o1')
    expect(open).toHaveBeenCalledWith('', '_blank')
    expect(tab.location.href).toBe('blob:tickets')
  })

  test('New sale returns to an empty selection on the same screening', async () => {
    vi.spyOn(counterApi, 'sell').mockResolvedValue({
      orderId: 'o1',
      code: 'ABCD1234',
      total: 8,
      seats: [{ row: 'A', number: 1 }],
    })
    await holdSeat()
    await click(button(kit.container, t.sell.paidCash))
    await click(button(kit.container, t.sell.newSale))
    await settle()
    expect(kit.container.querySelector('[role="status"]')).toBeNull()
    expect(labelled(t.screening.seatLabel('A', 2, t.screening.seatStates.available))).toBeTruthy()
    expect(kit.container.textContent).toContain(t.screening.empty(8))
    expect(buttons().some((b) => b.textContent === t.sell.paidCash)).toBe(false)
  })

  test('seats taken meanwhile shows the message and reloads the map', async () => {
    vi.spyOn(counterApi, 'sell').mockRejectedValue(new ApiError(409, 'x', { title: 'Seats not available.' }))
    await holdSeat()
    const loads = vi.mocked(purchaseApi.seatMap).mock.calls.length
    await click(button(kit.container, t.sell.paidCash))
    expect(alertText()).toBe(t.sell.seatsTaken)
    expect(vi.mocked(purchaseApi.seatMap).mock.calls.length).toBeGreaterThan(loads)
  })

  test('a refused coupon shows the existing coupon message', async () => {
    vi.spyOn(counterApi, 'sell').mockRejectedValue(
      new ApiError(409, 'x', { title: 'Coupon not accepted.', reason: 'expired' }),
    )
    await holdSeat()
    await click(button(kit.container, t.sell.paidCard))
    expect(alertText()).toBe(t.pricing.rejection.expired)
  })

  test('an invalid email blocks both pay buttons with an inline message', async () => {
    const sell = vi.spyOn(counterApi, 'sell')
    await holdSeat()
    setValue(field(kit.container, t.sell.emailLabel), 'ana@')
    expect(button(kit.container, t.sell.paidCash).disabled).toBe(true)
    expect(button(kit.container, t.sell.paidCard).disabled).toBe(true)
    expect(kit.container.textContent).toContain(t.sell.emailInvalid)
    await click(button(kit.container, t.sell.paidCash))
    expect(sell).not.toHaveBeenCalled()
  })

  test('in the public demo the email field carries the warning', async () => {
    vi.mocked(demoApi.status).mockResolvedValue({ publicDemo: true, resetEveryHours: 24, nextResetAt: null })
    await holdSeat()
    const warning = 'Public demo: do not enter real emails or passwords you use elsewhere.'
    const described = () =>
      field(kit.container, t.sell.emailLabel)
        .getAttribute('aria-describedby')!
        .split(' ')
        .map((id) => kit.container.querySelector(`[id="${id}"]`)?.textContent)
    expect(described()).toEqual([warning])
    setValue(field(kit.container, t.sell.emailLabel), 'ana@')
    expect(described()).toEqual([t.sell.emailInvalid, warning])
  })

  test('outside the public demo the email field has no warning', async () => {
    await holdSeat()
    expect(kit.container.textContent).not.toContain('do not enter real emails')
    expect(field(kit.container, t.sell.emailLabel).getAttribute('aria-describedby')).toBeNull()
  })

  test('Sell is the first tab and its copy is English by default', () => {
    expect(t.admin.sell).toBe('Sell')
    expect(t.sell.paidCash).toBe('Paid in cash')
    expect(t.sell.paidCard).toBe('Paid by card')
    expect(t.sell.done('ABCD1234')).toBe('Sale complete. Purchase code ABCD1234.')
    expect(t.sell.print).toBe('Print tickets')
    expect(t.sell.newSale).toBe('New sale')
  })
})
