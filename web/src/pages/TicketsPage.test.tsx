// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { t } from '../i18n'
import { queryKeys } from '../lib/catalog'
import type { Ticket } from '../lib/tickets'
import { TicketsPage } from './TicketsPage'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

const HOUR = 3_600_000
const DAY = 24 * HOUR

function ticket(id: string, orderId: string, startsInMs: number, paidAt: string, number = 1): Ticket {
  const start = Date.now() + startsInMs
  return {
    id,
    orderId,
    orderPaidAt: paidAt,
    status: 'Valid',
    row: 'C',
    number,
    screening: {
      id: `s-${id.split('-')[0]}`,
      movieTitle: `Movie ${id.split('-')[0]}`,
      startsAt: new Date(start).toISOString(),
      endsAt: new Date(start + 2 * HOUR).toISOString(),
      hallName: 'Hall 1',
    },
  }
}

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

function renderTickets(tickets: Ticket[]) {
  // Seeded data never goes stale, so the page reads it from the cache without calling the API.
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })
  client.setQueryData(queryKeys.tickets, tickets)
  act(() =>
    root.render(
      <QueryClientProvider client={client}>
        <MemoryRouter>
          <TicketsPage />
        </MemoryRouter>
      </QueryClientProvider>,
    ),
  )
}

const buttons = () => [...container.querySelectorAll('button')].map((b) => b.textContent)

describe('TicketsPage', () => {
  test('past tickets are not used and their QR button is secondary; upcoming ones stay valid', () => {
    renderTickets([
      ticket('up-1', 'o1', DAY, '2026-12-01T17:04:00Z'),
      ticket('old-1', 'o2', -3 * DAY, '2026-11-20T17:04:00Z'),
    ])

    const [upcoming, past] = [...container.querySelectorAll('article')]
    expect(upcoming.textContent).toContain('Valid')
    expect(upcoming.querySelector('button.btn-primary')).not.toBeNull()
    expect(past.textContent).toContain('Not used')
    expect(past.textContent).not.toContain('Valid')
    expect(past.querySelector('button.btn-primary')).toBeNull()
    expect(past.querySelector('button.btn-secondary')).not.toBeNull()
  })

  test('each ticket keeps its link to the purchase', () => {
    renderTickets([ticket('up-1', 'o1', DAY, '2026-12-01T17:04:00Z')])
    expect(container.querySelector('a[href="/orders/o1"]')?.textContent).toBe(t.tickets.viewPurchase)
  })

  test('the past list shows three screenings until "Show older"', () => {
    renderTickets([1, 2, 3, 4, 5].map((n) => ticket(`p${n}-1`, `o${n}`, -n * DAY, '2026-11-01T10:00:00Z')))

    expect(container.querySelectorAll('article')).toHaveLength(3)
    const older = [...container.querySelectorAll('button')].find((b) => b.textContent?.startsWith('Show older'))
    expect(older?.textContent).toBe('Show older (2)')

    act(() => older?.click())

    expect(container.querySelectorAll('article')).toHaveLength(5)
    expect(buttons().some((label) => label?.startsWith('Show older'))).toBe(false)
  })

  test('several orders for one screening get PDF buttons labelled by purchase time, not by id', () => {
    renderTickets([
      ticket('up-1', 'order-a', DAY, '2026-12-02T10:00:00Z', 1),
      ticket('up-2', 'order-b', DAY, '2026-12-03T11:30:00Z', 2),
    ])

    const labels = buttons().filter((label) => label?.startsWith('PDF'))
    expect(labels).toHaveLength(2)
    expect(labels.every((label) => /^PDF · bought \d{1,2} \w+, \d{2}:\d{2}$/.test(label ?? ''))).toBe(true)
    expect(container.textContent).not.toContain('(')
  })

  test('orders paid in the same minute are told apart by their seats', () => {
    renderTickets([
      ticket('up-1', 'order-a', DAY, '2026-12-02T10:00:10Z', 19),
      ticket('up-2', 'order-a', DAY, '2026-12-02T10:00:10Z', 20),
      ticket('up-3', 'order-b', DAY, '2026-12-02T10:00:40Z', 1),
    ])

    const labels = buttons().filter((label) => label?.startsWith('PDF'))
    expect(labels).toHaveLength(2)
    expect(new Set(labels).size).toBe(2)
    expect(labels[0]).toMatch(/ · C19, C20$/)
    expect(labels[1]).toMatch(/ · C1$/)
  })

  test('a single order keeps the plain "Download PDF" label', () => {
    renderTickets([ticket('up-1', 'order-a', DAY, '2026-12-02T10:00:00Z')])

    expect(buttons()).toContain('Download PDF')
  })
})
