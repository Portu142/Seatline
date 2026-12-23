import { SIZE } from '../lib/hallPlan'

/** The outline of a seat, shared by the customer's seat map and the staff occupancy map. */
export const seatPath = (x: number, y: number) =>
  `M${x} ${y + SIZE - 2}v-${SIZE - 9}a${SIZE / 2} 7 0 0 1 ${SIZE} 0v${SIZE - 9}z`
