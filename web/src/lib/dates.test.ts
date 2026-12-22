import { expect, test } from 'vitest'
import { cinemaFields, cinemaToUtcIso } from './dates'

test('cinema fields read Madrid time in summer and winter', () => {
  expect(cinemaFields('2099-06-15T16:00:00.000Z')).toEqual({ date: '2099-06-15', time: '18:00' })
  expect(cinemaFields('2026-12-22T16:00:00.000Z')).toEqual({ date: '2026-12-22', time: '17:00' })
  expect(cinemaFields('2026-12-22T23:30:00.000Z')).toEqual({ date: '2026-12-23', time: '00:30' })
})

test('cinema time converts back to the same instant, across both DST changes', () => {
  for (const iso of [
    '2026-03-28T22:30:00.000Z',
    '2026-03-29T00:30:00.000Z',
    '2026-03-29T01:30:00.000Z',
    '2026-10-24T22:30:00.000Z',
    '2026-10-25T02:30:00.000Z',
    '2026-12-22T16:00:00.000Z',
  ]) {
    const { date, time } = cinemaFields(iso)
    expect(cinemaToUtcIso(date, time)).toBe(iso)
  }
})
