// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { MemoryRouter, Route, Routes } from 'react-router'
import { t } from '../i18n'
import { queryKeys } from '../lib/catalog'
import type { ScreeningDetail, SeatMap } from '../lib/purchase'
import { mountAdmin } from './admin/adminTestKit'
import { ScreeningPage } from './ScreeningPage'

const auth = vi.hoisted(() => ({ status: 'anonymous' }))
vi.mock('../auth/useAuth', () => ({ useAuth: () => auth }))
vi.mock('../lib/useSeatUpdates', () => ({ useSeatUpdates: () => {} }))

const screening: ScreeningDetail = {
  id: 's1',
  movieId: 'm1',
  movieTitle: 'Dune',
  auditoriumId: 'a3',
  hallName: 'Hall 3',
  startsAt: '2099-06-15T16:00:00.000Z',
  endsAt: '2099-06-15T18:15:00.000Z',
  price: 9,
  status: 'Scheduled',
  isSpectatorDay: false,
  synopsis: 'Sand.',
  durationMinutes: 120,
  ageRating: '12',
  posterUrl: null,
}
const seatMap: SeatMap = {
  screeningId: 's1',
  auditoriumId: 'a3',
  lines: 1,
  columns: 1,
  seats: [{ id: 'a1', row: 'A', number: 1, line: 0, column: 0, kind: 'Standard', state: 'available', heldByMe: false }],
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => kit.unmount())

const open = () => {
  kit.client.setQueryData(queryKeys.screening('s1'), screening)
  kit.client.setQueryData(queryKeys.seatMap('s1'), seatMap)
  kit.render(
    <MemoryRouter initialEntries={['/screenings/s1']}>
      <Routes>
        <Route path="/screenings/:id" element={<ScreeningPage />} />
      </Routes>
    </MemoryRouter>,
  )
}

test('the title line and the map say which hall it is', () => {
  open()
  expect([...kit.container.querySelectorAll('header span')].map((span) => span.textContent)).toContain('Hall 3')
  expect(kit.container.querySelector('svg[role="group"]')?.getAttribute('aria-label')).toBe('Seat map of Hall 3')
})

test('when nobody answered about the session, somebody with a seat is asked to sign in, as if signed out', async () => {
  auth.status = 'offline'
  open()
  const seat = kit.container.querySelector('svg[role="group"] [role=button]')!
  await act(async () => void seat.dispatchEvent(new MouseEvent('click', { bubbles: true })))
  auth.status = 'anonymous'
  expect(kit.container.textContent).toContain(t.screening.signInFirst)
})
