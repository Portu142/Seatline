import { describe, expect, test } from 'vitest'
import { t } from '../i18n'
import { movieSynopsis, movieTitle } from './catalog'
import { demoMovieSchema, movieSchema } from './movieSchema'

const valid = {
  title: 'The Glass Orchard',
  synopsis: 'Flowers.',
  titleEs: 'El huerto de cristal',
  synopsisEs: 'Flores.',
  durationMinutes: 118,
  ageRating: '12',
} as const

function posterAccepted(posterUrl: string) {
  return movieSchema.safeParse({ ...valid, posterUrl }).success
}

describe('movieSchema posterUrl (mirrors the API rule)', () => {
  test('accepts a blank value, an https URL and a bundled /posters/<name>.svg path', () => {
    expect(posterAccepted('')).toBe(true)
    expect(posterAccepted('https://example.com/poster.jpg')).toBe(true)
    expect(posterAccepted('/posters/glass-orchard.svg')).toBe(true)
    expect(posterAccepted('/posters/orbit-quiet-hour.svg')).toBe(true)
  })

  test('rejects other URLs and paths', () => {
    expect(posterAccepted('http://example.com/poster.jpg')).toBe(false)
    expect(posterAccepted('/posters/Glass-Orchard.svg')).toBe(false)
    expect(posterAccepted('/posters/glass_orchard.svg')).toBe(false)
    expect(posterAccepted('/posters/glass-orchard.png')).toBe(false)
    expect(posterAccepted('/posters/../secret.svg')).toBe(false)
    expect(posterAccepted('/posters/sub/glass.svg')).toBe(false)
    expect(posterAccepted('/images/glass-orchard.svg')).toBe(false)
    expect(posterAccepted('posters/glass-orchard.svg')).toBe(false)
  })

  test('rejects values longer than 500 characters', () => {
    expect(posterAccepted(`https://example.com/${'a'.repeat(480)}`)).toBe(true)
    expect(posterAccepted(`https://example.com/${'a'.repeat(481)}`)).toBe(false)
    expect(posterAccepted(`/posters/${'a'.repeat(488)}.svg`)).toBe(false)
  })
})

describe('movieSchema Spanish texts', () => {
  test('requires the Spanish title and synopsis', () => {
    const result = movieSchema.safeParse({ ...valid, posterUrl: '', titleEs: '  ', synopsisEs: '' })
    expect(result.success).toBe(false)
    const fields = result.error?.issues.map((issue) => issue.path[0])
    expect(fields).toEqual(expect.arrayContaining(['titleEs', 'synopsisEs']))
  })
})

describe('movieTitle and movieSynopsis on an English page', () => {
  test('show the original texts', () => {
    const movie = {
      title: 'Saffron and Static',
      titleEs: 'Azafrán y estática',
      synopsis: 'Radio.',
      synopsisEs: 'Radio en español.',
    }
    expect(movieTitle(movie)).toBe('Saffron and Static')
    expect(movieSynopsis(movie)).toBe('Radio.')
  })
})

test('the public demo poster keeps the length limit', () => {
  const poster = demoMovieSchema.shape.posterUrl
  expect(poster.safeParse(`/posters/${'a'.repeat(487)}.svg`).success).toBe(true)
  const long = poster.safeParse(`/posters/${'a'.repeat(488)}.svg`)
  expect(long.error?.issues[0]?.message).toBe(t.movieForm.errors.posterTooLong)
})
