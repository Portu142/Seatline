import { useId, useMemo, useRef, useState, type KeyboardEvent } from 'react'
import { t } from '../i18n'
import { GAP, SEAT_KEYS, SIZE, nextSeat, planLayout } from '../lib/hallPlan'
import type { SeatMapSeat } from '../lib/purchase'
import { HallDrawing, RowLetters } from './HallDrawing'
import { seatPath } from './seatShape'

type VisualState = 'available' | 'selected' | 'mine' | 'held' | 'sold'

interface SeatMapProps {
  /** The hall's name as shown; the map is named after it. */
  hall: string
  seats: SeatMapSeat[]
  /** The size of the hall's grid. */
  lines: number
  columns: number
  /** Seats the customer has chosen (held or not yet). */
  selected: ReadonlySet<string>
  /** Seats held by the customer's live hold. */
  mine: ReadonlySet<string>
  onToggle: (seatId: string) => void
  /** No seat can be chosen (e.g. the screening is no longer on sale). */
  readOnly?: boolean
}

const FILL: Record<VisualState, string> = {
  available: 'transparent',
  selected: 'var(--ticket)',
  mine: 'transparent',
  held: 'url(#held-hatch)',
  sold: 'var(--sold)',
}

const STROKE: Record<VisualState, string> = {
  available: 'var(--ink-soft)',
  selected: 'var(--ticket)',
  mine: 'var(--ticket)',
  held: 'var(--ink-soft)',
  sold: 'var(--sold)',
}

/**
 * The hall as an SVG seat map. Each seat is a button; one seat at a time is in the tab order and the arrow keys
 * move between seats (a roving tab index), so the map is one tab stop instead of one per seat.
 */
export function SeatMap({ hall, seats, lines, columns, selected, mine, onToggle, readOnly = false }: SeatMapProps) {
  const helpId = useId()
  const refs = useRef(new Map<string, SVGGElement>())
  const layout = useMemo(() => planLayout(seats, lines, columns), [seats, lines, columns])

  const [focusId, setFocusId] = useState<string | null>(null)
  const activeId = focusId && seats.some((seat) => seat.id === focusId) ? focusId : layout.rows[0]?.seats[0].seat.id

  const visual = (seat: SeatMapSeat): VisualState => {
    if (selected.has(seat.id)) return 'selected'
    if (mine.has(seat.id)) return 'mine'
    if (seat.state === 'sold') return 'sold'
    if (seat.state === 'held') return 'held'
    return 'available'
  }

  const onKeyDown = (event: KeyboardEvent, seat: SeatMapSeat, enabled: boolean) => {
    if (SEAT_KEYS.includes(event.key)) {
      event.preventDefault()
      const next = nextSeat(layout, seat.id, event.key)
      if (!next) return
      setFocusId(next)
      refs.current.get(next)?.focus()
    } else if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault()
      if (enabled) onToggle(seat.id)
    }
  }

  return (
    <div>
      <p id={helpId} className="sr-only">
        {t.screening.mapHelp}
      </p>
      <HallDrawing layout={layout} role="group" aria-label={t.screening.mapLabel(hall)} aria-describedby={helpId}>
        <defs>
          <pattern id="held-hatch" width="4" height="4" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
            <rect width="1.5" height="4" fill="var(--ink-soft)" />
          </pattern>
        </defs>
        {layout.rows.map((row, r) => (
          <g
            key={row.line}
            className="animate-[row-in_500ms_var(--ease-out)_both]"
            style={{ animationDelay: `${r * 45}ms` }}
          >
            <RowLetters row={row} width={layout.width} />
            {row.seats.map(({ seat, x, y }) => {
              const state = visual(seat)
              const enabled = !readOnly && (state === 'available' || state === 'selected' || state === 'mine')
              const stateText = t.screening.seatStates[state === 'selected' && mine.has(seat.id) ? 'mine' : state]
              const label = t.screening.seatLabel(
                seat.row,
                seat.number,
                seat.kind === 'Accessible' ? `${stateText}, ${t.screening.accessible.toLowerCase()}` : stateText,
              )
              return (
                <g
                  key={seat.id}
                  ref={(node) => {
                    if (node) refs.current.set(seat.id, node)
                    else refs.current.delete(seat.id)
                  }}
                  role="button"
                  tabIndex={seat.id === activeId ? 0 : -1}
                  aria-pressed={state === 'selected'}
                  aria-disabled={!enabled}
                  aria-label={label}
                  onClick={() => {
                    setFocusId(seat.id)
                    if (enabled) onToggle(seat.id)
                  }}
                  onFocus={() => setFocusId(seat.id)}
                  onKeyDown={(event) => onKeyDown(event, seat, enabled)}
                  className={`group outline-none ${enabled ? 'cursor-pointer' : 'cursor-not-allowed'}`}
                >
                  <rect x={x - GAP / 2} y={y - GAP / 2} width={SIZE + GAP} height={SIZE + GAP} fill="transparent" />
                  <rect
                    x={x - 2.5}
                    y={y - 3}
                    width={SIZE + 5}
                    height={SIZE + 4.5}
                    rx="4"
                    fill="none"
                    stroke="var(--ink)"
                    strokeWidth="1.5"
                    className="opacity-0 group-focus-visible:opacity-100"
                  />
                  <path
                    d={seatPath(x, y)}
                    fill={FILL[state]}
                    stroke={STROKE[state]}
                    strokeWidth="1.3"
                    className={`transition-[fill,stroke] duration-150 ${
                      enabled && state === 'available' ? 'group-hover:stroke-ink' : ''
                    }`}
                  />
                  {seat.kind === 'Accessible' && (
                    <circle
                      cx={x + SIZE / 2}
                      cy={y + SIZE / 2 - 0.5}
                      r="2"
                      fill={state === 'selected' ? 'var(--on-ticket)' : 'var(--ink-soft)'}
                    />
                  )}
                </g>
              )
            })}
          </g>
        ))}
      </HallDrawing>
    </div>
  )
}

const legend = [
  { label: t.screening.free, swatch: 'border-ink-soft' },
  { label: t.screening.yours, swatch: 'border-ticket bg-ticket' },
  {
    label: t.screening.held,
    swatch: 'border-ink-soft bg-[repeating-linear-gradient(135deg,var(--ink-soft)_0_1.5px,transparent_1.5px_4px)]',
  },
  { label: t.screening.sold, swatch: 'border-sold bg-sold' },
]

export function SeatLegend() {
  return (
    <ul
      className="mt-4 flex flex-wrap justify-center gap-x-6 gap-y-2 text-sm text-ink-soft"
      aria-label={t.screening.key}
    >
      {legend.map((item) => (
        <li key={item.label} className="flex items-center gap-2">
          <span
            aria-hidden="true"
            className={`block h-[15px] w-4 rounded-t-[7px] rounded-b-[3px] border-[1.5px] ${item.swatch}`}
          />
          {item.label}
        </li>
      ))}
      <li className="flex items-center gap-2">
        <span
          aria-hidden="true"
          className="flex h-[15px] w-4 items-center justify-center rounded-t-[7px] rounded-b-[3px] border-[1.5px] border-ink-soft"
        >
          <span className="block size-1 rounded-full bg-ink-soft" />
        </span>
        {t.screening.accessible}
      </li>
    </ul>
  )
}
