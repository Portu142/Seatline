// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { formatTime, nextDays } from '../../lib/dates'
import { occupancyApi, occupancyKeys, type Occupancy } from '../../lib/occupancy'
import { button, click, mountAdmin } from './adminTestKit'
import { OccupancyPage } from './OccupancyPage'

vi.mock('../../lib/useOccupancyUpdates', () => ({ useOccupancyUpdates: () => {} }))

const dune: Occupancy = {
  screeningId: 's1',
  movieTitle: 'Dune',
  startsAt: '2026-12-12T18:00:00Z',
  endsAt: '2026-12-12T20:00:00Z',
  status: 'Scheduled',
  hallName: 'Hall 2',
  capacity: 104,
  sold: 0,
  inside: 0,
  held: 0,
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute('open', '')
  }
  HTMLDialogElement.prototype.close = function () {
    this.removeAttribute('open')
  }
  kit = mountAdmin()
  kit.client.setQueryData(occupancyKeys.day(nextDays(7)[0]), [dune])
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

test('the list and the title of the map say which hall it is', async () => {
  vi.spyOn(occupancyApi, 'map').mockResolvedValue({ screeningId: 's1', lines: 0, columns: 0, seats: [] })
  kit.render(<OccupancyPage />)
  expect(kit.container.querySelector('ul li')?.textContent).toContain('Hall 2')
  await click(button(kit.container, t.occupancy.openMap('Dune', formatTime(dune.startsAt), 'Hall 2')))
  expect(kit.container.querySelector('dialog h2')?.textContent).toContain('Hall 2')
})

test('the same film at the same time in two halls has two map buttons with different names', () => {
  kit.client.setQueryData(occupancyKeys.day(nextDays(7)[0]), [dune, { ...dune, screeningId: 's2', hallName: 'Hall 3' }])
  kit.render(<OccupancyPage />)
  const time = formatTime(dune.startsAt)
  expect([...kit.container.querySelectorAll('li button')].map((b) => b.getAttribute('aria-label'))).toEqual([
    `Hall map for Dune at ${time} in Hall 2`,
    `Hall map for Dune at ${time} in Hall 3`,
  ])
})
