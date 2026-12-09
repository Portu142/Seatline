// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import { ApiError } from '../lib/api'
import { HoldAction } from './HoldPanel'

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

interface PriceState {
  priceReady?: boolean
  priceError?: unknown
  onRetryPrice?: () => void
  onPay?: () => void
}

function render({ priceReady, priceError, onRetryPrice, onPay = vi.fn() }: PriceState) {
  act(() =>
    root.render(
      <HoldAction
        count={2}
        total="€13.39"
        remaining={300}
        holdDiffers={false}
        anonymous={false}
        waiting={false}
        holding={false}
        paying={false}
        priceReady={priceReady}
        priceError={priceError}
        onRetryPrice={onRetryPrice}
        onContinue={vi.fn()}
        onPay={onPay}
      />,
    ),
  )
}

const payButton = () =>
  [...container.querySelectorAll('button')].find((b) => b.textContent === t.screening.pay('€13.39'))!

describe('HoldAction pricing state', () => {
  test('pays when the price is ready, with no note', () => {
    const onPay = vi.fn()
    render({ priceReady: true, onPay })
    expect(payButton().disabled).toBe(false)
    act(() => payButton().click())
    expect(onPay).toHaveBeenCalledOnce()
    expect(container.textContent).not.toContain(t.pricing.quoteFailed)
  })

  test('disables Pay while the price is being updated', () => {
    render({ priceReady: false })
    expect(payButton().disabled).toBe(true)
    expect(container.textContent).not.toContain(t.pricing.quoteFailed)
  })

  test('a failed quote disables Pay and shows a translated note with a retry, never the server sentence', () => {
    const onRetryPrice = vi.fn()
    render({
      priceReady: false,
      priceError: new ApiError(500, 'Npgsql exploded'),
      onRetryPrice,
    })
    expect(payButton().disabled).toBe(true)
    const note = container.querySelector('[role="alert"]')
    expect(note?.textContent).toContain(t.pricing.quoteFailed)
    expect(container.textContent).not.toContain('Npgsql')
    const retry = [...container.querySelectorAll('button')].find((b) => b.textContent === t.errors.retry)!
    act(() => retry.click())
    expect(onRetryPrice).toHaveBeenCalledOnce()
  })

  test('the price state defaults to ready (no quote involved)', () => {
    render({})
    expect(payButton().disabled).toBe(false)
  })
})
