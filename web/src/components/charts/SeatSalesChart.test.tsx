// @vitest-environment jsdom
import { act, useState } from 'react'
import { afterEach, beforeEach, describe, expect, test, vi, type MockInstance } from 'vitest'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { overviewApi, type HallSeatSales, type SeatSales, type SeatSalesSeat } from '../../lib/overview'
import { button, click, field, mountAdmin, setValue, until } from '../../pages/admin/adminTestKit'
import { SeatSalesChart } from './SeatSalesChart'

const seat = (row: string, number: number, line: number, column: number, sold: number): SeatSalesSeat => ({
  id: `${row}${number}`,
  row,
  number,
  line,
  column,
  kind: 'Standard',
  sold,
})

/** Row B, with a gap in it, sells 80%, row A 60% and row C 5%. */
const hallOne: HallSeatSales = {
  id: 'h1',
  lines: 4,
  columns: 4,
  screenings: 100,
  seats: [
    { ...seat('A', 1, 0, 0, 49), kind: 'Accessible' },
    { ...seat('A', 2, 0, 1, 50), kind: 'Accessible' },
    seat('A', 3, 0, 2, 81),
    seat('B', 1, 1, 0, 100),
    seat('B', 2, 1, 3, 60),
    seat('C', 1, 3, 1, 0),
    seat('C', 2, 3, 2, 10),
  ],
}
const hallTwo: HallSeatSales = {
  id: 'h2',
  lines: 1,
  columns: 2,
  screenings: 1,
  seats: [
    { ...seat('A', 1, 0, 0, 1), id: 'h2-A1' },
    { ...seat('A', 2, 0, 1, 0), id: 'h2-A2' },
  ],
}
const halls = [
  { id: 'h1', name: 'Hall 1', screenings: 100 },
  { id: 'h2', name: 'IMAX', screenings: 1 },
]
const answer = (over: Partial<SeatSales> = {}): SeatSales => ({
  from: '2026-12-01',
  to: '2026-12-07',
  halls,
  hall: hallOne,
  ...over,
})

let kit: ReturnType<typeof mountAdmin>
let seats: MockInstance<typeof overviewApi.seats>
beforeEach(() => {
  kit = mountAdmin()
  seats = vi
    .spyOn(overviewApi, 'seats')
    .mockImplementation(async (_from, _to, hallId) => answer({ hall: hallId === 'h2' ? hallTwo : hallOne }))
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

/** For a test that makes a request fail: the page logs the error it explains. */
const expectError = () => vi.spyOn(console, 'error').mockImplementation(() => {})
const text = () => kit.container.textContent ?? ''
const marks = () => [...kit.container.querySelectorAll<SVGElement>('[data-mark]')]
const mark = (name: string) => marks().find((m) => m.getAttribute('aria-label')!.startsWith(`${name},`))!
const drawn = (name: string) => mark(name).parentElement!
const tooltip = () => kit.container.querySelector<HTMLElement>('[data-tooltip]')
const tooltipLines = () => [...(tooltip()?.querySelectorAll('p') ?? [])].map((p) => p.textContent)
const summary = () => kit.container.querySelector('[data-summary]')?.textContent
const drawing = () => marks()[0].closest('svg')!
const select = () => field(kit.container, t.halls.label) as HTMLSelectElement
const chart = () => kit.container.querySelector('figure')!
const hover = (element: Element) =>
  act(() => void element.dispatchEvent(new MouseEvent('mouseover', { bubbles: true, relatedTarget: document.body })))
const press = (key: string) => {
  const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })
  act(() => void document.activeElement!.dispatchEvent(event))
  return event
}
/** The page keeps the chosen hall. */
function Chart({ from, to }: { from: string; to: string }) {
  const [hallId, setHallId] = useState<string>()
  return <SeatSalesChart from={from} to={to} hallId={hallId} onChooseHall={setHallId} />
}
const show = (from = '2026-12-01', to = '2026-12-07') => kit.render(<Chart from={from} to={to} />)
const shown = async () => {
  show()
  await until(() => expect(marks()).toHaveLength(7))
}
/** An answer that waits until the test gives it. */
function pendingAnswer() {
  let give!: (value: SeatSales) => void
  let fail!: (error: unknown) => void
  seats.mockReturnValueOnce(
    new Promise<SeatSales>((resolve, reject) => {
      give = resolve
      fail = reject
    }),
  )
  return { give: (value: SeatSales) => act(async () => give(value)), fail: (e: unknown) => act(async () => fail(e)) }
}

describe('the map', () => {
  test('asks the question and answers it in one line, which also names the drawing', async () => {
    await shown()
    expect(chart().querySelector('h3')!.textContent).toBe('Which seats sell best?')
    const line = 'Row B sells best, in 80% of screenings, and row C least, in 5%'
    expect(summary()).toBe(line)
    expect(drawing().getAttribute('role')).toBe('group')
    expect(drawing().getAttribute('aria-label')).toBe(line)
  })

  test('a hall where every row sells the same, or nothing sold, names no row', async () => {
    seats.mockResolvedValueOnce(answer({ hall: { ...hallOne, seats: hallOne.seats.map((s) => ({ ...s, sold: 40 })) } }))
    await shown()
    expect(summary()).toBe('Every row sells about the same: 40% of screenings')

    kit.unmount()
    kit = mountAdmin()
    seats.mockResolvedValueOnce(answer({ hall: { ...hallOne, seats: hallOne.seats.map((s) => ({ ...s, sold: 0 })) } }))
    await shown()
    expect(summary()).toBe('No seats sold in this hall in this period.')
  })

  test('with one screening the summary speaks of the seats of each row', async () => {
    seats.mockResolvedValueOnce(
      answer({ hall: { ...hallTwo, lines: 2, seats: [...hallTwo.seats, seat('B', 1, 1, 0, 1)] } }),
    )
    show()
    await until(() => expect(marks()).toHaveLength(3))
    expect(summary()).toBe('Row B sells best, with 100% of its seats sold, and row A least, with 50%')

    kit.unmount()
    kit = mountAdmin()
    seats.mockResolvedValueOnce(answer({ hall: hallTwo }))
    show()
    await until(() => expect(marks()).toHaveLength(2))
    expect(summary()).toBe('Every row sells about the same: 50% of its seats')
  })

  test('a few seats sold that round to nothing are not called even', async () => {
    seats.mockResolvedValueOnce(
      answer({
        hall: { ...hallOne, screenings: 1000, seats: hallOne.seats.map((s, i) => ({ ...s, sold: i === 0 ? 1 : 0 })) },
      }),
    )
    await shown()
    expect(summary()).toBe('Very few seats sold in this hall in this period.')
  })

  test('a seat is as dark as it sells, and one never sold has only its outline', async () => {
    await shown()
    const sold = drawn('Row A, seat 3').querySelector('path')!
    expect(sold.getAttribute('fill')).toBe('var(--ink)')
    expect(Number(sold.getAttribute('fill-opacity'))).toBeCloseTo(0.8474, 6)
    const never = drawn('Row C, seat 1').querySelector('path')!
    expect(never.getAttribute('fill')).toBe('none')
    expect(never.getAttribute('stroke')).toBe(sold.getAttribute('stroke'))
  })

  test('accessible seats keep their mark, light from half sold, and say so', async () => {
    await shown()
    expect(drawn('Row A, seat 1').querySelector('circle')!.getAttribute('fill')).toBe('var(--ink)')
    expect(drawn('Row A, seat 2').querySelector('circle')!.getAttribute('fill')).toBe('var(--paper)')
    expect(drawn('Row A, seat 3').querySelector('circle')).toBeNull()
    expect(mark('Row A, seat 1').getAttribute('aria-label')).toContain(t.screening.accessible)
    hover(mark('Row A, seat 1'))
    expect(tooltipLines()).toContain(t.screening.accessible)
  })

  test('the legend explains the shades and the accessible mark', async () => {
    await shown()
    for (const entry of ['Never sold', 'Less often', 'More often', t.screening.accessible]) {
      expect(text()).toContain(entry)
    }
  })

  test('the table has one line per seat', async () => {
    await shown()
    const cells = [...kit.container.querySelectorAll('table tr')].map((row) =>
      [...row.children].map((cell) => cell.textContent),
    )
    expect(cells).toHaveLength(8)
    expect(cells[3]).toEqual(['A', '3', '81%', '81 / 100'])
    const line = kit.container.querySelectorAll('tbody tr')[2]
    expect([...line.children].map((cell) => cell.className.includes('text-right'))).toEqual([false, false, true, true])
  })
})

describe('the detail of a seat', () => {
  test('hover shows it, and leaving hides it', async () => {
    await shown()
    expect(tooltip()).toBeNull()
    hover(mark('Row A, seat 3'))
    expect(tooltipLines()).toEqual(['Row A, seat 3', 'Sold in 81 of 100 screenings', '81%'])
    act(
      () =>
        void mark('Row A, seat 3').dispatchEvent(
          new MouseEvent('mouseout', { bubbles: true, relatedTarget: document.body }),
        ),
    )
    expect(tooltip()).toBeNull()
  })

  test('focus shows it, and only the name of the seat says it: nothing repeats it', async () => {
    await shown()
    act(() => mark('Row C, seat 1').focus())
    expect(tooltipLines()).toEqual(['Row C, seat 1', 'Sold in 0 of 100 screenings', '0%'])
    const focused = document.activeElement!
    expect(focused.getAttribute('role')).toBe('img')
    expect(focused.getAttribute('aria-label')).toBe('Row C, seat 1, Sold in 0 of 100 screenings, 0%')
    expect(kit.container.querySelector('[aria-live]')).toBeNull()
  })

  test('one tab stop; the arrows move as on the customer map and never scroll the page', async () => {
    await shown()
    expect(marks().filter((m) => m.getAttribute('tabindex') === '0')).toEqual([mark('Row A, seat 1')])
    act(() => mark('Row A, seat 1').focus())
    const goes = (key: string, name: string) => {
      const event = press(key)
      expect(document.activeElement).toBe(mark(name))
      expect(event.defaultPrevented).toBe(true)
    }
    goes('ArrowUp', 'Row A, seat 1')
    goes('ArrowLeft', 'Row A, seat 1')
    goes('ArrowDown', 'Row B, seat 1')
    goes('ArrowRight', 'Row B, seat 2')
    goes('ArrowDown', 'Row C, seat 2')
    goes('Home', 'Row C, seat 1')
    goes('End', 'Row C, seat 2')
    expect(marks().filter((m) => m.getAttribute('tabindex') === '0')).toEqual([mark('Row C, seat 2')])
    expect(press('Tab').defaultPrevented).toBe(false)
  })
})

describe('the hall', () => {
  test('of several halls it offers a labelled choice, with the screenings beside it', async () => {
    await shown()
    expect([...select().options].map((o) => o.textContent)).toEqual(['Hall 1', 'IMAX'])
    expect(select().value).toBe('h1')
    expect(text()).toContain('100 screenings')
    // On a phone, a target of 44 px and text that iOS does not zoom into.
    expect(select().className.split(' ')).toEqual(expect.arrayContaining(['h-11', 'text-base']))
  })

  test('a single hall is named as text', async () => {
    seats.mockResolvedValue(answer({ halls: [halls[1]], hall: hallTwo }))
    show()
    await until(() => expect(marks()).toHaveLength(2))
    expect(kit.container.querySelector('select')).toBeNull()
    expect(text()).toContain('IMAX')
    expect(text()).toContain('1 screening')
    expect(text()).not.toContain('1 screenings')
    hover(marks()[0])
    expect(tooltipLines()).toEqual(['Row A, seat 1', 'Sold in 1 of 1 screening', '100%'])
  })

  test('choosing one asks for it, and the last map stays dimmed until it arrives', async () => {
    await shown()
    expect(seats).toHaveBeenCalledWith('2026-12-01', '2026-12-07', undefined)
    const next = pendingAnswer()
    select().focus()
    setValue(select(), 'h2')
    await until(() => expect(seats).toHaveBeenLastCalledWith('2026-12-01', '2026-12-07', 'h2'))
    expect(select().value).toBe('h2')
    expect(marks()).toHaveLength(7)
    expect(chart().closest('[aria-busy="true"]')!.className).toContain('opacity-50')
    // The count would be another hall's than the map's.
    expect(select().closest('div')!.textContent).not.toMatch(/screening/)

    await next.give(answer({ hall: hallTwo }))
    await until(() => expect(marks()).toHaveLength(2))
    expect(select().value).toBe('h2')
    expect(document.activeElement).toBe(select())
    expect(kit.container.querySelector('[aria-busy="true"]')).toBeNull()
    expect(select().closest('div')!.textContent).toContain('1 screening')
  })

  test('a new period keeps the chosen hall, and the choice follows the answer when that hall has no screenings', async () => {
    await shown()
    setValue(select(), 'h2')
    await until(() => expect(marks()).toHaveLength(2))

    const third = { id: 'h3', name: 'Hall 3', screenings: 4 }
    seats.mockResolvedValueOnce(answer({ halls: [halls[0], third] }))
    show('2026-11-01', '2026-11-30')
    await until(() => expect(marks()).toHaveLength(7))
    expect(seats).toHaveBeenLastCalledWith('2026-11-01', '2026-11-30', 'h2')
    expect(select().value).toBe('h1')
    expect(text()).toContain('100 screenings')
  })

  test('focus on a seat moves to the first one of another hall instead of getting lost', async () => {
    await shown()
    act(() => mark('Row C, seat 2').focus())
    seats.mockResolvedValueOnce(answer({ hall: hallTwo }))
    show('2026-11-01', '2026-11-30')
    await until(() => expect(marks()).toHaveLength(2))
    expect(document.activeElement).toBe(marks()[0])
    expect(marks().map((m) => m.getAttribute('tabindex'))).toEqual(['0', '-1'])
    expect(tooltipLines()[0]).toBe('Row A, seat 1')
  })

  test('a pointer left over a seat of the last hall shows nothing of the new one', async () => {
    await shown()
    hover(mark('Row A, seat 2'))
    setValue(select(), 'h2')
    await until(() => expect(marks()).toHaveLength(2))
    expect(tooltip()).toBeNull()
  })
})

describe('states', () => {
  test('the first load has a placeholder of its own', async () => {
    const first = pendingAnswer()
    show()
    expect(kit.container.querySelector('[role="status"]')!.textContent).toContain(t.overview.seats.loading)
    expect(chart()).toBeNull()
    await first.give(answer())
    await until(() => expect(kit.container.querySelector('[role="status"]')).toBeNull())
    expect(marks()).toHaveLength(7)
  })

  test('a failed first load says so and tries again', async () => {
    expectError()
    seats.mockRejectedValueOnce(new ApiError(500, 'Boom'))
    show()
    await until(() => expect(kit.container.querySelector('[role="alert"]')).not.toBeNull())
    expect(text()).toContain('Which seats sell best?')
    expect(text()).toContain(t.overview.seats.loadError)
    expect(kit.container.querySelector('table')).toBeNull()
    await click(button(kit.container, t.errors.retry))
    await until(() => expect(marks()).toHaveLength(7))
    expect(kit.container.querySelector('[role="alert"]')).toBeNull()
  })

  test('when a hall fails to load, its map is not drawn and another hall can still be chosen', async () => {
    expectError()
    await shown()
    const next = pendingAnswer()
    select().focus()
    setValue(select(), 'h2')
    await next.fail(new ApiError(500, 'Boom'))
    await until(() => expect(kit.container.querySelector('[role="alert"]')).not.toBeNull())
    expect(marks()).toHaveLength(0)
    expect(summary()).toBeUndefined()
    expect(select().value).toBe('h2')
    expect(document.activeElement).toBe(select())
    setValue(select(), 'h1')
    await until(() => expect(marks()).toHaveLength(7))
  })

  test('no hall with screenings says so', async () => {
    seats.mockResolvedValue(answer({ halls: [], hall: null }))
    show()
    await until(() => expect(text()).toContain(t.overview.slots.none))
    expect(kit.container.querySelector('svg')).toBeNull()
    expect(kit.container.querySelector('select')).toBeNull()
  })
})

describe('the size of the drawing', () => {
  /** A row at the front, one at the back and `columns` seats in each. */
  const wide = (columns: number, lines = 10): HallSeatSales => ({
    id: `w${columns}`,
    lines,
    columns,
    screenings: 10,
    seats: Array.from({ length: columns * lines }, (_, i) => ({
      ...seat(
        String.fromCharCode(65 + Math.floor(i / columns)),
        (i % columns) + 1,
        Math.floor(i / columns),
        i % columns,
        5,
      ),
      id: `w${columns}-${i}`,
      kind: 'Accessible',
    })),
  })
  const inBox = (width: number) => vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(width)
  /** What the browser can still give right after another drawing, or the first render, was as wide as this. */
  const staleScrollWidth = () => vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(640)
  const draw = async (hall: HallSeatSales) => {
    vi.spyOn(HTMLElement.prototype, 'offsetWidth', 'get').mockReturnValue(200)
    seats.mockResolvedValue(answer({ hall }))
    show()
    await until(() => expect(marks()).toHaveLength(hall.seats.length))
  }
  const svg = drawing
  const scroller = () => svg().parentElement!.parentElement!
  /** Pixels from one seat to the next. */
  const pitch = () =>
    20 * Number(/scale\(([\d.]+)\)/.exec(svg().querySelector('[transform]')!.getAttribute('transform')!)![1])
  const shift = () =>
    Number(/translate\(([\d.]+)/.exec(svg().querySelector('[transform]')!.getAttribute('transform')!)![1])
  const placed = () => ({
    left: parseFloat(tooltip()!.style.left),
    top: parseFloat(tooltip()!.style.top),
    above: tooltip()!.style.transform.includes('-100%'),
    height: tooltipLines().length * 18 + 14,
  })

  test('a small hall stops at 36 px a seat, centred', async () => {
    inBox(1200)
    await draw(wide(10))
    expect(pitch()).toBe(36)
    // 10 seats take 232 units.
    expect(shift()).toBeCloseTo((1200 - 232 * 1.8) / 2)
  })

  test('between the limits it fills its box', async () => {
    inBox(900)
    await draw(wide(26))
    expect(pitch()).toBeCloseTo((20 * 900) / 552)
    expect(shift()).toBeCloseTo(0)
  })

  test('on a phone it keeps 24 px a seat and starts at its middle, again for each hall', async () => {
    inBox(343)
    staleScrollWidth()
    await draw(wide(26))
    expect(pitch()).toBeCloseTo(24, 1)
    expect(pitch()).toBeGreaterThanOrEqual(24)
    expect(scroller().className).toContain('overflow-x-auto')
    expect(scroller().scrollLeft).toBe(160)

    scroller().scrollLeft = 10
    hover(marks()[0])
    expect(scroller().scrollLeft).toBe(10)
    seats.mockResolvedValue(answer({ hall: wide(27) }))
    show('2026-11-01', '2026-11-30')
    await until(() => expect(marks()).toHaveLength(270))
    expect(scroller().scrollLeft).toBe(172)
  })

  test('after a failure and a retry the same hall starts at its middle again', async () => {
    expectError()
    inBox(343)
    staleScrollWidth()
    await draw(wide(26))
    seats.mockRejectedValueOnce(new ApiError(500, 'Boom'))
    show('2026-11-01', '2026-11-30')
    await until(() => expect(kit.container.querySelector('[role="alert"]')).not.toBeNull())
    await click(button(kit.container, t.errors.retry))
    await until(() => expect(marks()).toHaveLength(260))
    expect(scroller().scrollLeft).toBe(160)
  })

  test('a hall wider than the size assumed before measuring starts at its middle too', async () => {
    inBox(343)
    await draw(wide(40))
    expect(scroller().scrollLeft).toBe(328)
  })

  test('its width changes at once: reduced motion turns every other change into a short transition', async () => {
    inBox(343)
    await draw(wide(26))
    for (const element of [svg(), svg().parentElement!]) {
      expect(element.getAttribute('class')!.split(' ')).toContain('transition-none')
    }
  })

  test('it says that it scrolls, as the customer map does, only when it does', async () => {
    const box = inBox(343)
    await draw(wide(26))
    expect(text()).toContain('Swipe sideways to see the whole hall.')

    kit.unmount()
    kit = mountAdmin()
    box.mockReturnValue(1200)
    await draw(wide(26))
    expect(text()).not.toContain('Swipe sideways')
  })

  test('a seat that gets the focus is brought whole into the box, with room for its ring; hover moves nothing', async () => {
    inBox(343)
    await draw(wide(26))
    const at = (left: number, right: number) => ({ left, right }) as DOMRect
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue(at(16, 359))
    const seatAt = vi.spyOn(SVGElement.prototype, 'getBoundingClientRect')
    const focusAt = (index: number, left: number) => {
      scroller().scrollLeft = 100
      seatAt.mockReturnValue(at(left, left + 24))
      act(() => marks()[index].focus())
      return scroller().scrollLeft
    }
    expect(focusAt(1, 357)).toBe(130)
    expect(focusAt(2, -6)).toBe(70)
    expect(focusAt(3, 334)).toBe(107)
    expect(focusAt(4, 100)).toBe(100)

    seatAt.mockReturnValue(at(357, 381))
    hover(marks()[5])
    expect(scroller().scrollLeft).toBe(100)
  })

  test('a drawing that fitted starts at its middle when its box gets too narrow', async () => {
    let resized = () => {}
    vi.stubGlobal(
      'ResizeObserver',
      class {
        constructor(callback: () => void) {
          resized = callback
        }
        observe() {}
        disconnect() {}
      },
    )
    try {
      const box = inBox(1200)
      await draw(wide(40))
      expect(scroller().scrollLeft).toBe(0)
      box.mockReturnValue(343)
      act(() => resized())
      expect(scroller().scrollLeft).toBe(328)

      // And again after it fitted in between.
      scroller().scrollLeft = 10
      box.mockReturnValue(1200)
      act(() => resized())
      box.mockReturnValue(343)
      act(() => resized())
      expect(scroller().scrollLeft).toBe(328)
    } finally {
      vi.unstubAllGlobals()
    }
  })

  test('the detail stays inside what the box shows, also after scrolling', async () => {
    inBox(343)
    staleScrollWidth()
    await draw(wide(26))
    for (const scrolled of [0, 160, 320]) {
      scroller().scrollLeft = scrolled
      for (const index of [130, 137, 142, 148, 155]) {
        hover(marks()[index])
        expect(placed().left).toBeGreaterThanOrEqual(scrolled)
        expect(placed().left + 200).toBeLessThanOrEqual(scrolled + 343)
      }
    }
    act(() => {
      scroller().scrollLeft = 0
      scroller().dispatchEvent(new Event('scroll'))
    })
    expect(placed().left + 200).toBeLessThanOrEqual(343)
  })

  test.each([1, 2, 3, 10])('the detail fits above or below every row of a hall of %i', async (lines) => {
    inBox(343)
    await draw(wide(26, lines))
    const height = Number(svg().getAttribute('height'))
    for (let line = 0; line < lines; line++) {
      hover(marks()[line * 26])
      const { top, above, height: tall } = placed()
      const y = (44 + line * 20) * (pitch() / 20)
      if (above) {
        expect(top).toBeLessThan(y)
        expect(top - tall).toBeGreaterThanOrEqual(0)
      } else {
        expect(top).toBeGreaterThan(y + 16 * (pitch() / 20))
        expect(top + tall).toBeLessThanOrEqual(height)
      }
    }
  })
})
