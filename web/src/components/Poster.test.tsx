// @vitest-environment jsdom
import { act, type ReactNode } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { Poster } from './Poster'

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

function render(ui: ReactNode) {
  act(() => root.render(ui))
}

describe('Poster', () => {
  test('renders the image with its alt text, explicit size and lazy loading by default', () => {
    render(<Poster title="The Glass Orchard" posterUrl="/posters/glass-orchard.svg" size="md" />)

    const img = container.querySelector('img')
    expect(img).not.toBeNull()
    expect(img!.getAttribute('src')).toBe('/posters/glass-orchard.svg')
    expect(img!.getAttribute('alt')).toBe('Poster: The Glass Orchard')
    expect(img!.getAttribute('width')).toBe('96')
    expect(img!.getAttribute('height')).toBe('144')
    expect(img!.getAttribute('loading')).toBe('lazy')
  })

  test('keeps the 2:3 ratio at every size and can load eagerly', () => {
    render(<Poster title="Paper Moons over Valparo" posterUrl="/posters/paper-moons.svg" size="sm" loading="eager" />)

    const img = container.querySelector('img')!
    expect(Number(img.getAttribute('width')) * 3).toBe(Number(img.getAttribute('height')) * 2)
    expect(img.getAttribute('loading')).toBe('eager')
  })

  test('shows the initials placeholder when there is no poster', () => {
    render(<Poster title="Midnight Tram to Nowhere" posterUrl={null} size="md" />)

    expect(container.querySelector('img')).toBeNull()
    expect(container.textContent).toBe('MT')
  })

  test('falls back to the placeholder when the image fails to load', () => {
    render(<Poster title="Saffron and Static" posterUrl="/posters/missing.svg" size="lg" />)
    const img = container.querySelector('img')!

    act(() => {
      img.dispatchEvent(new Event('error'))
    })

    expect(container.querySelector('img')).toBeNull()
    expect(container.textContent).toBe('SA')
  })
})
