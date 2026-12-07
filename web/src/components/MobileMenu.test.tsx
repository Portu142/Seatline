// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { Link, MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { MobileMenu } from './MobileMenu'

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
  act(() =>
    root.render(
      <MemoryRouter>
        <MobileMenu>
          <Link to="/tickets">My tickets</Link>
        </MobileMenu>
        <p>outside</p>
      </MemoryRouter>,
    ),
  )
})

afterEach(() => {
  act(() => root.unmount())
  container.remove()
})

const button = () => container.querySelector('button') as HTMLButtonElement
const link = () => container.querySelector('a')

function press(target: Element) {
  act(() => {
    target.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true }))
  })
}

describe('MobileMenu', () => {
  test('starts closed and the button toggles it, naming the panel it controls', () => {
    expect(button().getAttribute('aria-expanded')).toBe('false')
    expect(link()).toBeNull()

    act(() => button().click())
    expect(button().getAttribute('aria-expanded')).toBe('true')
    expect(link()?.textContent).toBe('My tickets')
    const panel = document.getElementById(button().getAttribute('aria-controls') as string)
    expect(panel?.contains(link())).toBe(true)

    act(() => button().click())
    expect(button().getAttribute('aria-expanded')).toBe('false')
    expect(link()).toBeNull()
  })

  test('Escape closes it and puts focus back on the button', () => {
    act(() => button().click())
    act(() => {
      link()?.focus()
      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
    })
    expect(button().getAttribute('aria-expanded')).toBe('false')
    expect(document.activeElement).toBe(button())
  })

  test('a press outside closes it, a press inside does not', () => {
    act(() => button().click())
    press(link() as Element)
    expect(button().getAttribute('aria-expanded')).toBe('true')

    press(container.querySelector('p') as Element)
    expect(button().getAttribute('aria-expanded')).toBe('false')
  })

  test('using a button in the menu closes it', () => {
    act(() =>
      root.render(
        <MemoryRouter>
          <MobileMenu>
            <button type="button">Sign out</button>
          </MobileMenu>
        </MemoryRouter>,
      ),
    )
    act(() => button().click())
    act(() => (container.querySelectorAll('button')[1] as HTMLButtonElement).click())
    expect(button().getAttribute('aria-expanded')).toBe('false')
  })

  test('navigating closes it', () => {
    act(() => button().click())
    act(() => link()?.click())
    expect(button().getAttribute('aria-expanded')).toBe('false')
    expect(link()).toBeNull()
  })
})
