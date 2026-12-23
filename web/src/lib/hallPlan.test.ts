import { describe, expect, test } from 'vitest'
import { nextSeat, planLayout, type PlanSeat } from './hallPlan'

/** The seats of a plan as the API sends them: letters skip empty lines, numbers skip gaps. The id is "A1". */
function seatsOf(plan: string[]): PlanSeat[] {
  let rows = 0
  return plan.flatMap((cells, line) => {
    if (!/[SA]/.test(cells)) return []
    const row = String.fromCharCode(65 + rows++)
    let number = 0
    return [...cells].flatMap((cell, column) =>
      cell === '_' ? [] : [{ id: `${row}${++number}`, row, number, line, column }],
    )
  })
}
const layoutOf = (plan: string[]) => planLayout(seatsOf(plan), plan.length, plan[0].length)

const HALL_1 = Array<string>(10).fill('SSSSSSSSSS_SSSSSSSSSS')
const HALL_3 = ['__SSSSS__', '_SSSSSSS_', 'SSSSSSSSS', 'SSSSSSSSS', 'SSSSSSSSS', 'AA_SSS_AA']
/** A long row, an empty line, a short row in the middle and a row with a gap. */
const WITH_AISLES = ['SSSSSSS', '_______', '__SSS__', 'SS___SS']

const at = (layout: ReturnType<typeof layoutOf>, id: string) => {
  const found = layout.rows.flatMap((row) => row.seats).find(({ seat }) => seat.id === id)
  if (!found) throw new Error(`No seat ${id}`)
  return { x: found.x, y: found.y }
}

describe('planLayout', () => {
  test('Hall 1 is drawn where it was before halls had a plan', () => {
    const layout = layoutOf(HALL_1)
    expect([layout.width, layout.height]).toEqual([446, 244])
    expect(at(layout, 'A1')).toEqual({ x: 18, y: 44 })
    expect(at(layout, 'A10')).toEqual({ x: 198, y: 44 })
    expect(at(layout, 'A11')).toEqual({ x: 232, y: 44 })
    expect(at(layout, 'J20')).toEqual({ x: 412, y: 224 })
  })

  test('seats sit at their line and column, so a short row stays centred over a long one', () => {
    const layout = layoutOf(HALL_3)
    expect(layout.rows.map((row) => row.row)).toEqual(['A', 'B', 'C', 'D', 'E', 'F'])
    expect(at(layout, 'A1').x).toBe(at(layout, 'C3').x)
    expect(at(layout, 'B7').x).toBe(at(layout, 'C8').x)
    // The gaps of the last row are seats in other rows, so they keep the width of a seat.
    expect(at(layout, 'F3').x).toBe(at(layout, 'C4').x)
    expect(at(layout, 'F7').x).toBe(at(layout, 'C9').x)
  })

  test('an empty line is an aisle: narrower than a row, and without a row of its own', () => {
    const layout = layoutOf(WITH_AISLES)
    expect(layout.rows.map(({ row, line }) => [row, line])).toEqual([
      ['A', 0],
      ['B', 2],
      ['C', 3],
    ])
    const [a, b, c] = layout.rows
    expect(c.y - b.y).toBe(20)
    expect(b.y - a.y).toBe(34)
    expect(b.seats[0].y).toBe(b.y)
  })

  test('the order the seats arrive in does not matter', () => {
    expect(planLayout(seatsOf(HALL_3).reverse(), 6, 9)).toEqual(layoutOf(HALL_3))
  })

  test('on a phone Hall 1 keeps its size and Hall 3 fits without scrolling', () => {
    expect(Math.abs(layoutOf(HALL_1).minWidth - 784) / 784).toBeLessThan(0.03)
    expect(layoutOf(HALL_3).minWidth).toBeLessThanOrEqual(343)
  })

  test('a plan without seats has no rows', () => {
    expect(planLayout([], 0, 0).rows).toEqual([])
  })
})

describe('nextSeat', () => {
  const hall3 = layoutOf(HALL_3)
  const aisles = layoutOf(WITH_AISLES)

  test('left and right go to the next seat of the row, across gaps', () => {
    expect(nextSeat(hall3, 'F2', 'ArrowRight')).toBe('F3')
    expect(nextSeat(hall3, 'F3', 'ArrowLeft')).toBe('F2')
    expect(nextSeat(aisles, 'C2', 'ArrowRight')).toBe('C3')
  })

  test('up and down go to the nearest column of the next row that has seats', () => {
    expect(nextSeat(aisles, 'A7', 'ArrowDown')).toBe('B3')
    expect(nextSeat(aisles, 'A1', 'ArrowDown')).toBe('B1')
    expect(nextSeat(aisles, 'B3', 'ArrowUp')).toBe('A5')
    expect(nextSeat(aisles, 'B3', 'ArrowDown')).toBe('C3')
    expect(nextSeat(hall3, 'C1', 'ArrowUp')).toBe('B1')
  })

  test('between two seats as near as each other it takes the left one', () => {
    expect(nextSeat(aisles, 'B2', 'ArrowDown')).toBe('C2')
  })

  test('Home and End go to the ends of the row', () => {
    expect(nextSeat(hall3, 'F4', 'Home')).toBe('F1')
    expect(nextSeat(hall3, 'F4', 'End')).toBe('F7')
  })

  test('no key leaves the plan, and any other key is not a move', () => {
    expect(nextSeat(aisles, 'A1', 'ArrowLeft')).toBeNull()
    expect(nextSeat(aisles, 'A7', 'ArrowRight')).toBeNull()
    expect(nextSeat(aisles, 'A4', 'ArrowUp')).toBeNull()
    expect(nextSeat(aisles, 'C1', 'ArrowDown')).toBeNull()
    expect(nextSeat(aisles, 'A1', 'Enter')).toBeNull()
    expect(nextSeat(aisles, 'gone', 'ArrowDown')).toBeNull()
  })

  test('every seat can be reached with the arrows', () => {
    for (const layout of [hall3, aisles, layoutOf(HALL_1)]) {
      const all = layout.rows.flatMap((row) => row.seats.map(({ seat }) => seat.id))
      const reached = new Set([all[0]])
      for (const id of reached) {
        for (const key of ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown']) {
          const next = nextSeat(layout, id, key)
          if (next) reached.add(next)
        }
      }
      expect(reached.size).toBe(all.length)
    }
  })
})
