// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { HoldAction, HoldPanel } from './HoldPanel'
import { MobileBuyBar } from './MobileBuyBar'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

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
})

const seat = { id: 's1', row: 'E', number: 10 }
const noop = () => {}

function action(remaining: number | null, onContinue = noop, onPay = noop) {
  return (
    <HoldAction
      count={1}
      total="€9.50"
      remaining={remaining}
      holdDiffers={false}
      anonymous={false}
      waiting={false}
      holding={false}
      paying={false}
      onContinue={onContinue}
      onPay={onPay}
    />
  )
}

function renderBar(seats: (typeof seat)[], remaining: number | null, onContinue = noop, onPay = noop) {
  act(() =>
    root.render(
      <MobileBuyBar seats={seats} total="€9.50" remaining={remaining} action={action(remaining, onContinue, onPay)} />,
    ),
  )
}

describe('MobileBuyBar', () => {
  test('is absent with no seat chosen', () => {
    renderBar([], null)
    expect(container.innerHTML).toBe('')
  })

  test('shows the seat, the total and the continue button, hidden from lg up', () => {
    let continued = 0
    renderBar([seat], null, () => (continued += 1))
    expect(container.textContent).toContain('E10')
    expect(container.textContent).toContain('€9.50')
    expect(container.querySelector('section')?.className).toContain('lg:hidden')
    const button = container.querySelector('button')
    expect(button?.textContent).toBe('Continue')
    act(() => button?.click())
    expect(continued).toBe(1)
  })

  test('with a live hold shows the countdown and the pay button', () => {
    let paid = 0
    renderBar([seat], 125, noop, () => (paid += 1))
    expect(container.querySelector('[role="timer"]')?.textContent).toBe('2:05')
    const button = container.querySelector('button')
    expect(button?.textContent).toBe('Pay €9.50')
    act(() => button?.click())
    expect(paid).toBe(1)
  })

  test('keeps the ticket types and coupon in a sheet that opens on demand', () => {
    act(() =>
      root.render(
        <MobileBuyBar
          seats={[seat]}
          total="€9.50"
          remaining={125}
          details={<p>sheet content</p>}
          action={action(125)}
        />,
      ),
    )
    expect(container.textContent).not.toContain('sheet content')
    const toggle = [...container.querySelectorAll('button')].find((b) => b.textContent === 'Ticket types and discount')!
    expect(toggle.getAttribute('aria-expanded')).toBe('false')
    act(() => toggle.click())
    expect(toggle.getAttribute('aria-expanded')).toBe('true')
    expect(container.textContent).toContain('sheet content')
  })

  test('uses the same primary action as the desktop panel', () => {
    act(() => root.render(<HoldPanel seatNames={['E10']} total="€9.50" remaining={null} action={action(null)} />))
    const panelButton = container.querySelector('button')?.outerHTML
    renderBar([seat], null)
    expect(container.querySelector('button')?.outerHTML).toBe(panelButton)
  })
})
