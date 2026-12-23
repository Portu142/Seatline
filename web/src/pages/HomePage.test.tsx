// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, test } from 'vitest'
import { queryKeys, type Movie } from '../lib/catalog'
import { formatTime } from '../lib/dates'
import type { PublicScreening } from '../lib/purchase'
import { HomePage } from './HomePage'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

const movie: Movie = {
  id: 'm1',
  title: 'The Glass Orchard',
  synopsis: 'A caretaker keeps a greenhouse of glass trees alive through one long winter.',
  durationMinutes: 104,
  ageRating: '12',
  posterUrl: '/posters/glass-orchard.svg',
  titleEs: 'El huerto de cristal',
  synopsisEs: 'Un guarda mantiene vivo un invernadero de árboles de cristal durante un largo invierno.',
}

function screeningToday(): PublicScreening {
  const start = new Date()
  start.setHours(12, 0, 0, 0)
  return {
    id: 's1',
    movieId: movie.id,
    movieTitle: movie.title,
    auditoriumId: 'a1',
    hallName: 'Hall 2',
    startsAt: start.toISOString(),
    endsAt: new Date(start.getTime() + 2 * 3_600_000).toISOString(),
    price: 9,
    status: 'Scheduled',
    isSpectatorDay: false,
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

function renderHome(seed: { screenings?: PublicScreening[]; movies?: Movie[] }) {
  // Seeded data never goes stale, so the page reads it from the cache without calling the API.
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })
  if (seed.screenings) client.setQueryData(queryKeys.screenings, seed.screenings)
  if (seed.movies) client.setQueryData(queryKeys.movies, seed.movies)
  act(() =>
    root.render(
      <QueryClientProvider client={client}>
        <MemoryRouter>
          <HomePage />
        </MemoryRouter>
      </QueryClientProvider>,
    ),
  )
}

describe('HomePage billboard', () => {
  test('shows the synopsis, the rating label and the duration of each film', () => {
    renderHome({ screenings: [screeningToday()], movies: [movie] })

    expect(container.textContent).toContain(movie.synopsis)
    expect(container.textContent).toContain('12+')
    expect(container.textContent).toContain('104 min')
  })

  test('says the hall under each time, and in the name of the link', () => {
    const screening = screeningToday()
    const other = { ...screening, id: 's2', hallName: 'Lumière' }
    renderHome({ screenings: [screening, other], movies: [movie] })

    const links = [...container.querySelectorAll('a')]
    const time = formatTime(screening.startsAt)
    expect(links.map((link) => link.textContent)).toEqual([`${time} Hall 2`, `${time} Lumière`])
    expect(links.map((link) => link.getAttribute('aria-label'))).toEqual([
      `Choose seats for The Glass Orchard at ${time} in Hall 2`,
      `Choose seats for The Glass Orchard at ${time} in Lumière`,
    ])
  })

  test('clamps the synopsis to two lines on mobile and three from md', () => {
    renderHome({ screenings: [screeningToday()], movies: [movie] })

    const synopsis = [...container.querySelectorAll('p')].find((p) => p.textContent === movie.synopsis)
    expect(synopsis?.className).toContain('line-clamp-2')
    expect(synopsis?.className).toContain('md:line-clamp-3')
  })

  test('reserves the rows with a skeleton while the billboard loads', () => {
    renderHome({})

    expect(container.querySelector('[role="status"]')?.textContent).toContain('Loading the billboard')
    expect(container.querySelectorAll('[data-skeleton-row]').length).toBeGreaterThan(0)
    expect(container.querySelector('img')).toBeNull()
  })
})
