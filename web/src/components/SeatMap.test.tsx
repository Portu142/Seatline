// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import type { SeatMapSeat } from '../lib/purchase'
import { SeatMap } from './SeatMap'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

const seat = (row: string, number: number, line: number, column: number): SeatMapSeat => ({
  id: `${row}${number}`,
  row,
  number,
  line,
  column,
  kind: 'Standard',
  state: 'available',
  heldByMe: false,
})

/** "S_SS", an empty line and "___S": gaps in both directions. */
const small = [seat('A', 1, 0, 0), seat('A', 2, 0, 2), seat('A', 3, 0, 3), seat('B', 1, 2, 3)]

let container: HTMLDivElement
let root: Root
beforeEach(() => {
  container = document.createElement('div')
  document.body.append(container)
  root = createRoot(container)
})
afterEach(() => {
  act(() => root.unmount())
  container.remove()
  vi.restoreAllMocks()
})

/** jsdom does no layout: pretend the box and what is inside it have these widths. */
function widths(box: number, content: number) {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(box)
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(content)
}

function render(seats = small, lines = 3, columns = 4, onToggle: (seatId: string) => void = () => {}) {
  act(() =>
    root.render(
      <SeatMap
        hall="Hall 3"
        seats={seats}
        lines={lines}
        columns={columns}
        selected={new Set()}
        mine={new Set()}
        onToggle={onToggle}
      />,
    ),
  )
}

const labelled = (row: string, number: number) =>
  container.querySelector<SVGGElement>(
    `[aria-label="${t.screening.seatLabel(row, number, t.screening.seatStates.available)}"]`,
  )!
const press = (key: string) => {
  const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })
  act(() => void document.activeElement!.dispatchEvent(event))
  return event
}
const focused = () => document.activeElement?.getAttribute('aria-label')

describe('SeatMap', () => {
  test('starts scrolled to the middle of a hall wider than the viewport', () => {
    widths(375, 784)
    render()
    expect(container.querySelector<HTMLElement>('.overflow-x-auto')?.scrollLeft).toBe((784 - 375) / 2)
  })

  test('says to swipe only when the map is wider than its box', () => {
    widths(375, 784)
    render()
    expect(container.textContent).toContain(t.screening.scrollHint)
    // The seats are the tab stop here, and moving between them scrolls.
    expect(container.querySelector('.overflow-x-auto')?.hasAttribute('tabindex')).toBe(false)
    act(() => root.unmount())
    root = createRoot(container)
    vi.restoreAllMocks()
    widths(343, 343)
    render()
    expect(container.textContent).not.toContain(t.screening.scrollHint)
  })

  test('is named after its hall', () => {
    render()
    expect(container.querySelector('svg')?.getAttribute('aria-label')).toBe('Seat map of Hall 3')
  })

  test('a seat is never drawn bigger than those of Hall 1', () => {
    const maxWidth = () => parseFloat(container.querySelector('svg')!.style.maxWidth)
    const row = (columns: number[]) => columns.map((column, i) => seat('A', i + 1, 0, column))
    render(row([...Array(21).keys()].filter((column) => column !== 10)), 1, 21)
    expect(maxWidth()).toBe(100)
    render(row([...Array(9).keys()]), 1, 9)
    expect(maxWidth()).toBeCloseTo((212 / 446) * 100, 1)
  })

  test('the arrows cross gaps and empty lines, and one seat at a time is in the tab order', () => {
    render()
    act(() => labelled('A', 1).focus())
    press('ArrowRight')
    expect(focused()).toBe(labelled('A', 2).getAttribute('aria-label'))
    press('End')
    expect(focused()).toBe(labelled('A', 3).getAttribute('aria-label'))
    press('ArrowDown')
    expect(focused()).toBe(labelled('B', 1).getAttribute('aria-label'))
    press('ArrowUp')
    expect(focused()).toBe(labelled('A', 3).getAttribute('aria-label'))
    const tabStops = [...container.querySelectorAll('[role="button"][tabindex="0"]')]
    expect(tabStops).toEqual([labelled('A', 3)])
  })

  test('at the edge the focus stays and the page does not scroll', () => {
    render()
    act(() => labelled('B', 1).focus())
    expect(press('ArrowDown').defaultPrevented).toBe(true)
    expect(focused()).toBe(labelled('B', 1).getAttribute('aria-label'))
  })

  test('Enter and Space choose the focused seat', () => {
    const onToggle = vi.fn()
    render(small, 3, 4, onToggle)
    act(() => labelled('A', 2).focus())
    press('Enter')
    press(' ')
    expect(onToggle.mock.calls).toEqual([['A2'], ['A2']])
  })
})
