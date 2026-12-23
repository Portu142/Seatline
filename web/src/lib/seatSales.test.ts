import { expect, test } from 'vitest'
import { formatPercent, type HallSeatSales } from './overview'
import { rowSales, seatSalesSummary } from './seatSales'

/** A hall with one line per row: the screenings each of its seats was sold in. */
function hallOf(screenings: number, rows: Record<string, number[]>): HallSeatSales {
  const entries = Object.entries(rows)
  return {
    id: 'h1',
    lines: entries.length,
    columns: Math.max(...entries.map(([, sold]) => sold.length)),
    screenings,
    seats: entries.flatMap(([row, seats], line) =>
      seats.map((sold, column) => ({
        id: `${row}${column + 1}`,
        row,
        number: column + 1,
        line,
        column,
        kind: 'Standard' as const,
        sold,
      })),
    ),
  }
}

test('a row sells the average of its own seats, however many it has, front to back', () => {
  const hall = hallOf(10, { A: [10, 5], B: [2, 4, 6, 8], C: [1] })
  const rows = [
    { row: 'A', ratio: 0.75 },
    { row: 'B', ratio: 0.5 },
    { row: 'C', ratio: 0.1 },
  ]
  expect(rowSales(hall)).toEqual(rows)
  expect(rowSales({ ...hall, seats: [...hall.seats].reverse() })).toEqual(rows)
})

test('the summary names the best and the least row', () => {
  expect(seatSalesSummary(hallOf(10, { A: [5, 5], B: [8, 8], C: [1, 2] }))).toEqual({
    kind: 'rows',
    best: { row: 'B', ratio: 0.8 },
    least: { row: 'C', ratio: 0.15 },
  })
})

test('of rows that sell the same it names the one nearest the screen, also when their seats differ', () => {
  const summary = seatSalesSummary(hallOf(10, { A: [1, 3, 2], B: [7, 1, 1], C: [1, 1, 7], D: [2, 2, 2] }))
  expect(summary).toMatchObject({ kind: 'rows', best: { row: 'B' }, least: { row: 'A' } })
})

test('rows are ranked by their unrounded average', () => {
  const summary = seatSalesSummary(hallOf(1000, { A: [801], B: [804], C: [104], D: [101] }))
  expect(summary).toMatchObject({ kind: 'rows', best: { row: 'B' }, least: { row: 'D' } })
})

test('nothing sold names no row', () => {
  expect(seatSalesSummary(hallOf(10, { A: [0, 0], B: [0] }))).toEqual({ kind: 'none' })
})

test('a single row has only its average', () => {
  expect(seatSalesSummary(hallOf(10, { A: [2, 6] }))).toEqual({ kind: 'even', ratio: 0.4 })
})

test('rows that show the same percentage are even', () => {
  const summary = seatSalesSummary(hallOf(1000, { A: [401], B: [398], C: [404] }))
  expect(summary.kind).toBe('even')
  expect(summary.kind === 'even' && formatPercent(summary.ratio, 'en-GB')).toBe('40%')
})

test('rows a hair apart that show different percentages are not even', () => {
  expect(seatSalesSummary(hallOf(1000, { A: [404], B: [406] })).kind).toBe('rows')
})

test('something sold, but so little that every row shows 0%, is few and names no row', () => {
  expect(seatSalesSummary(hallOf(1000, { A: [1, 0], B: [0, 0] }))).toEqual({ kind: 'few' })
  expect(seatSalesSummary(hallOf(1000, { A: [1] }))).toEqual({ kind: 'few' })
  expect(seatSalesSummary(hallOf(1000, { A: [6], B: [0] })).kind).toBe('rows')
})
