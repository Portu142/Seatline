import { describe, expect, test, vi } from 'vitest'

vi.mock('../i18n', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../i18n')>()),
  language: 'es',
}))

const { byShownTitle, movieSynopsis, movieTitle } = await import('./catalog')

describe('movieTitle and movieSynopsis on a Spanish page', () => {
  test('show the Spanish texts', () => {
    const movie = {
      title: 'Saffron and Static',
      titleEs: 'Azafrán y estática',
      synopsis: 'Radio.',
      synopsisEs: 'Radio en español.',
    }
    expect(movieTitle(movie)).toBe('Azafrán y estática')
    expect(movieSynopsis(movie)).toBe('Radio en español.')
  })

  test('fall back to the original when there is no translation', () => {
    const movie = { title: 'Saffron and Static', titleEs: null, synopsis: 'Radio.', synopsisEs: '' }
    expect(movieTitle(movie)).toBe('Saffron and Static')
    expect(movieSynopsis(movie)).toBe('Radio.')
  })
})

test('films are listed by their Spanish title', () => {
  const tram = { title: 'Midnight Tram to Nowhere', titleEs: 'Tranvía a ninguna parte' }
  const orchard = { title: 'The Glass Orchard', titleEs: 'El huerto de cristal' }
  const untranslated = { title: 'Zebra Crossing', titleEs: null }
  expect(byShownTitle([tram, untranslated, orchard]).map(movieTitle)).toEqual([
    'El huerto de cristal',
    'Tranvía a ninguna parte',
    'Zebra Crossing',
  ])
})
