// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { t } from '../i18n'
import type { Ticket } from '../lib/tickets'
import { TicketRow } from './TicketRow'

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

const ticket: Ticket = {
  id: 't1',
  orderId: 'o1',
  orderPaidAt: '2026-12-01T10:00:00Z',
  status: 'Valid',
  row: 'C',
  number: 4,
  ticketTypeName: 'Reduced',
  price: 7.5,
  screening: {
    id: 's1',
    movieTitle: 'Movie',
    startsAt: '2026-12-20T18:00:00Z',
    endsAt: '2026-12-20T20:00:00Z',
    hallName: 'Hall 1',
  },
}

function render(value: Ticket) {
  act(() =>
    root.render(
      <MemoryRouter>
        <ul>
          <TicketRow ticket={value} now={new Date('2026-12-10T10:00:00Z')} onShowQr={() => {}} />
        </ul>
      </MemoryRouter>,
    ),
  )
}

describe('TicketRow', () => {
  test('shows the ticket type and the paid price', () => {
    render(ticket)
    expect(container.textContent).toContain('Reduced')
    expect(container.textContent).toMatch(/7[.,]50/)
  })

  test('an older API without type and price still renders the seat', () => {
    render({ ...ticket, ticketTypeName: undefined, price: undefined })
    expect(container.textContent).toContain('C')
    expect(container.textContent).not.toContain('undefined')
    expect(container.textContent).not.toContain('NaN')
  })

  test('links to the purchase it belongs to', () => {
    render(ticket)
    const link = container.querySelector('a')
    expect(link?.getAttribute('href')).toBe('/orders/o1')
    expect(link?.textContent).toBe(t.tickets.viewPurchase)
  })
})

describe('TicketRow on the purchase page', () => {
  test('can leave out the link back to the purchase', () => {
    act(() =>
      root.render(
        <MemoryRouter>
          <ul>
            <TicketRow
              ticket={ticket}
              now={new Date('2026-12-10T10:00:00Z')}
              onShowQr={() => {}}
              showPurchaseLink={false}
            />
          </ul>
        </MemoryRouter>,
      ),
    )
    expect(container.querySelector('a')).toBeNull()
    expect(container.textContent).not.toContain(t.tickets.viewPurchase)
  })
})
