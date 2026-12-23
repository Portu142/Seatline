// @vitest-environment jsdom
import { act } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { t } from '../../i18n'
import { catalogApi, type Movie } from '../../lib/catalog'
import { demoApi } from '../../lib/demo'
import { button, click, field, mountAdmin, setValue } from './adminTestKit'
import { MovieForm } from './MovieForm'

const ownPoster = "Poster must be one of the site's own, such as /posters/glass-orchard.svg"
const movie: Movie = {
  id: 'm1',
  title: 'The Glass Orchard',
  synopsis: 'Flowers.',
  titleEs: 'El huerto de cristal',
  synopsisEs: 'Flores.',
  durationMinutes: 118,
  ageRating: '12',
  posterUrl: null,
}

let kit: ReturnType<typeof mountAdmin>
beforeEach(() => {
  kit = mountAdmin()
})
afterEach(() => {
  kit.unmount()
  vi.restoreAllMocks()
})

async function render(publicDemo: boolean) {
  vi.spyOn(demoApi, 'status').mockResolvedValue({ publicDemo, resetEveryHours: null, nextResetAt: null })
  const update = vi.spyOn(catalogApi, 'updateMovie').mockResolvedValue(movie)
  kit.render(<MovieForm movie={movie} onDone={() => {}} />)
  for (let i = 0; i < 2; i++) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)))
  return update
}

const poster = () => field(kit.container, t.movieForm.posterUrl) as HTMLInputElement
const description = () =>
  kit.container.querySelector(`[id="${poster().getAttribute('aria-describedby')}"]`)?.textContent

async function save(posterUrl: string) {
  setValue(poster(), posterUrl)
  await click(button(kit.container, t.movieForm.saveChanges))
}

test("in the public demo the poster field says it takes the site's own, and refuses an https one", async () => {
  const update = await render(true)
  expect(description()).toBe(ownPoster)
  expect(poster().placeholder).toBe('/posters/glass-orchard.svg')

  await save('https://example.com/poster.jpg')

  expect(update).not.toHaveBeenCalled()
  expect(poster().getAttribute('aria-invalid')).toBe('true')
  expect(description()).toBe(ownPoster)
  expect(kit.container.textContent?.split(ownPoster)).toHaveLength(2)
})

test("in the public demo one of the site's posters is saved", async () => {
  const update = await render(true)
  await save('/posters/glass-orchard.svg')
  expect(update).toHaveBeenCalledWith('m1', expect.objectContaining({ posterUrl: '/posters/glass-orchard.svg' }))
})

test('outside the public demo an https poster is saved', async () => {
  const update = await render(false)
  expect(kit.container.textContent).not.toContain(ownPoster)
  expect(poster().placeholder).toBe('https://')

  await save('https://example.com/poster.jpg')

  expect(update).toHaveBeenCalledWith('m1', expect.objectContaining({ posterUrl: 'https://example.com/poster.jpg' }))
})
