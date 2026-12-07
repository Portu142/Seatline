// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { ThemeToggle } from './ThemeToggle'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

let container: HTMLDivElement
let root: Root

beforeEach(() => {
  document.documentElement.dataset.theme = 'light'
  container = document.createElement('div')
  document.body.append(container)
  root = createRoot(container)
})

afterEach(() => {
  act(() => root.unmount())
  container.remove()
})

describe('ThemeToggle', () => {
  test('toggling one instance updates the other', () => {
    act(() =>
      root.render(
        <>
          <ThemeToggle />
          <ThemeToggle />
        </>,
      ),
    )
    const [first, second] = Array.from(container.querySelectorAll('button'))
    const before = first.getAttribute('aria-label')
    expect(second.getAttribute('aria-label')).toBe(before)

    act(() => first.click())

    expect(document.documentElement.dataset.theme).toBe('dark')
    expect(first.getAttribute('aria-label')).not.toBe(before)
    expect(second.getAttribute('aria-label')).toBe(first.getAttribute('aria-label'))
  })
})
