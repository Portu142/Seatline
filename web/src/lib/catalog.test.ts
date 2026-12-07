import { describe, expect, test } from 'vitest'
import { movieSchema } from './catalog'

const valid = { title: 'The Glass Orchard', synopsis: 'Flowers.', durationMinutes: 118, ageRating: '12' } as const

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
