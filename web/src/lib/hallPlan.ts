/** Measures of a hall's drawing, in the units of its viewBox. */
export const SIZE = 16
export const GAP = 4
/** What a line or column with no seat in the whole hall takes: less than a seat. */
export const AISLE = 14
export const LABEL = 18
export const TOP = 44

/** Pixels a column takes on a phone: Hall 1, with 21, is 784 px wide there. */
const PHONE_COLUMN = 784 / 21

export interface PlanSeat {
  id: string
  row: string
  number: number
  line: number
  column: number
}

export interface LayoutRow<S extends PlanSeat> {
  row: string
  line: number
  y: number
  /** Left to right. */
  seats: { seat: S; x: number; y: number }[]
}

export interface PlanLayout<S extends PlanSeat = PlanSeat> {
  width: number
  height: number
  /** The narrowest the drawing gets on a phone, in CSS pixels; in a narrower box it scrolls. */
  minWidth: number
  /** The lines that have seats, front to back. */
  rows: LayoutRow<S>[]
}

/** Where each line or column starts, and where the last one ends. */
function starts(count: number, used: ReadonlySet<number>, from: number) {
  const at: number[] = []
  let end = from
  for (let i = 0; i < count; i++) {
    at.push(end)
    end += used.has(i) ? SIZE + GAP : AISLE
  }
  return { at, end }
}

/** Places every seat of a hall at its line and column. */
export function planLayout<S extends PlanSeat>(seats: readonly S[], lines: number, columns: number): PlanLayout<S> {
  const x = starts(columns, new Set(seats.map((seat) => seat.column)), LABEL)
  const y = starts(lines, new Set(seats.map((seat) => seat.line)), TOP)

  const rows = new Map<number, LayoutRow<S>>()
  for (const seat of [...seats].sort((a, b) => a.line - b.line || a.column - b.column)) {
    let row = rows.get(seat.line)
    if (!row) {
      row = { row: seat.row, line: seat.line, y: y.at[seat.line], seats: [] }
      rows.set(seat.line, row)
    }
    row.seats.push({ seat, x: x.at[seat.column], y: row.y })
  }

  return {
    width: x.end - GAP + LABEL,
    height: y.end,
    minWidth: Math.round(columns * PHONE_COLUMN),
    rows: [...rows.values()],
  }
}

/** The keys that move between seats. */
export const SEAT_KEYS: readonly string[] = ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End']

/**
 * The seat a key goes to from another one, or null when there is none that way. Left and right cross the gaps of the
 * row; up and down go to the nearest column of the next row that has seats, the left one of two as near.
 */
export function nextSeat(layout: PlanLayout, seatId: string, key: string): string | null {
  const r = layout.rows.findIndex((row) => row.seats.some(({ seat }) => seat.id === seatId))
  if (r < 0) return null
  const row = layout.rows[r].seats
  const s = row.findIndex(({ seat }) => seat.id === seatId)

  const nearestIn = (target: LayoutRow<PlanSeat> | undefined) => {
    if (!target) return null
    const distance = (seat: PlanSeat) => Math.abs(seat.column - row[s].seat.column)
    return target.seats.reduce((best, next) => (distance(next.seat) < distance(best.seat) ? next : best)).seat.id
  }

  switch (key) {
    case 'ArrowLeft':
      return row[s - 1]?.seat.id ?? null
    case 'ArrowRight':
      return row[s + 1]?.seat.id ?? null
    case 'ArrowUp':
      return nearestIn(layout.rows[r - 1])
    case 'ArrowDown':
      return nearestIn(layout.rows[r + 1])
    case 'Home':
      return row[0].seat.id
    case 'End':
      return row[row.length - 1].seat.id
    default:
      return null
  }
}
