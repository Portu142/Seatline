// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { t } from '../i18n'
import type { Order } from '../lib/purchase'
import { OrderLines } from './OrderLines'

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

const lines: NonNullable<Order['lines']> = [
  { seatId: 'a', row: 'G', number: 8, ticketTypeName: 'General', price: 8.1, listPrice: 9 },
  { seatId: 'b', row: 'G', number: 9, ticketTypeName: 'Reduced', price: 6.15, listPrice: 6.75 },
]

describe('OrderLines', () => {
  test('lists each seat with its type and price, and the discount with its code', () => {
    act(() => root.render(<OrderLines lines={lines} discount={1.5} couponCode="ESTRENO10" />))
    const text = container.textContent ?? ''
    expect(text).toContain('G8')
    expect(text).toContain('General')
    expect(text).toContain('G9')
    expect(text).toContain('Reduced')
    expect(text).toMatch(/6[.,]75/)
    expect(text).toContain(t.pricing.discountWithCode('ESTRENO10'))
    expect(text).toMatch(/1[.,]50/)
  })

  test('shows list prices on the lines, so lines minus the discount add up to the amount', () => {
    act(() => root.render(<OrderLines lines={lines} discount={1.5} couponCode="ESTRENO10" />))
    const text = container.textContent ?? ''
    expect(text).toMatch(/9[.,]00/)
    expect(text).not.toMatch(/8[.,]10/)
    expect(text).not.toMatch(/6[.,]15/)
  })

  test('no discount line when there is none', () => {
    act(() => root.render(<OrderLines lines={lines} discount={0} couponCode={null} />))
    expect(container.textContent).not.toContain(t.pricing.discount)
  })

  test('a discount without a code reads as plain discount', () => {
    act(() => root.render(<OrderLines lines={lines} discount={1} couponCode={null} />))
    expect(container.textContent).toContain(t.pricing.discount)
  })

  test('renders nothing without lines (older API)', () => {
    act(() => root.render(<OrderLines lines={null} discount={0} couponCode={null} />))
    expect(container.textContent).toBe('')
  })
})
