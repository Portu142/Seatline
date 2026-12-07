import { expect, test } from 'vitest'
import { t } from '../i18n'
import { ratingLabel, ratingLongLabel } from './ratings'

test('TP is the all-ages label', () => {
  expect(ratingLabel('TP')).toBe(t.ratings.allAges)
})

test('a numbered rating reads as an age and up', () => {
  expect(ratingLabel('16')).toBe(t.ratings.short('16'))
  expect(ratingLabel('16')).toContain('16')
})

test('an unknown rating is shown as it is', () => {
  expect(ratingLabel('X')).toBe('X')
  expect(ratingLongLabel('X')).toBe('X')
})

test('the long label is the accessible name', () => {
  expect(ratingLongLabel('TP')).toBe(t.ratings.allAgesLong)
  expect(ratingLongLabel('12')).toBe(t.ratings.long('12'))
})
