import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react'
import { t } from '../i18n'
import type { SeatMapSeat } from '../lib/purchase'
import { AISLE, GAP, LABEL, SIZE, TOP, seatPath } from './seatShape'

type VisualState = 'available' | 'selected' | 'mine' | 'held' | 'sold'

interface SeatMapProps {
  seats: SeatMapSeat[]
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
 * move between seats (a roving tab index), so the map is one tab stop instead of two hundred.
 */
export function SeatMap({ seats, selected, mine, onToggle, readOnly = false }: SeatMapProps) {
  const helpId = useId()
  const refs = useRef(new Map<string, SVGGElement>())
  const scroller = useRef<HTMLDivElement>(null)

  // On a narrow screen the map is wider than the viewport: start with the middle of the hall (the aisle) in view.
  // Plain assignment is an instant jump, so there is no motion to suppress for prefers-reduced-motion.
  useEffect(() => {
    const el = scroller.current
    if (el) el.scrollLeft = Math.max(0, (el.scrollWidth - el.clientWidth) / 2)
  }, [])

  const grid = useMemo(() => {
    const rows = new Map<string, SeatMapSeat[]>()
    for (const seat of seats) {
      const row = rows.get(seat.row)
      if (row) row.push(seat)
      else rows.set(seat.row, [seat])
    }
    return [...rows.entries()]
      .sort(([a], [b]) => a.length - b.length || a.localeCompare(b))
      .map(([row, rowSeats]) => ({ row, seats: rowSeats.sort((a, b) => a.number - b.number) }))
  }, [seats])

  const seatsPerRow = Math.max(0, ...grid.map((row) => row.seats.length))
  const [focusId, setFocusId] = useState<string | null>(null)
  const activeId = focusId && seats.some((seat) => seat.id === focusId) ? focusId : grid[0]?.seats[0]?.id

  const width = LABEL * 2 + seatsPerRow * (SIZE + GAP) - GAP + AISLE
  const height = TOP + grid.length * (SIZE + GAP)

  const visual = (seat: SeatMapSeat): VisualState => {
    if (selected.has(seat.id)) return 'selected'
    if (mine.has(seat.id)) return 'mine'
    if (seat.state === 'sold') return 'sold'
    if (seat.state === 'held') return 'held'
    return 'available'
  }

  const moveFocus = (rowIndex: number, seatIndex: number) => {
    const row = grid[Math.max(0, Math.min(grid.length - 1, rowIndex))]
    const seat = row?.seats[Math.max(0, Math.min(row.seats.length - 1, seatIndex))]
    if (!seat) return
    setFocusId(seat.id)
    refs.current.get(seat.id)?.focus()
  }

  const onKeyDown = (
    event: KeyboardEvent,
    rowIndex: number,
    seatIndex: number,
    seat: SeatMapSeat,
    enabled: boolean,
  ) => {
    const moves: Record<string, [number, number]> = {
      ArrowLeft: [rowIndex, seatIndex - 1],
      ArrowRight: [rowIndex, seatIndex + 1],
      ArrowUp: [rowIndex - 1, seatIndex],
      ArrowDown: [rowIndex + 1, seatIndex],
      Home: [rowIndex, 0],
      End: [rowIndex, seatsPerRow - 1],
    }
    const move = moves[event.key]
    if (move) {
      event.preventDefault()
      moveFocus(...move)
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
      <p className="mb-2 text-xs text-ink-soft sm:hidden">{t.screening.scrollHint}</p>
      <div ref={scroller} className="-mx-4 overflow-x-auto px-4 pb-2 sm:mx-0 sm:px-0">
        <svg
          viewBox={`0 0 ${width} ${height}`}
          className="w-full min-w-[784px] sm:min-w-0"
          role="group"
          aria-label={t.screening.mapLabel}
          aria-describedby={helpId}
        >
          <defs>
            <pattern id="held-hatch" width="4" height="4" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
              <rect width="1.5" height="4" fill="var(--ink-soft)" />
            </pattern>
          </defs>
          <g aria-hidden="true">
            <path
              d={`M${LABEL + 8} 22 Q${width / 2} 2 ${width - LABEL - 8} 22`}
              stroke="currentColor"
              strokeWidth="2.5"
              fill="none"
              strokeLinecap="round"
            />
            <text x={width / 2} y="34" textAnchor="middle" fontSize="9" fill="var(--ink-soft)">
              {t.screening.screen}
            </text>
          </g>
          {grid.map(({ row, seats: rowSeats }, r) => {
            const y = TOP + r * (SIZE + GAP)
            return (
              <g
                key={row}
                className="animate-[row-in_500ms_var(--ease-out)_both]"
                style={{ animationDelay: `${r * 45}ms` }}
              >
                {[LABEL / 2, width - LABEL / 2].map((x) => (
                  <text
                    key={x}
                    x={x}
                    y={y + SIZE - 4}
                    textAnchor="middle"
                    fontSize="10"
                    fontWeight="700"
                    fill="var(--ink-soft)"
                    aria-hidden="true"
                  >
                    {row}
                  </text>
                ))}
                {rowSeats.map((seat, s) => {
                  const x = LABEL + s * (SIZE + GAP) + (s >= seatsPerRow / 2 ? AISLE : 0)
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
                      onKeyDown={(event) => onKeyDown(event, r, s, seat, enabled)}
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
            )
          })}
        </svg>
      </div>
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
