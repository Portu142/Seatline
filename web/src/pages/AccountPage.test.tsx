// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import type { Role, User } from '../lib/api'
import { queryKeys } from '../lib/catalog'
import type { Ticket } from '../lib/tickets'
import { AccountPage } from './AccountPage'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

const HOUR = 3_600_000
const DAY = 24 * HOUR

function ticket(id: string, screeningId: string, title: string, startsInMs: number): Ticket {
  const start = Date.now() + startsInMs
  return {
    id,
    orderId: 'o1',
    orderPaidAt: '2026-12-01T17:04:00Z',
    status: 'Valid',
    row: 'C',
    number: Number(id),
    screening: {
      id: screeningId,
      movieTitle: title,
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

function renderAccount(roles: Role[], tickets: Ticket[]) {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })
  const me: User = { id: 'u1', email: 'a@seatline.dev', displayName: 'Ana', roles }
  client.setQueryData(['me'], me)
  client.setQueryData(queryKeys.tickets, tickets)
  act(() =>
    root.render(
      <QueryClientProvider client={client}>
        <MemoryRouter>
          <AccountPage />
        </MemoryRouter>
      </QueryClientProvider>,
    ),
  )
}

const hrefs = () => [...container.querySelectorAll('a')].map((a) => a.getAttribute('href'))

describe('AccountPage', () => {
  test('shows the next screening and how many upcoming tickets there are', () => {
    renderAccount(
      ['customer'],
      [
        ticket('1', 'later', 'Later Film', 5 * DAY),
        ticket('2', 'soon', 'Soon Film', DAY),
        ticket('3', 'soon', 'Soon Film', DAY),
        ticket('4', 'gone', 'Gone Film', -3 * DAY),
      ],
    )

    expect(container.textContent).toContain('Soon Film')
    expect(container.textContent).not.toContain('Later Film')
    expect(container.textContent).toContain('3 tickets for upcoming screenings')
    expect(hrefs()).toContain('/tickets')
  })

  test('the next screening card links to the tickets', () => {
    renderAccount(['customer'], [ticket('2', 'soon', 'Soon Film', DAY)])

    const title = [...container.querySelectorAll('a')].find((a) => a.textContent === 'Soon Film')
    expect(title?.getAttribute('href')).toBe('/tickets')
  })

  test('says so when nothing is coming up', () => {
    renderAccount(['customer'], [ticket('1', 'gone', 'Gone Film', -3 * DAY)])

    expect(container.textContent).toContain('You have no upcoming screenings.')
  })

  test('a customer sees no staff shortcuts', () => {
    renderAccount(['customer'], [])

    expect(hrefs()).not.toContain('/admin')
    expect(hrefs()).not.toContain('/door')
  })

  test('door staff get the door only; the box office gets both', () => {
    renderAccount(['validator'], [])
    expect(hrefs()).toContain('/door')
    expect(hrefs()).not.toContain('/admin')

    act(() => root.unmount())
    root = createRoot(container)
    renderAccount(['admin'], [])
    expect(hrefs()).toContain('/door')
    expect(hrefs()).toContain('/admin')
  })
})
