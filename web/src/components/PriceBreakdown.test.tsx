// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { t } from '../i18n'
import type { Quote, TicketTypeOption } from '../lib/pricing'
import { PriceBreakdown } from './PriceBreakdown'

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

const general: TicketTypeOption = {
  id: 'general',
  name: 'General',
  discountPercent: 0,
  requiresProof: false,
  isDefault: true,
}
const reduced: TicketTypeOption = {
  id: 'reduced',
  name: 'Reduced',
  discountPercent: 25,
  requiresProof: true,
  isDefault: false,
}
const types = [general, reduced]
const seats = [
  { id: 's1', row: 'G', number: 8 },
  { id: 's2', row: 'G', number: 9 },
]

function quoteOf(overrides: Partial<Quote> = {}): Quote {
  return {
    lines: [
      {
        seatId: 's1',
        row: 'G',
        number: 8,
        ticketTypeId: 'general',
        ticketTypeName: 'General',
        listPrice: 10,
        paidPrice: 10,
      },
      {
        seatId: 's2',
        row: 'G',
        number: 9,
        ticketTypeId: 'reduced',
        ticketTypeName: 'Reduced',
        listPrice: 7.5,
        paidPrice: 7.5,
      },
    ],
    subtotal: 17.5,
    discount: 0,
    total: 17.5,
    couponCode: null,
    couponRejection: null,
    ...overrides,
  }
}

interface Handlers {
  onChoose?: (seatId: string, typeId: string) => void
  onApplyCoupon?: (code: string) => void
  onRemoveCoupon?: () => void
}

function render(
  quote: Quote | undefined,
  couponCode: string | null = null,
  choices: Record<string, string> = {},
  handlers: Handlers = {},
) {
  act(() =>
    root.render(
      <PriceBreakdown
        seats={seats}
        types={types}
        choices={choices}
        onChoose={handlers.onChoose ?? vi.fn()}
        quote={quote}
        couponCode={couponCode}
        onApplyCoupon={handlers.onApplyCoupon ?? vi.fn()}
        onRemoveCoupon={handlers.onRemoveCoupon ?? vi.fn()}
      />,
    ),
  )
}

const select = (label: string) => {
  const found = [...container.querySelectorAll('label')].find((l) => l.textContent === label)
  expect(found, `label ${label}`).toBeDefined()
  return container.querySelector<HTMLSelectElement>(`select#${CSS.escape(found?.htmlFor ?? '')}`)!
}

function type(input: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!
  act(() => {
    setter.call(input, value)
    input.dispatchEvent(new Event('input', { bubbles: true }))
  })
}

describe('PriceBreakdown', () => {
  test('renders one labelled select per seat with General chosen by default', () => {
    render(quoteOf())
    expect(container.querySelectorAll('select')).toHaveLength(2)
    const first = select(t.pricing.ticketTypeFor('G', 8))
    expect(first.value).toBe('general')
    expect([...first.options].map((o) => o.textContent)).toEqual(['General', 'Reduced'])
    expect(select(t.pricing.ticketTypeFor('G', 9)).value).toBe('general')
  })

  test('shows the label as "Ticket type for Row G, seat 8"', () => {
    render(undefined)
    expect(t.pricing.ticketTypeFor('G', 8)).toBe('Ticket type for Row G, seat 8')
    expect(select('Ticket type for Row G, seat 8')).toBeDefined()
  })

  test('reflects the chosen type and reports a change', () => {
    const onChoose = vi.fn()
    render(quoteOf(), null, { s2: 'reduced' }, { onChoose })
    expect(select(t.pricing.ticketTypeFor('G', 9)).value).toBe('reduced')
    const first = select(t.pricing.ticketTypeFor('G', 8))
    act(() => {
      first.value = 'reduced'
      first.dispatchEvent(new Event('change', { bubbles: true }))
    })
    expect(onChoose).toHaveBeenCalledWith('s1', 'reduced')
  })

  test('hints that a type requiring proof is checked at the door', () => {
    render(quoteOf(), null, {})
    expect(container.textContent).not.toContain(t.pricing.proofHint)
    render(quoteOf(), null, { s2: 'reduced' })
    expect(container.textContent).toContain(t.pricing.proofHint)
  })

  test('shows the quote total, and a discount line only when there is a discount', () => {
    render(quoteOf())
    expect(container.textContent).toContain('€17.50')
    expect(container.textContent).not.toContain(t.pricing.subtotal)

    render(quoteOf({ subtotal: 17.5, discount: 1.75, total: 15.75, couponCode: 'ESTRENO10' }), 'ESTRENO10')
    expect(container.textContent).toContain('€15.75')
    expect(container.textContent).toContain(t.pricing.subtotal)
    expect(container.textContent).toContain('−€1.75')
  })

  test('shows list prices on the seat lines, so they add up to the subtotal before the discount', () => {
    const lines = quoteOf().lines.map((line, i) => ({ ...line, paidPrice: i === 0 ? 9 : 6.75 }))
    render(quoteOf({ lines, subtotal: 17.5, discount: 1.75, total: 15.75, couponCode: 'ESTRENO10' }), 'ESTRENO10')
    expect(container.textContent).toContain('€10.00')
    expect(container.textContent).toContain('€7.50')
    expect(container.textContent).not.toContain('€9.00')
    expect(container.textContent).not.toContain('€6.75')
  })

  test('announces the total politely', () => {
    render(quoteOf())
    const live = container.querySelector('[aria-live="polite"]')
    expect(live?.textContent).toContain('€17.50')
  })

  test('without a quote it shows the fallback total', () => {
    act(() =>
      root.render(
        <PriceBreakdown
          seats={seats}
          types={types}
          choices={{}}
          onChoose={vi.fn()}
          quote={undefined}
          fallbackTotal="€20.00"
          couponCode={null}
          onApplyCoupon={vi.fn()}
          onRemoveCoupon={vi.fn()}
        />,
      ),
    )
    expect(container.querySelector('[aria-live="polite"]')?.textContent).toContain('€20.00')
  })

  test('applying a coupon sends the trimmed upper-case code', () => {
    const onApplyCoupon = vi.fn()
    render(quoteOf(), null, {}, { onApplyCoupon })
    const input = container.querySelector<HTMLInputElement>('input')!
    expect(container.querySelector(`label[for="${input.id}"]`)?.textContent).toBe(t.pricing.couponLabel)
    type(input, '  estreno10 ')
    act(() => container.querySelector<HTMLFormElement>('form')!.requestSubmit())
    expect(onApplyCoupon).toHaveBeenCalledWith('ESTRENO10')
  })

  test('an empty code is not sent', () => {
    const onApplyCoupon = vi.fn()
    render(quoteOf(), null, {}, { onApplyCoupon })
    act(() => container.querySelector<HTMLFormElement>('form')!.requestSubmit())
    expect(onApplyCoupon).not.toHaveBeenCalled()
  })

  test('an applied coupon can be removed', () => {
    const onRemoveCoupon = vi.fn()
    render(quoteOf({ discount: 1.75, total: 15.75, couponCode: 'ESTRENO10' }), 'ESTRENO10', {}, { onRemoveCoupon })
    expect(container.textContent).toContain(t.pricing.couponApplied('ESTRENO10'))
    const remove = [...container.querySelectorAll('button')].find((b) => b.textContent === t.pricing.couponRemove)!
    act(() => remove.click())
    expect(onRemoveCoupon).toHaveBeenCalled()
  })

  test.each(['unknown', 'expired', 'exhausted', 'already_used', 'inactive'] as const)(
    'a %s coupon shows its message and the field stays editable',
    (reason) => {
      render(quoteOf({ couponCode: 'NOPE', couponRejection: reason }), 'NOPE')
      expect(container.textContent).toContain(t.pricing.rejection[reason])
      const input = container.querySelector<HTMLInputElement>('input')!
      expect(input.value).toBe('NOPE')
      expect(input.disabled).toBe(false)
    },
  )

  test('a rejection of an earlier code is not shown for the code being checked', () => {
    render(quoteOf({ couponCode: 'OLD', couponRejection: 'expired' }), 'NEW')
    expect(container.textContent).not.toContain(t.pricing.rejection.expired)
  })

  test('after a code is accepted focus moves to Remove instead of being lost', () => {
    render(quoteOf(), null)
    const input = container.querySelector<HTMLInputElement>('input')!
    type(input, 'estreno10')
    const apply = container.querySelector<HTMLButtonElement>('button[type="submit"]')!
    apply.focus()
    act(() => container.querySelector<HTMLFormElement>('form')!.requestSubmit())
    render(quoteOf({ discount: 1.75, total: 15.75, couponCode: 'ESTRENO10' }), 'ESTRENO10')
    const remove = [...container.querySelectorAll('button')].find((b) => b.textContent === t.pricing.couponRemove)
    expect(document.activeElement).toBe(remove)
  })

  test('after removing an accepted code focus returns to the field', () => {
    render(quoteOf({ discount: 1.75, total: 15.75, couponCode: 'ESTRENO10' }), 'ESTRENO10')
    const remove = [...container.querySelectorAll('button')].find((b) => b.textContent === t.pricing.couponRemove)!
    remove.focus()
    act(() => remove.click())
    render(quoteOf(), null)
    expect(document.activeElement).toBe(container.querySelector('input'))
  })

  test('a rejected code stays on the field and removing it keeps focus there', () => {
    render(quoteOf({ couponCode: 'NOPE', couponRejection: 'unknown' }), 'NOPE')
    const remove = [...container.querySelectorAll('button')].find((b) => b.textContent === t.pricing.couponRemove)!
    remove.focus()
    act(() => remove.click())
    render(quoteOf(), null)
    expect(document.activeElement).toBe(container.querySelector('input'))
  })
})
