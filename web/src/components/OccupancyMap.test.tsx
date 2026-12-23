// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import type { OccupancyMapData } from '../lib/occupancy'
import { mountAdmin } from '../pages/admin/adminTestKit'
import { OccupancyMap } from './OccupancyMap'

const map: OccupancyMapData = {
  screeningId: 's1',
  lines: 3,
  columns: 3,
  seats: [
    { id: 'a1', row: 'A', number: 1, line: 0, column: 0, kind: 'Standard', state: 'sold' },
    { id: 'a2', row: 'A', number: 2, line: 0, column: 2, kind: 'Standard', state: 'inside' },
    { id: 'b1', row: 'B', number: 1, line: 2, column: 1, kind: 'Standard', state: 'free' },
  ],
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

const seatPathOf = (row: string, number: number) =>
  [...kit.container.querySelectorAll('title')]
    .find((title) => title.textContent?.startsWith(t.screening.seatLabel(row, number, '')))!
    .parentElement!.querySelector('path')!
    .getAttribute('d')

test('every seat is drawn at its line and column', () => {
  kit.render(<OccupancyMap map={map} />)
  expect(seatPathOf('A', 1)).toMatch(/^M18 58v/)
  expect(seatPathOf('A', 2)).toMatch(/^M58 58v/)
  expect(seatPathOf('B', 1)).toMatch(/^M38 92v/)
})

test('a map wider than its box starts centred and says to swipe', () => {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(300)
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(784)
  kit.render(<OccupancyMap map={map} />)
  expect(kit.container.querySelector<HTMLElement>('.overflow-x-auto')?.scrollLeft).toBe(242)
  expect(kit.container.textContent).toContain(t.screening.scrollHint)
})

test('a map wider than its box can be scrolled with the keyboard, and one that fits is not a tab stop', () => {
  const box = vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(300)
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(784)
  kit.render(<OccupancyMap map={map} />)
  const scroller = kit.container.querySelector<HTMLElement>('.overflow-x-auto')!
  expect(scroller.tabIndex).toBe(0)
  expect(scroller.getAttribute('role')).toBe('region')
  expect(scroller.getAttribute('aria-label')).toBe('Hall map, scrolls sideways')

  kit.unmount()
  kit = mountAdmin()
  box.mockReturnValue(784)
  kit.render(<OccupancyMap map={map} />)
  const fits = kit.container.querySelector<HTMLElement>('.overflow-x-auto')!
  expect(fits.hasAttribute('tabindex')).toBe(false)
  expect(fits.hasAttribute('role')).toBe(false)
})

test('in a dialog that opens after it is drawn, it centres once it has a size and then stays where it is put', () => {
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
  const box = vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(0)
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(784)
  kit.render(<OccupancyMap map={map} />)
  const scroller = kit.container.querySelector<HTMLElement>('.overflow-x-auto')!
  expect(scroller.scrollLeft).toBe(0)
  box.mockReturnValue(300)
  act(resized)
  expect(scroller.scrollLeft).toBe(242)
  scroller.scrollLeft = 10
  act(resized)
  expect(scroller.scrollLeft).toBe(10)
})
