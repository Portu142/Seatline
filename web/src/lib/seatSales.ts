import { planLayout } from './hallPlan'
import { formatPercent, occupancy, type HallSeatSales } from './overview'

/** A row and the average of its seats' shares, 0 to 1. */
export interface RowSales {
  row: string
  ratio: number
}

export type SeatSalesSummary =
  | { kind: 'none' }
  | { kind: 'few' }
  | { kind: 'even'; ratio: number }
  | { kind: 'rows'; best: RowSales; least: RowSales }

/** The average of some seats. One division of whole numbers, so seats that sell the same give the same figure. */
function average(seats: readonly { sold: number }[], screenings: number): number {
  const sold = seats.reduce((sum, seat) => sum + seat.sold, 0)
  return occupancy(sold, seats.length * screenings)
}

/** How often each row sells, front to back. */
export function rowSales(hall: HallSeatSales): RowSales[] {
  return planLayout(hall.seats, hall.lines, hall.columns).rows.map(({ row, seats }) => ({
    row,
    ratio: average(
      seats.map(({ seat }) => seat),
      hall.screenings,
    ),
  }))
}

/**
 * The rows that sell most and least, the one nearest the screen on a tie. A hall whose rows all show the same
 * percentage has only its average; one with nothing sold, or so little that every row shows 0%, has no figure.
 */
export function seatSalesSummary(hall: HallSeatSales): SeatSalesSummary {
  if (!hall.seats.some((seat) => seat.sold > 0)) return { kind: 'none' }
  const rows = rowSales(hall)
  const best = rows.reduce((top, row) => (row.ratio > top.ratio ? row : top))
  const least = rows.reduce((low, row) => (row.ratio < low.ratio ? row : low))
  if (formatPercent(best.ratio) === formatPercent(0)) return { kind: 'few' }
  // Compared as they are shown: "80% … and 80%" would tell the two rows apart by nothing the reader can see.
  if (formatPercent(best.ratio) === formatPercent(least.ratio)) {
    return { kind: 'even', ratio: average(hall.seats, hall.screenings) }
  }
  return { kind: 'rows', best, least }
}
