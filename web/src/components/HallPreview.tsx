import { useMemo } from 'react'
import { LABEL, planLayout } from '../lib/hallPlan'
import { seatsOf, type PlannedSeat } from '../lib/halls'
import { seatPath } from './seatShape'

/** Around the seats, in the units of the drawing. */
const MARGIN = 3
/** Just above the screen. */
const TOP_EDGE = 8

interface HallPreviewProps {
  /** One string per line, as the API gives it. */
  plan: readonly string[]
  /** What the drawing shows, for a screen reader. */
  label: string
}

/** A hall's plan as a small drawing: its shape under the screen, without letters. Accessible seats are outlined. */
export function HallPreview({ plan, label }: HallPreviewProps) {
  const layout = useMemo(() => planLayout(seatsOf(plan), plan.length, plan[0]?.length ?? 0), [plan])
  // One path per kind instead of one per seat: a page can draw 20 halls of 400 seats.
  const outline = (kind: PlannedSeat['kind']) =>
    layout.rows
      .flatMap((row) => row.seats)
      .filter(({ seat }) => seat.kind === kind)
      .map(({ x, y }) => seatPath(x, y))
      .join('')
  const { width, height } = layout

  return (
    <svg
      role="img"
      aria-label={label}
      viewBox={`${LABEL - MARGIN} ${TOP_EDGE} ${width - 2 * (LABEL - MARGIN)} ${height - TOP_EDGE}`}
      className="h-24 w-32 shrink-0"
    >
      <path
        d={`M${LABEL} 22 Q${width / 2} 2 ${width - LABEL} 22`}
        stroke="currentColor"
        strokeWidth="4"
        fill="none"
        strokeLinecap="round"
      />
      <path data-seats="Standard" d={outline('Standard')} fill="var(--ink-soft)" />
      <path
        data-seats="Accessible"
        d={outline('Accessible')}
        fill="transparent"
        stroke="var(--ink-soft)"
        strokeWidth="2.5"
      />
    </svg>
  )
}
