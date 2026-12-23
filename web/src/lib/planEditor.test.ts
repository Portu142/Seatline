import { describe, expect, test } from 'vitest'
import { isPlan, newPlan, paint, planProblem, resize, samePlan, toggleColumn, toggleLine } from './planEditor'

test('a new plan has eight rows of twelve seats and a central aisle', () => {
  expect(newPlan()).toEqual(Array(8).fill('SSSSSS_SSSSSS'))
})

describe('resizing', () => {
  test('new lines and columns are seats', () => {
    expect(resize(['SA', '_S'], 3, 4)).toEqual(['SASS', '_SSS', 'SSSS'])
  })

  test('an aisle goes on through the new lines and columns', () => {
    expect(resize(['S_S', '___', 'SAS'], 4, 5)).toEqual(['S_SSS', '_____', 'SASSS', 'SSSSS'])
    expect(resize(['S_S', 'S_S'], 3, 3)).toEqual(['S_S', 'S_S', 'S_S'])
    expect(resize(['SS', '__'], 2, 3)).toEqual(['SSS', '___'])
  })

  test('shrinking and growing again fills with seats', () => {
    const small = resize(['S_A', 'A_S'], 1, 1)
    expect(small).toEqual(['S'])
    expect(resize(small, 2, 3)).toEqual(['SSS', 'SSS'])
  })

  test('stays between one cell and 20 lines of 30 columns', () => {
    expect(resize(['S'], 0, -3)).toEqual(['S'])
    const largest = resize(['S'], 99, 99)
    expect([largest.length, largest[0].length]).toEqual([20, 30])
  })
})

describe('painting', () => {
  test('changes one cell and leaves the original alone', () => {
    const plan = ['SS', 'SS']
    expect(paint(plan, 1, 0, 'A')).toEqual(['SS', 'AS'])
    expect(plan).toEqual(['SS', 'SS'])
  })

  test('the same cell again, or one outside, is the same plan', () => {
    const plan = ['SA']
    expect(paint(plan, 0, 1, 'A')).toBe(plan)
    expect(paint(plan, 1, 0, '_')).toBe(plan)
    expect(paint(plan, 0, 2, '_')).toBe(plan)
  })

  test('a line with any seat becomes an aisle and an empty one is filled', () => {
    expect(toggleLine(['S_S', '_A_'], 1)).toEqual(['S_S', '___'])
    expect(toggleLine(['S_S', '___'], 1)).toEqual(['S_S', 'SSS'])
  })

  test('so does a column', () => {
    expect(toggleColumn(['S_S', '_AS'], 1)).toEqual(['S_S', '__S'])
    expect(toggleColumn(['S_S', 'S_S'], 1)).toEqual(['SSS', 'SSS'])
  })
})

test('a plan needs a seat and has at most 400', () => {
  expect(planProblem(['__', '__'])).toBe('The plan needs at least one seat.')
  expect(planProblem(Array(20).fill('S'.repeat(20)))).toBeNull()
  expect(planProblem([...Array(19).fill('S'.repeat(20) + '_'), 'S'.repeat(20) + 'A'])).toBe(
    'The plan has 401 seats and can have at most 400.',
  )
})

test('two plans are the same when every line is', () => {
  expect(samePlan(['S_', 'SS'], ['S_', 'SS'])).toBe(true)
  expect(samePlan(['S_'], ['S_', 'SS'])).toBe(false)
  expect(samePlan(['S_'], ['SS'])).toBe(false)
})

test('only a drawing of the right size and characters is a plan', () => {
  expect(isPlan(['S_', 'AS'])).toBe(true)
  for (const wrong of [null, 'S', [], [''], ['S', 'SS'], ['X'], [1], Array(21).fill('S'), ['S'.repeat(31)]]) {
    expect(isPlan(wrong), JSON.stringify(wrong)).toBe(false)
  }
})
