import { expect, test } from 'vitest'
import { en } from '../i18n/en'
import { es } from '../i18n/es'
import { hallName } from './hallNames'

test('a numbered hall is named in the language of the page', () => {
  expect(hallName('Hall 4')).toBe('Hall 4')
  expect(hallName('Hall 4', en)).toBe('Hall 4')
  expect(hallName('Hall 4', es)).toBe('Sala 4')
  expect(hallName('Hall 12', es)).toBe('Sala 12')
})

test.each(['Hall Dorada', 'Hall', 'Hall 4 bis', 'The Hall 4', 'Sala 4', 'hall 4', 'Lumière'])(
  'any other name is shown as typed: %s',
  (name) => {
    expect(hallName(name, es)).toBe(name)
    expect(hallName(name, en)).toBe(name)
  },
)
