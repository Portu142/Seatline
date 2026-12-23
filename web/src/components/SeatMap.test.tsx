// @vitest-environment jsdom
import { act } from 'react'
import { createRoot } from 'react-dom/client'
import { afterEach, describe, expect, test, vi } from 'vitest'
import { SeatMap } from './SeatMap'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

afterEach(() => vi.restoreAllMocks())

describe('SeatMap', () => {
  test('starts scrolled to the middle of a hall wider than the viewport', () => {
    // jsdom does no layout: pretend the map is 784px wide in a 375px viewport.
    vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(784)
    vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(375)
    const container = document.createElement('div')
    document.body.append(container)
    const root = createRoot(container)
    act(() =>
      root.render(
        <SeatMap
          seats={[
            { id: 'a', row: 'A', number: 1, line: 0, column: 0, kind: 'Standard', state: 'available', heldByMe: false },
          ]}
          selected={new Set()}
          mine={new Set()}
          onToggle={() => {}}
        />,
      ),
    )
    expect(container.querySelector<HTMLElement>('.overflow-x-auto')?.scrollLeft).toBe((784 - 375) / 2)
    act(() => root.unmount())
    container.remove()
  })
})
