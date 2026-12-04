/** Seat geometry shared by the customer's seat map and the staff occupancy map. */
export const SIZE = 16
export const GAP = 4
export const AISLE = 14
export const LABEL = 18
export const TOP = 44

export const seatPath = (x: number, y: number) =>
  `M${x} ${y + SIZE - 2}v-${SIZE - 9}a${SIZE / 2} 7 0 0 1 ${SIZE} 0v${SIZE - 9}z`
